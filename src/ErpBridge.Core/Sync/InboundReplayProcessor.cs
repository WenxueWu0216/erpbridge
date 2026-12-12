using System.Diagnostics;
using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using ErpBridge.Core.External;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ErpBridge.Core.Sync;

/// <summary>
/// Works through inbound dead letters an operator has asked to replay. The order is fetched again from the store
/// (the store is the system of record for it), then imported through the normal path.
/// </summary>
public sealed class InboundReplayProcessor
{
    private readonly IDbContextFactory<ErpDbContext> _factory;
    private readonly IStoreClient _store;
    private readonly StoreOrderImporter _importer;
    private readonly SyncLogWriter _log;
    private readonly RetryExecutor _retry;
    private readonly TimeProvider _time;
    private readonly SyncOptions _options;

    public InboundReplayProcessor(IDbContextFactory<ErpDbContext> factory, IStoreClient store, StoreOrderImporter importer,
        SyncLogWriter log, RetryExecutor retry, TimeProvider time, IOptions<SyncOptions> options)
    {
        _factory = factory;
        _store = store;
        _importer = importer;
        _log = log;
        _retry = retry;
        _time = time;
        _options = options.Value;
    }

    public async Task<int> ProcessPendingAsync(CancellationToken ct)
    {
        List<DeadLetter> batch;
        await using (var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            batch = await db.DeadLetters.AsNoTracking()
                .Where(d => d.Direction == SyncDirection.Inbound && d.Status == DeadLetterStatus.Replaying)
                .OrderBy(d => d.Id)
                .Take(_options.ReplayBatchSize)
                .ToListAsync(ct).ConfigureAwait(false);
        }

        foreach (var dl in batch)
        {
            var sw = Stopwatch.StartNew();
            StoreOrderDto dto;
            try
            {
                dto = await _retry.ExecuteAsync(
                    (_, token) => _store.GetOrderAsync(dl.EntityKey, token),
                    new RetrySettings(_options.StoreFetchMaxAttempts, _options.BaseBackoff, _options.MaxBackoff),
                    ex => ex is ExternalCallException { IsTransient: true },
                    null, ct).ConfigureAwait(false);
            }
            catch (ExternalCallException ex)
            {
                await ReopenAsync(dl.Id, $"Replay could not fetch the order from the store: {ex.Message}", ct).ConfigureAwait(false);
                await _log.WriteAsync(SyncDirection.Inbound, ExternalSystem.Store, "ReplayFetchOrder", dl.EntityKey, SyncOutcome.Failed,
                    1, (int)sw.ElapsedMilliseconds, null, ex.Message, dl.CorrelationId, ct).ConfigureAwait(false);
                continue;
            }

            var outcome = await _importer.ImportAsync(dto, dl.CorrelationId, dl.Id, ct).ConfigureAwait(false);
            if (outcome.InErp)
            {
                await MarkRecoveredAsync(dl.Id, ct).ConfigureAwait(false);
                var latency = (int)(_time.GetUtcNow().UtcDateTime - StoreOrderImporter.AsUtc(dto.CreatedAt)).TotalMilliseconds;
                await _log.WriteAsync(SyncDirection.Inbound, ExternalSystem.Store, "ReplayImportOrder", dl.EntityKey, SyncOutcome.Recovered,
                    dl.ReplayCount, (int)sw.ElapsedMilliseconds, latency,
                    outcome.Result == ImportResult.Duplicate ? "Already in the ERP; dead letter closed." : "Recovered by replay.",
                    dl.CorrelationId, ct).ConfigureAwait(false);
            }
            else
            {
                await ReopenAsync(dl.Id, outcome.Error ?? outcome.Result.ToString(), ct).ConfigureAwait(false);
            }
        }

        return batch.Count;
    }

    private async Task MarkRecoveredAsync(long id, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var now = _time.GetUtcNow().UtcDateTime;
        await db.DeadLetters.Where(d => d.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DeadLetterStatus.Recovered).SetProperty(d => d.UpdatedAt, now), ct)
            .ConfigureAwait(false);
    }

    private async Task ReopenAsync(long id, string error, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var now = _time.GetUtcNow().UtcDateTime;
        var message = error.Length <= 2000 ? error : error[..2000];
        await db.DeadLetters.Where(d => d.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(d => d.Status, DeadLetterStatus.Open)
                .SetProperty(d => d.Error, message)
                .SetProperty(d => d.Attempts, d => d.Attempts + 1)
                .SetProperty(d => d.UpdatedAt, now), ct).ConfigureAwait(false);
    }
}

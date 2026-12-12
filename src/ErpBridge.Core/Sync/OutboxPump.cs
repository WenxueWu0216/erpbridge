using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace ErpBridge.Core.Sync;

/// <summary>
/// Continuous delivery loop: one feeder queries for due messages and N consumers deliver them.
/// Unlike batch-and-wait, a message stuck on a 2-second timeout only occupies its own consumer,
/// so the rest of the queue keeps moving.
/// </summary>
public sealed class OutboxPump
{
    private readonly OutboxDispatcher _dispatcher;
    private readonly SyncOptions _options;

    public OutboxPump(OutboxDispatcher dispatcher, IOptions<SyncOptions> options)
    {
        _dispatcher = dispatcher;
        _options = options.Value;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var lanes = Math.Max(1, _options.OutboxParallelism);
        var queue = Channel.CreateBounded<Guid>(new BoundedChannelOptions(lanes * 4) { SingleWriter = true });
        var inFlight = new ConcurrentDictionary<Guid, byte>();

        var consumers = Enumerable.Range(0, lanes).Select(_ => Task.Run(async () =>
        {
            await foreach (var id in queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await _dispatcher.DispatchSafelyAsync(id, ct).ConfigureAwait(false);
                }
                finally
                {
                    inFlight.TryRemove(id, out byte _);
                }
            }
        }, ct)).ToList();

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var due = await _dispatcher.GetDueIdsAsync(_options.OutboxBatchSize + inFlight.Count, ct).ConfigureAwait(false);
                var queued = 0;
                foreach (var id in due)
                {
                    if (!inFlight.TryAdd(id, 0)) continue;
                    await queue.Writer.WriteAsync(id, ct).ConfigureAwait(false);
                    queued++;
                }

                if (queued == 0) await Task.Delay(_options.OutboxPollIntervalMs, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            queue.Writer.TryComplete();
            try { await Task.WhenAll(consumers).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }
}

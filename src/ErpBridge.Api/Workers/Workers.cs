using System.Globalization;
using ErpBridge.Core.Reconciliation;
using ErpBridge.Core.Sync;
using Microsoft.Extensions.Options;

namespace ErpBridge.Api.Workers;

/// <summary>Pulls new store orders and works through inbound replays.</summary>
public sealed class StorePullWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly SyncOptions _options;
    private readonly ILogger<StorePullWorker> _logger;

    public StorePullWorker(IServiceScopeFactory scopes, IOptions<SyncOptions> options, ILogger<StorePullWorker> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableWorkers) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            var moreWaiting = false;
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<InboundReplayProcessor>().ProcessPendingAsync(stoppingToken);
                var result = await scope.ServiceProvider.GetRequiredService<StoreOrderImporter>().PullOnceAsync(stoppingToken);
                // A full page means there is probably more: go again without waiting.
                moreWaiting = !result.Paused && !result.FetchFailed && result.Received >= _options.StorePageSize;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Store pull cycle failed");
            }

            if (!moreWaiting) await Task.Delay(_options.StorePollIntervalMs, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }
}

/// <summary>Delivers due outbox messages to shipping and accounting, continuously.</summary>
public sealed class OutboxWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly SyncOptions _options;
    private readonly ILogger<OutboxWorker> _logger;

    public OutboxWorker(IServiceScopeFactory scopes, IOptions<SyncOptions> options, ILogger<OutboxWorker> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableWorkers) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OutboxPump>().RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // e.g. the database went away; restart the pump after a pause.
                _logger.LogError(ex, "Outbox pump stopped unexpectedly; restarting");
                await Task.Delay(2000, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }
}

/// <summary>Runs reconciliation once a day, at Reconciliation:RunAtUtc, for the previous business day.</summary>
public sealed class ReconciliationScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ReconciliationOptions _options;
    private readonly SyncOptions _syncOptions;
    private readonly TimeProvider _time;
    private readonly ILogger<ReconciliationScheduler> _logger;

    public ReconciliationScheduler(IServiceScopeFactory scopes, IOptions<ReconciliationOptions> options, IOptions<SyncOptions> syncOptions,
        TimeProvider time, ILogger<ReconciliationScheduler> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _syncOptions = syncOptions.Value;
        _time = time;
        _logger = logger;
    }

    public static TimeSpan DelayUntilNextRun(DateTime nowUtc, TimeOnly runAt)
    {
        var today = nowUtc.Date + runAt.ToTimeSpan();
        var next = today > nowUtc ? today : today.AddDays(1);
        return next - nowUtc;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableSchedule || !_syncOptions.EnableWorkers) return;
        var runAt = TimeOnly.ParseExact(_options.RunAtUtc, "HH:mm", CultureInfo.InvariantCulture);

        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = DelayUntilNextRun(_time.GetUtcNow().UtcDateTime, runAt);
            _logger.LogInformation("Next scheduled reconciliation in {Wait}", wait);
            try
            {
                await Task.Delay(wait, _time, stoppingToken);
                var businessDate = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime.AddDays(-1));
                await using var scope = _scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ReconciliationService>().RunAsync(businessDate, new Actor("scheduler"), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Scheduled reconciliation failed");
            }
        }
    }
}

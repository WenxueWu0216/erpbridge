namespace ErpBridge.Core.Common;

public sealed record RetrySettings(int MaxAttempts, TimeSpan BaseDelay, TimeSpan MaxDelay, double JitterFraction = 0.2);

/// <summary>
/// Small in-process retry helper for reads (pulling the store feed, reconciliation downloads).
/// Writes to external systems do not use this; they retry through the outbox so retries survive restarts.
/// </summary>
public sealed class RetryExecutor
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public RetryExecutor() : this((d, ct) => Task.Delay(d, ct)) { }

    public RetryExecutor(Func<TimeSpan, CancellationToken, Task> delay) => _delay = delay;

    public async Task<T> ExecuteAsync<T>(
        Func<int, CancellationToken, Task<T>> action,
        RetrySettings settings,
        Func<Exception, bool> isTransient,
        Func<int, Exception, TimeSpan, Task>? onRetry,
        CancellationToken ct)
    {
        if (settings.MaxAttempts < 1) throw new ArgumentOutOfRangeException(nameof(settings));

        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await action(attempt, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < settings.MaxAttempts && isTransient(ex) && !ct.IsCancellationRequested)
            {
                var wait = Backoff.Compute(attempt, settings.BaseDelay, settings.MaxDelay, settings.JitterFraction);
                if (onRetry is not null) await onRetry(attempt, ex, wait).ConfigureAwait(false);
                await _delay(wait, ct).ConfigureAwait(false);
            }
        }
    }
}

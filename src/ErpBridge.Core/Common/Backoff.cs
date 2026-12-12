namespace ErpBridge.Core.Common;

public static class Backoff
{
    /// <summary>
    /// Exponential backoff: attempt 1 waits <paramref name="baseDelay"/>, attempt 2 twice that, and so on,
    /// capped at <paramref name="maxDelay"/>. Jitter spreads the delay by +/- <paramref name="jitterFraction"/>
    /// so that many messages failing together do not retry together.
    /// </summary>
    public static TimeSpan Compute(int attempt, TimeSpan baseDelay, TimeSpan maxDelay, double jitterFraction = 0.2, Random? random = null)
    {
        if (attempt < 1) throw new ArgumentOutOfRangeException(nameof(attempt), "Attempt numbers start at 1.");
        if (jitterFraction is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(jitterFraction));

        var exponent = Math.Min(attempt - 1, 30);
        var raw = baseDelay.TotalMilliseconds * Math.Pow(2, exponent);
        var capped = Math.Min(raw, maxDelay.TotalMilliseconds);

        if (jitterFraction > 0)
        {
            var rng = random ?? Random.Shared;
            var factor = 1 + ((rng.NextDouble() * 2) - 1) * jitterFraction;
            capped *= factor;
        }

        return TimeSpan.FromMilliseconds(Math.Max(0, capped));
    }
}

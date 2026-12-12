using ErpBridge.Core.Common;

namespace ErpBridge.UnitTests;

public class BackoffTests
{
    [Theory]
    [InlineData(1, 1000)]
    [InlineData(2, 2000)]
    [InlineData(3, 4000)]
    [InlineData(4, 8000)]
    public void Delay_doubles_with_each_attempt_without_jitter(int attempt, double expectedMs)
    {
        var delay = Backoff.Compute(attempt, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), jitterFraction: 0);
        Assert.Equal(expectedMs, delay.TotalMilliseconds);
    }

    [Fact]
    public void Delay_is_capped_at_the_maximum()
    {
        var delay = Backoff.Compute(20, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), jitterFraction: 0);
        Assert.Equal(TimeSpan.FromSeconds(30), delay);
    }

    [Fact]
    public void Jitter_stays_within_the_configured_band()
    {
        var random = new Random(42);
        for (var i = 0; i < 1000; i++)
        {
            var ms = Backoff.Compute(3, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), 0.2, random).TotalMilliseconds;
            Assert.InRange(ms, 3200, 4800);
        }
    }

    [Fact]
    public void Attempt_numbers_start_at_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Backoff.Compute(0, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10)));
    }
}

public class RetryExecutorTests
{
    private static readonly RetrySettings FourAttempts = new(4, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5), 0);

    [Fact]
    public async Task Transient_failures_are_retried_until_success()
    {
        var delays = new List<TimeSpan>();
        var retry = new RetryExecutor((d, _) => { delays.Add(d); return Task.CompletedTask; });
        var calls = 0;

        var result = await retry.ExecuteAsync((_, _) =>
        {
            calls++;
            if (calls < 3) throw new TimeoutException();
            return Task.FromResult("ok");
        }, FourAttempts, _ => true, null, CancellationToken.None);

        Assert.Equal("ok", result);
        Assert.Equal(3, calls);
        Assert.Equal(new[] { 100d, 200d }, delays.Select(d => d.TotalMilliseconds));
    }

    [Fact]
    public async Task Permanent_failures_are_not_retried()
    {
        var retry = new RetryExecutor((_, _) => Task.CompletedTask);
        var calls = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => retry.ExecuteAsync<int>((_, _) =>
        {
            calls++;
            throw new InvalidOperationException("bad request");
        }, FourAttempts, ex => ex is TimeoutException, null, CancellationToken.None));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Gives_up_after_max_attempts_and_rethrows_the_last_error()
    {
        var retries = new List<int>();
        var retry = new RetryExecutor((_, _) => Task.CompletedTask);

        await Assert.ThrowsAsync<TimeoutException>(() => retry.ExecuteAsync<int>(
            (_, _) => throw new TimeoutException(), FourAttempts, _ => true,
            (attempt, _, _) => { retries.Add(attempt); return Task.CompletedTask; }, CancellationToken.None));

        Assert.Equal(new[] { 1, 2, 3 }, retries);
    }
}

public class PercentileTests
{
    [Fact]
    public void Nearest_rank_percentiles()
    {
        var values = Enumerable.Range(1, 100).Select(i => (double)i).ToList();
        Assert.Equal(50, Percentiles.Of(values, 50));
        Assert.Equal(95, Percentiles.Of(values, 95));
        Assert.Equal(100, Percentiles.Of(values, 100));
    }

    [Fact]
    public void Empty_input_has_no_percentile()
    {
        Assert.Null(Percentiles.Of(Array.Empty<double>(), 50));
        Assert.Null(Percentiles.Summary(Array.Empty<double>()).P95);
    }
}

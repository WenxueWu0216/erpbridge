using System.Net;
using ErpBridge.Api.Workers;
using ErpBridge.Core.Domain;
using ErpBridge.Core.External;
using ErpBridge.Mocks.Common;

namespace ErpBridge.UnitTests;

public class FaultInjectorTests
{
    [Fact]
    public void Zero_rates_never_inject()
    {
        var f = new FaultInjector(TimeProvider.System, new FaultSettings { Seed = 1 });
        Assert.All(Enumerable.Range(0, 1000), _ => Assert.Equal(RequestFault.None, f.DecideRequestFault()));
    }

    [Fact]
    public void Injected_rate_is_close_to_the_configured_rate()
    {
        var f = new FaultInjector(TimeProvider.System, new FaultSettings { TimeoutRate = 0.03, ErrorRate = 0.07, Seed = 7 });
        var results = Enumerable.Range(0, 20_000).Select(_ => f.DecideRequestFault()).ToList();
        Assert.InRange(results.Count(r => r != RequestFault.None) / 20_000.0, 0.09, 0.11);
        Assert.InRange(results.Count(r => r == RequestFault.Timeout) / 20_000.0, 0.025, 0.035);
    }

    [Fact]
    public void Outage_rejects_every_request_until_it_ends()
    {
        var f = new FaultInjector(TimeProvider.System);
        f.StartOutage(TimeSpan.FromMinutes(5));
        Assert.Equal(RequestFault.Outage, f.DecideRequestFault());
        f.EndOutage();
        Assert.Equal(RequestFault.None, f.DecideRequestFault());
    }

    [Theory]
    [InlineData(-0.1, 0)]
    [InlineData(0.7, 0.7)]
    public void Invalid_settings_are_refused(double timeoutRate, double errorRate)
    {
        var f = new FaultInjector(TimeProvider.System);
        Assert.ThrowsAny<ArgumentException>(() => f.Update(new FaultSettings { TimeoutRate = timeoutRate, ErrorRate = errorRate }));
    }
}

public class IdempotentRecordStoreTests
{
    [Fact]
    public void Same_key_returns_the_original_record_and_creates_nothing()
    {
        var store = new IdempotentRecordStore<string>();
        var first = store.GetOrCreate("k1", () => "record-1");
        var second = store.GetOrCreate("k1", () => "record-2");

        Assert.True(first.Created);
        Assert.False(second.Created);
        Assert.Equal("record-1", second.Record);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void Concurrent_calls_with_one_key_create_exactly_one_record()
    {
        var store = new IdempotentRecordStore<object>();
        Parallel.For(0, 200, _ => store.GetOrCreate("same-key", () => new object()));
        Assert.Equal(1, store.Count);
    }
}

public class ExternalFailureClassificationTests
{
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.RequestTimeout, true)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.UnprocessableEntity, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    public void Server_errors_are_transient_and_client_errors_are_not(HttpStatusCode status, bool transient)
    {
        var kind = ExternalCallException.ClassifyStatus(status);
        Assert.Equal(transient, new ExternalCallException(ExternalSystem.Shipping, kind, "x").IsTransient);
    }

    [Fact]
    public void Timeouts_and_unreadable_responses_are_transient()
    {
        Assert.True(new ExternalCallException(ExternalSystem.Accounting, ExternalFailureKind.Timeout, "x").IsTransient);
        Assert.True(new ExternalCallException(ExternalSystem.Accounting, ExternalFailureKind.BadResponse, "x").IsTransient);
    }
}

public class ReconciliationScheduleTests
{
    [Fact]
    public void Next_run_is_later_today_when_the_time_has_not_passed()
    {
        var wait = ReconciliationScheduler.DelayUntilNextRun(new DateTime(2026, 12, 1, 1, 0, 0, DateTimeKind.Utc), new TimeOnly(2, 0));
        Assert.Equal(TimeSpan.FromHours(1), wait);
    }

    [Fact]
    public void Next_run_is_tomorrow_when_the_time_has_passed()
    {
        var wait = ReconciliationScheduler.DelayUntilNextRun(new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc), new TimeOnly(2, 0));
        Assert.Equal(TimeSpan.FromHours(23), wait);
    }
}

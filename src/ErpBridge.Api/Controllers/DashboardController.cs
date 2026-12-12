using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ErpBridge.Api.Controllers;

public sealed record SystemStats(
    ExternalSystem System, SyncDirection Direction, int Success, int Recovered, int Duplicates, int Retries, int Failed, int DeadLettered,
    double? AttemptSuccessRate, double? DeliverySuccessRate, double? P50LatencyMs, double? P95LatencyMs);

public sealed record ThroughputBucket(DateTime Start, int Success, int Retries, int Failures);

public sealed record DashboardSummary(
    int WindowHours, DateTime GeneratedAt, IReadOnlyList<SystemStats> Systems,
    int OrdersImported, int OrdersCompleted, int OrdersOnHold, double? EndToEndP50Ms, double? EndToEndP95Ms,
    int OutboxPending, int DeadLettersOpen, int DeadLettersReplaying,
    ReconciliationRunSummary? LastReconciliation, IReadOnlyList<ThroughputBucket> Throughput, IReadOnlyList<SyncChannelState> Channels);

[ApiController]
[Route("api/dashboard")]
public sealed class DashboardController : ControllerBase
{
    private readonly ErpDbContext _db;
    private readonly TimeProvider _time;

    public DashboardController(ErpDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
    }

    /// <summary>
    /// Health of the integration over the last N hours. "Attempt success rate" counts every try;
    /// "delivery success rate" counts records that eventually got through versus those that were dead-lettered.
    /// </summary>
    [HttpGet("summary")]
    public async Task<DashboardSummary> Summary([FromQuery] int hours = 24, CancellationToken ct = default)
    {
        hours = Math.Clamp(hours, 1, 24 * 31);
        var now = _time.GetUtcNow().UtcDateTime;
        var since = now.AddHours(-hours);

        var counts = await _db.SyncLog.AsNoTracking()
            .Where(l => l.Timestamp >= since)
            .GroupBy(l => new { l.System, l.Direction, l.Outcome })
            .Select(g => new { g.Key.System, g.Key.Direction, g.Key.Outcome, Count = g.Count() })
            .ToListAsync(ct);

        var latencies = await _db.SyncLog.AsNoTracking()
            .Where(l => l.Timestamp >= since && l.LatencyMs != null && (l.Outcome == SyncOutcome.Success || l.Outcome == SyncOutcome.Recovered))
            .Select(l => new { l.System, l.Direction, Latency = l.LatencyMs!.Value })
            .ToListAsync(ct);

        var systems = counts.Select(c => (c.System, c.Direction)).Distinct().OrderBy(k => k.Direction).ThenBy(k => k.System).Select(key =>
        {
            int N(SyncOutcome o) => counts.Where(c => c.System == key.System && c.Direction == key.Direction && c.Outcome == o).Sum(c => c.Count);
            var success = N(SyncOutcome.Success);
            var recovered = N(SyncOutcome.Recovered);
            var retries = N(SyncOutcome.Retry);
            var failed = N(SyncOutcome.Failed);
            var dead = N(SyncOutcome.DeadLettered);
            var attempts = success + recovered + retries + failed + dead;
            var finished = success + recovered + dead;
            var lat = Percentiles.Summary(latencies.Where(l => l.System == key.System && l.Direction == key.Direction).Select(l => (double)l.Latency));
            return new SystemStats(key.System, key.Direction, success, recovered, N(SyncOutcome.Duplicate), retries, failed, dead,
                attempts == 0 ? null : (double)(success + recovered) / attempts,
                finished == 0 ? null : (double)(success + recovered) / finished,
                lat.P50, lat.P95);
        }).ToList();

        var completed = await _db.Orders.AsNoTracking()
            .Where(o => o.CompletedAt != null && o.CompletedAt >= since)
            .Select(o => new { o.OrderDate, CompletedAt = o.CompletedAt!.Value })
            .ToListAsync(ct);
        var e2e = Percentiles.Summary(completed.Select(o => (o.CompletedAt - o.OrderDate).TotalMilliseconds));

        var bucketMinutes = hours <= 2 ? 5 : hours <= 24 ? 60 : 24 * 60;
        var events = await _db.SyncLog.AsNoTracking()
            .Where(l => l.Timestamp >= since && l.Outcome != SyncOutcome.Duplicate && l.Outcome != SyncOutcome.Skipped)
            .Select(l => new { l.Timestamp, l.Outcome })
            .ToListAsync(ct);
        var throughput = events
            .GroupBy(e => new DateTime(e.Timestamp.Ticks - e.Timestamp.Ticks % TimeSpan.FromMinutes(bucketMinutes).Ticks, DateTimeKind.Utc))
            .OrderBy(g => g.Key)
            .Select(g => new ThroughputBucket(g.Key,
                g.Count(e => e.Outcome is SyncOutcome.Success or SyncOutcome.Recovered),
                g.Count(e => e.Outcome == SyncOutcome.Retry),
                g.Count(e => e.Outcome is SyncOutcome.Failed or SyncOutcome.DeadLettered)))
            .ToList();

        var last = await _db.ReconciliationRuns.AsNoTracking().OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);

        return new DashboardSummary(
            hours, now, systems,
            await _db.Orders.CountAsync(o => o.ImportedAt >= since, ct),
            completed.Count,
            await _db.Orders.CountAsync(o => o.ImportedAt >= since && o.Status == OrderStatus.OnHold, ct),
            e2e.P50, e2e.P95,
            await _db.OutboxMessages.CountAsync(m => m.Status == OutboxStatus.Pending, ct),
            await _db.DeadLetters.CountAsync(d => d.Status == DeadLetterStatus.Open, ct),
            await _db.DeadLetters.CountAsync(d => d.Status == DeadLetterStatus.Replaying, ct),
            last is null ? null : ReconciliationRunSummary.From(last),
            throughput,
            await _db.ChannelStates.AsNoTracking().OrderBy(c => c.Channel).ToListAsync(ct));
    }
}

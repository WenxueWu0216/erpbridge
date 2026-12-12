using System.Globalization;
using System.Text;
using ErpBridge.Api.Auth;
using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using ErpBridge.Core.Reconciliation;
using ErpBridge.Core.Sync;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ErpBridge.Api.Controllers;

public sealed record ReconciliationRunSummary(
    int Id, DateOnly BusinessDate, DateTime StartedAt, DateTime? CompletedAt, ReconciliationStatus Status, string TriggeredBy,
    int ErpRecordsChecked, int ExternalRecordsChecked, int MismatchCount, string? Error)
{
    public static ReconciliationRunSummary From(ReconciliationRun r) =>
        new(r.Id, r.BusinessDate, r.StartedAt, r.CompletedAt, r.Status, r.TriggeredBy, r.ErpRecordsChecked, r.ExternalRecordsChecked, r.MismatchCount, r.Error);
}

public sealed record MismatchBreakdown(ExternalSystem System, MismatchType Type, int Count);

public sealed record ReconciliationRunDetail(ReconciliationRunSummary Run, IReadOnlyList<MismatchBreakdown> Breakdown);

public sealed record StartReconciliationRequest(DateOnly? BusinessDate);

[ApiController]
[Route("api/reconciliation")]
public sealed class ReconciliationController : ControllerBase
{
    private readonly ErpDbContext _db;
    private readonly ReconciliationService _service;
    private readonly TimeProvider _time;

    public ReconciliationController(ErpDbContext db, ReconciliationService service, TimeProvider time)
    {
        _db = db;
        _service = service;
        _time = time;
    }

    [HttpGet("runs")]
    public async Task<PagedResult<ReconciliationRunSummary>> Runs([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        (page, pageSize) = Paging.Normalize(page, pageSize);
        var total = await _db.ReconciliationRuns.CountAsync(ct);
        var runs = await _db.ReconciliationRuns.AsNoTracking().OrderByDescending(r => r.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<ReconciliationRunSummary>(runs.Select(ReconciliationRunSummary.From).ToList(), total, page, pageSize);
    }

    [HttpGet("runs/{id:int}")]
    public async Task<ActionResult<ReconciliationRunDetail>> Run(int id, CancellationToken ct)
    {
        var run = await _db.ReconciliationRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null) return NotFound();
        var breakdown = await _db.ReconciliationMismatches.AsNoTracking().Where(m => m.RunId == id)
            .GroupBy(m => new { m.System, m.Type })
            .Select(g => new MismatchBreakdown(g.Key.System, g.Key.Type, g.Count()))
            .ToListAsync(ct);
        return new ReconciliationRunDetail(ReconciliationRunSummary.From(run), breakdown);
    }

    [HttpGet("runs/{id:int}/mismatches")]
    public async Task<PagedResult<ReconciliationMismatch>> Mismatches(int id, [FromQuery] MismatchType? type, [FromQuery] ExternalSystem? system,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        (page, pageSize) = Paging.Normalize(page, pageSize);
        var q = _db.ReconciliationMismatches.AsNoTracking().Where(m => m.RunId == id);
        if (type is not null) q = q.Where(m => m.Type == type);
        if (system is not null) q = q.Where(m => m.System == system);
        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(m => m.System).ThenBy(m => m.Type).ThenBy(m => m.EntityKey)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<ReconciliationMismatch>(items, total, page, pageSize);
    }

    /// <summary>The mismatch report as CSV. Downloads are audited.</summary>
    [HttpGet("runs/{id:int}/report.csv")]
    public async Task<IActionResult> Csv(int id, CancellationToken ct)
    {
        var run = await _db.ReconciliationRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null) return NotFound();
        var mismatches = await _db.ReconciliationMismatches.AsNoTracking().Where(m => m.RunId == id)
            .OrderBy(m => m.System).ThenBy(m => m.Type).ThenBy(m => m.EntityKey).ToListAsync(ct);

        Audit.Add(_db, HttpContext.ToActor(), AuditActions.ReconciliationExport, nameof(ReconciliationRun),
            id.ToString(CultureInfo.InvariantCulture), $"{mismatches.Count} rows", _time.GetUtcNow().UtcDateTime);
        await _db.SaveChangesAsync(ct);

        var csv = ReconciliationCsv.Write(run, mismatches);
        var fileName = $"reconciliation-{run.BusinessDate:yyyy-MM-dd}-run{run.Id}.csv";
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv", fileName);
    }

    /// <summary>Run reconciliation now for a business date (default: today, UTC).</summary>
    [Authorize(Roles = Roles.CanOperate)]
    [HttpPost("runs")]
    public async Task<ActionResult<ReconciliationRunSummary>> Start(StartReconciliationRequest request, CancellationToken ct)
    {
        var date = request.BusinessDate ?? DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        var run = await _service.RunAsync(date, HttpContext.ToActor(), ct);
        return ReconciliationRunSummary.From(run);
    }
}

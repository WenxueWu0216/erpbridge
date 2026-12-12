using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ErpBridge.Api.Controllers;

[ApiController]
[Route("api/sync-logs")]
public sealed class SyncLogsController : ControllerBase
{
    private readonly ErpDbContext _db;

    public SyncLogsController(ErpDbContext db) => _db = db;

    /// <summary>Sync log, newest first, with optional filters.</summary>
    [HttpGet]
    public async Task<PagedResult<SyncLogEntry>> Get(
        [FromQuery] ExternalSystem? system, [FromQuery] SyncDirection? direction, [FromQuery] SyncOutcome? outcome,
        [FromQuery] string? search, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        (page, pageSize) = Paging.Normalize(page, pageSize);
        var q = _db.SyncLog.AsNoTracking();
        if (system is not null) q = q.Where(l => l.System == system);
        if (direction is not null) q = q.Where(l => l.Direction == direction);
        if (outcome is not null) q = q.Where(l => l.Outcome == outcome);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            q = q.Where(l => l.EntityKey.Contains(term) || l.CorrelationId == term);
        }
        if (from is not null) q = q.Where(l => l.Timestamp >= from.Value.ToUniversalTime());
        if (to is not null) q = q.Where(l => l.Timestamp <= to.Value.ToUniversalTime());

        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(l => l.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<SyncLogEntry>(items, total, page, pageSize);
    }
}

internal static class Paging
{
    public static (int Page, int PageSize) Normalize(int page, int pageSize) => (Math.Max(1, page), Math.Clamp(pageSize, 1, 500));
}

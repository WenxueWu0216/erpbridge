using ErpBridge.Api.Auth;
using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using ErpBridge.Core.Sync;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ErpBridge.Api.Controllers;

public sealed record DeadLetterListItem(
    long Id, SyncDirection Direction, ExternalSystem System, string MessageType, string EntityKey, string Reason, string Error,
    int Attempts, DeadLetterStatus Status, int ReplayCount, DateTime CreatedAt, DateTime UpdatedAt, string? LastReplayedBy, DateTime? LastReplayedAt);

public sealed record ReplayRequest(List<long>? Ids, ExternalSystem? System, bool AllOpen = false);

public sealed record ResolveRequest(string Note);

public sealed record DeadLetterCounts(ExternalSystem System, DeadLetterStatus Status, int Count);

[ApiController]
[Route("api/dead-letters")]
public sealed class DeadLettersController : ControllerBase
{
    private readonly ErpDbContext _db;
    private readonly DeadLetterService _service;

    public DeadLettersController(ErpDbContext db, DeadLetterService service)
    {
        _db = db;
        _service = service;
    }

    [HttpGet]
    public async Task<PagedResult<DeadLetterListItem>> Get(
        [FromQuery] DeadLetterStatus? status, [FromQuery] ExternalSystem? system, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        (page, pageSize) = Paging.Normalize(page, pageSize);
        var q = _db.DeadLetters.AsNoTracking();
        if (status is not null) q = q.Where(d => d.Status == status);
        if (system is not null) q = q.Where(d => d.System == system);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(d => d.EntityKey.Contains(search.Trim()));

        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(d => d.UpdatedAt).ThenByDescending(d => d.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(d => new DeadLetterListItem(d.Id, d.Direction, d.System, d.MessageType, d.EntityKey, d.Reason, d.Error, d.Attempts,
                d.Status, d.ReplayCount, d.CreatedAt, d.UpdatedAt, d.LastReplayedBy, d.LastReplayedAt))
            .ToListAsync(ct);
        return new PagedResult<DeadLetterListItem>(items, total, page, pageSize);
    }

    [HttpGet("counts")]
    public async Task<List<DeadLetterCounts>> Counts(CancellationToken ct) =>
        await _db.DeadLetters.AsNoTracking()
            .GroupBy(d => new { d.System, d.Status })
            .Select(g => new DeadLetterCounts(g.Key.System, g.Key.Status, g.Count()))
            .ToListAsync(ct);

    /// <summary>Full dead letter including the payload that failed.</summary>
    [HttpGet("{id:long}")]
    public async Task<ActionResult<DeadLetter>> GetOne(long id, CancellationToken ct)
    {
        var dl = await _db.DeadLetters.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        return dl is null ? NotFound() : dl;
    }

    [Authorize(Roles = Roles.CanOperate)]
    [HttpPost("{id:long}/replay")]
    public async Task<ActionResult<ReplayRequestResult>> ReplayOne(long id, CancellationToken ct)
    {
        var result = await _service.ReplayAsync(new[] { id }, HttpContext.ToActor(), ct);
        return result.Queued == 0 ? Conflict(new { error = "Dead letter not found or not open." }) : result;
    }

    /// <summary>Replay several dead letters by id, or every open one (optionally for one system).</summary>
    [Authorize(Roles = Roles.CanOperate)]
    [HttpPost("replay")]
    public async Task<ActionResult<ReplayRequestResult>> Replay(ReplayRequest request, CancellationToken ct)
    {
        if (request.AllOpen) return await _service.ReplayAllOpenAsync(request.System, HttpContext.ToActor(), ct);
        if (request.Ids is null || request.Ids.Count == 0) return BadRequest(new { error = "Give ids, or set allOpen." });
        if (request.Ids.Count > 1000) return BadRequest(new { error = "At most 1000 ids per request." });
        return await _service.ReplayAsync(request.Ids, HttpContext.ToActor(), ct);
    }

    [Authorize(Roles = Roles.CanOperate)]
    [HttpPost("{id:long}/resolve")]
    public async Task<IActionResult> Resolve(long id, ResolveRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Note)) return BadRequest(new { error = "A note explaining the resolution is required." });
        return await _service.ResolveAsync(id, request.Note.Trim(), HttpContext.ToActor(), ct)
            ? NoContent()
            : Conflict(new { error = "Dead letter not found or not open." });
    }
}

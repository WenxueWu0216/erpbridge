using ErpBridge.Api.Auth;
using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using ErpBridge.Core.Sync;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ErpBridge.Api.Controllers;

[ApiController]
[Route("api/audit")]
[Authorize(Roles = Roles.Admin)]
public sealed class AuditController : ControllerBase
{
    private readonly ErpDbContext _db;

    public AuditController(ErpDbContext db) => _db = db;

    /// <summary>Audit trail, newest first. Read-only: there is no endpoint that edits or deletes audit rows.</summary>
    [HttpGet]
    public async Task<PagedResult<AuditEntry>> Get([FromQuery] string? username, [FromQuery] string? action,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        (page, pageSize) = Paging.Normalize(page, pageSize);
        var q = _db.AuditLog.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(username))
        {
            var user = username.Trim().ToLowerInvariant();
            q = q.Where(a => a.Username == user);
        }
        if (!string.IsNullOrWhiteSpace(action)) q = q.Where(a => a.Action.StartsWith(action.Trim()));
        if (from is not null) q = q.Where(a => a.Timestamp >= from.Value.ToUniversalTime());
        if (to is not null) q = q.Where(a => a.Timestamp <= to.Value.ToUniversalTime());
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<AuditEntry>(items, total, page, pageSize);
    }
}

public sealed record ChannelUpdate(bool Paused, string? Reason);

[ApiController]
[Route("api/channels")]
public sealed class ChannelsController : ControllerBase
{
    private readonly ErpDbContext _db;
    private readonly TimeProvider _time;

    public ChannelsController(ErpDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
    }

    [HttpGet]
    public async Task<List<SyncChannelState>> Get(CancellationToken ct) =>
        await _db.ChannelStates.AsNoTracking().OrderBy(c => c.Channel).ToListAsync(ct);

    /// <summary>Pause or resume a sync channel, for example during a partner's maintenance window.</summary>
    [Authorize(Roles = Roles.Admin)]
    [HttpPut("{channel}")]
    public async Task<ActionResult<SyncChannelState>> Update(string channel, ChannelUpdate update, CancellationToken ct)
    {
        var state = await _db.ChannelStates.FirstOrDefaultAsync(c => c.Channel == channel, ct);
        if (state is null) return NotFound();
        if (state.IsPaused == update.Paused) return state;

        var now = _time.GetUtcNow().UtcDateTime;
        state.IsPaused = update.Paused;
        state.UpdatedAt = now;
        state.UpdatedBy = User.Username();
        Audit.Add(_db, HttpContext.ToActor(), update.Paused ? AuditActions.SyncChannelPause : AuditActions.SyncChannelResume,
            nameof(SyncChannelState), channel, update.Reason, now);
        await _db.SaveChangesAsync(ct);
        return state;
    }
}

public sealed record UserListItem(int Id, string Username, string DisplayName, UserRole Role, bool IsActive, DateTime? LastLoginAt);

public sealed record RoleUpdate(UserRole Role);

[ApiController]
[Route("api/users")]
[Authorize(Roles = Roles.Admin)]
public sealed class UsersController : ControllerBase
{
    private readonly ErpDbContext _db;
    private readonly TimeProvider _time;

    public UsersController(ErpDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
    }

    [HttpGet]
    public async Task<List<UserListItem>> Get(CancellationToken ct) =>
        await _db.Users.AsNoTracking().OrderBy(u => u.Username)
            .Select(u => new UserListItem(u.Id, u.Username, u.DisplayName, u.Role, u.IsActive, u.LastLoginAt))
            .ToListAsync(ct);

    [HttpPut("{id:int}/role")]
    public async Task<IActionResult> ChangeRole(int id, RoleUpdate update, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return NotFound();
        if (user.Username == User.Username()) return BadRequest(new { error = "You cannot change your own role." });
        if (user.Role == update.Role) return NoContent();

        var now = _time.GetUtcNow().UtcDateTime;
        Audit.Add(_db, HttpContext.ToActor(), AuditActions.UserRoleChange, nameof(AppUser), id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Json.Serialize(new { user.Username, from = user.Role, to = update.Role }), now);
        user.Role = update.Role;
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

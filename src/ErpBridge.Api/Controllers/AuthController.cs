using ErpBridge.Api.Auth;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using ErpBridge.Core.Security;
using ErpBridge.Core.Sync;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ErpBridge.Api.Controllers;

public sealed record LoginRequest(string Username, string Password);

public sealed record UserInfo(string Username, string DisplayName, UserRole Role);

public sealed record LoginResponse(string Token, DateTime ExpiresAt, UserInfo User);

[ApiController]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly ErpDbContext _db;
    private readonly JwtTokenService _tokens;
    private readonly TimeProvider _time;

    public AuthController(ErpDbContext db, JwtTokenService tokens, TimeProvider time)
    {
        _db = db;
        _tokens = tokens;
        _time = time;
    }

    /// <summary>Exchange username and password for a bearer token. Every attempt, good or bad, is audited.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [HttpPost("login")]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest request, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var username = (request.Username ?? string.Empty).Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Username == username, ct);
        var actor = new Actor(string.IsNullOrEmpty(username) ? "anonymous" : username, HttpContext.Connection.RemoteIpAddress?.ToString());

        if (user is null || !user.IsActive || !PasswordHasher.Verify(request.Password ?? string.Empty, user.PasswordHash))
        {
            Audit.Add(_db, actor, AuditActions.LoginFailed, nameof(AppUser), user?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                user is null ? "Unknown user." : user.IsActive ? "Wrong password." : "Account disabled.", now);
            await _db.SaveChangesAsync(ct);
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid username or password.");
        }

        user.LastLoginAt = now;
        Audit.Add(_db, actor, AuditActions.LoginSucceeded, nameof(AppUser), user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), null, now);
        await _db.SaveChangesAsync(ct);

        var token = _tokens.Issue(user);
        return new LoginResponse(token.Token, token.ExpiresAt, new UserInfo(user.Username, user.DisplayName, user.Role));
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<UserInfo>> Me(CancellationToken ct)
    {
        var name = User.Username();
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Username == name, ct);
        return user is null ? NotFound() : new UserInfo(user.Username, user.DisplayName, user.Role);
    }
}

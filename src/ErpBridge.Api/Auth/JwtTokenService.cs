using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using ErpBridge.Core.Domain;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace ErpBridge.Api.Auth;

public sealed class AuthOptions
{
    public const string Section = "Auth";

    public string Issuer { get; set; } = "erpbridge";
    public string Audience { get; set; } = "erpbridge-portal";
    /// <summary>HMAC signing key, at least 32 characters. Supply through configuration/secrets, never commit a real one.</summary>
    public string SigningKey { get; set; } = string.Empty;
    public int TokenLifetimeMinutes { get; set; } = 480;

    public SymmetricSecurityKey GetKey()
    {
        if (string.IsNullOrEmpty(SigningKey) || SigningKey.Length < 32)
            throw new InvalidOperationException("Auth:SigningKey must be set and at least 32 characters long.");
        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey));
    }
}

public sealed record IssuedToken(string Token, DateTime ExpiresAt);

public sealed class JwtTokenService
{
    private readonly AuthOptions _options;
    private readonly TimeProvider _time;

    public JwtTokenService(IOptions<AuthOptions> options, TimeProvider time)
    {
        _options = options.Value;
        _time = time;
    }

    public IssuedToken Issue(AppUser user)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(_options.TokenLifetimeMinutes);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(JwtRegisteredClaimNames.UniqueName, user.Username),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim("display_name", user.DisplayName),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };
        var token = new JwtSecurityToken(_options.Issuer, _options.Audience, claims, now, expires,
            new SigningCredentials(_options.GetKey(), SecurityAlgorithms.HmacSha256));
        return new IssuedToken(new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}

public static class Roles
{
    public const string Admin = nameof(UserRole.Admin);
    public const string Operator = nameof(UserRole.Operator);
    public const string Viewer = nameof(UserRole.Viewer);

    /// <summary>Operators and admins can act (replay, resolve, run reconciliation).</summary>
    public const string CanOperate = Admin + "," + Operator;
    public const string Any = Admin + "," + Operator + "," + Viewer;
}

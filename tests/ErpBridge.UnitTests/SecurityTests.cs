using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ErpBridge.Api.Auth;
using ErpBridge.Core.Domain;
using ErpBridge.Core.Security;
using Microsoft.Extensions.Options;

namespace ErpBridge.UnitTests;

public class PasswordHasherTests
{
    [Fact]
    public void Correct_password_verifies()
    {
        var hash = PasswordHasher.Hash("S3cret!pass");
        Assert.True(PasswordHasher.Verify("S3cret!pass", hash));
    }

    [Fact]
    public void Wrong_password_does_not_verify()
    {
        Assert.False(PasswordHasher.Verify("wrong", PasswordHasher.Hash("S3cret!pass")));
    }

    [Fact]
    public void Same_password_gets_a_different_salt_each_time()
    {
        Assert.NotEqual(PasswordHasher.Hash("same"), PasswordHasher.Hash("same"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plaintext")]
    [InlineData("pbkdf2-sha256$abc$xx$yy")]
    [InlineData("pbkdf2-sha256$1000$not-base64$not-base64")]
    public void Malformed_hashes_never_verify(string stored)
    {
        Assert.False(PasswordHasher.Verify("anything", stored));
    }
}

public class JwtTokenServiceTests
{
    private static JwtTokenService Create() => new(Options.Create(new AuthOptions
    {
        Issuer = "erpbridge",
        Audience = "portal",
        SigningKey = new string('k', 40),
        TokenLifetimeMinutes = 60
    }), TimeProvider.System);

    [Fact]
    public void Token_carries_username_and_role()
    {
        var issued = Create().Issue(new AppUser { Id = 3, Username = "operator", DisplayName = "Op", Role = UserRole.Operator });
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(issued.Token);

        Assert.Equal("operator", jwt.Claims.First(c => c.Type == ClaimTypes.Name).Value);
        Assert.Equal("Operator", jwt.Claims.First(c => c.Type == ClaimTypes.Role).Value);
        Assert.Equal("portal", Assert.Single(jwt.Audiences));
        Assert.True(issued.ExpiresAt > DateTime.UtcNow.AddMinutes(59));
    }

    [Fact]
    public void Short_signing_key_is_refused()
    {
        var service = new JwtTokenService(Options.Create(new AuthOptions { SigningKey = "too-short" }), TimeProvider.System);
        Assert.Throws<InvalidOperationException>(() => service.Issue(new AppUser { Username = "x", Role = UserRole.Viewer }));
    }
}

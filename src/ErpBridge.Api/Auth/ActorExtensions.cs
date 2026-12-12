using System.Security.Claims;
using ErpBridge.Core.Sync;

namespace ErpBridge.Api.Auth;

public static class ActorExtensions
{
    public static Actor ToActor(this HttpContext context) =>
        new(context.User.Identity?.Name ?? "anonymous", context.Connection.RemoteIpAddress?.ToString());

    public static string Username(this ClaimsPrincipal user) => user.Identity?.Name ?? "anonymous";
}

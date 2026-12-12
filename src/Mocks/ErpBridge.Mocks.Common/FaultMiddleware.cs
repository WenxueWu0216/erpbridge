using Microsoft.AspNetCore.Http;

namespace ErpBridge.Mocks.Common;

/// <summary>
/// Applies request-level faults to /api/* routes. A "timeout" is the nasty kind: the request IS processed,
/// then the response is held until the client gives up, so the client cannot tell whether it worked.
/// </summary>
public sealed class FaultMiddleware
{
    private readonly RequestDelegate _next;
    private readonly FaultInjector _faults;

    public FaultMiddleware(RequestDelegate next, FaultInjector faults)
    {
        _next = next;
        _faults = faults;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await _next(context);
            return;
        }

        _faults.Stats.Increment(MockStats.Names.Requests);
        switch (_faults.DecideRequestFault())
        {
            case RequestFault.Outage:
                _faults.Stats.Increment(MockStats.Names.OutageRejections);
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new { error = "Service unavailable (injected outage)." });
                return;

            case RequestFault.Error:
                _faults.Stats.Increment(MockStats.Names.ErrorsInjected);
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsJsonAsync(new { error = "Internal server error (injected)." });
                return;

            case RequestFault.Timeout:
                _faults.Stats.Increment(MockStats.Names.TimeoutsInjected);
                await ProcessThenStallAsync(context);
                return;

            default:
                await _next(context);
                return;
        }
    }

    private async Task ProcessThenStallAsync(HttpContext context)
    {
        var original = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await _next(context);
            await Task.Delay(_faults.Settings.TimeoutDelayMs, context.RequestAborted);
            buffer.Position = 0;
            context.Response.Body = original;
            await buffer.CopyToAsync(original, context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
            // The client gave up, as intended. The work above has already happened.
        }
        finally
        {
            context.Response.Body = original;
        }
    }
}

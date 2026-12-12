using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ErpBridge.Mocks.Common;

public sealed record OutageRequest(int Seconds);

public sealed record ListPage<T>(List<T> Items, int Total, int Page, int PageSize);

public static class MockHost
{
    /// <summary>Common setup for the three mocks: JSON options, the fault injector (seeded from "Faults" config) and its middleware.</summary>
    public static WebApplicationBuilder CreateBuilder(string[] args, Action<WebApplicationBuilder>? configure)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        var initial = builder.Configuration.GetSection("Faults").Get<FaultSettings>() ?? new FaultSettings();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(sp => new FaultInjector(sp.GetRequiredService<TimeProvider>(), initial));
        configure?.Invoke(builder);
        return builder;
    }

    public static WebApplication UseMockDefaults(this WebApplication app, string systemName)
    {
        app.UseMiddleware<FaultMiddleware>();
        app.MapGet("/health", () => Results.Ok(new { status = "ok", system = systemName }));
        app.MapFaultControl();
        return app;
    }

    /// <summary>Control endpoints. Not under /api, so faults never apply to them.</summary>
    public static IEndpointRouteBuilder MapFaultControl(this IEndpointRouteBuilder app)
    {
        app.MapGet("/_faults", (FaultInjector f) => Results.Ok(new { settings = f.Settings, outageUntil = f.OutageUntil }));
        app.MapPut("/_faults", (FaultSettings settings, FaultInjector f) =>
        {
            try
            {
                f.Update(settings);
                return Results.Ok(f.Settings);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
        app.MapPost("/_faults/outage", (OutageRequest request, FaultInjector f) =>
        {
            if (request.Seconds <= 0) f.EndOutage();
            else f.StartOutage(TimeSpan.FromSeconds(request.Seconds));
            return Results.Ok(new { outageUntil = f.OutageUntil });
        });
        app.MapGet("/_stats", (FaultInjector f) => Results.Ok(f.Stats.Snapshot()));
        app.MapPost("/_stats/reset", (FaultInjector f) =>
        {
            f.Stats.Reset();
            return Results.NoContent();
        });
        return app;
    }

    public static ListPage<T> Paginate<T>(List<T> all, int page, int pageSize)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 5000);
        return new ListPage<T>(all.Skip((page - 1) * pageSize).Take(pageSize).ToList(), all.Count, page, pageSize);
    }
}

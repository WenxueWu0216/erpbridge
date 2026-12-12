using ErpBridge.Core.Data;
using ErpBridge.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace ErpBridge.Api.Infrastructure;

public static class StartupDatabase
{
    /// <summary>Applies migrations and seed data, waiting for the database container to come up (up to ~2 minutes).</summary>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct)
    {
        var options = services.GetRequiredService<DatabaseOptions>();
        if (!options.MigrateOnStartup) return;

        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("StartupDatabase");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
                await DbInitializer.InitializeAsync(db, scope.ServiceProvider.GetRequiredService<IOptions<SeedUsersOptions>>().Value,
                    scope.ServiceProvider.GetRequiredService<TimeProvider>(), logger, ct);
                logger.LogInformation("Database ready ({Provider})", options.Provider);
                return;
            }
            catch (Exception ex) when (attempt < 40 && ex is not OperationCanceledException)
            {
                logger.LogWarning("Database not ready (attempt {Attempt}): {Message}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }
    }
}

public sealed class DatabaseHealthCheck : IHealthCheck
{
    private readonly IDbContextFactory<ErpDbContext> _factory;

    public DatabaseHealthCheck(IDbContextFactory<ErpDbContext> factory) => _factory = factory;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Cannot connect to the database.");
    }
}

using ErpBridge.Core.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace ErpBridge.Infrastructure;

/// <summary>
/// The only place that knows which database is in use. Everything else talks to <see cref="ErpDbContext"/>.
/// Each provider keeps its own migrations assembly, because migration SQL is provider-specific.
/// </summary>
public static class DatabaseRegistration
{
    public const string SqlServerMigrationsAssembly = "ErpBridge.Migrations.SqlServer";
    public const string PostgresMigrationsAssembly = "ErpBridge.Migrations.Postgres";

    public static IServiceCollection AddErpDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(DatabaseOptions.Section).Get<DatabaseOptions>() ?? new DatabaseOptions();
        return services.AddErpDatabase(options);
    }

    public static IServiceCollection AddErpDatabase(this IServiceCollection services, DatabaseOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("Database:ConnectionString is not configured.");

        services.AddSingleton(options);
        services.AddDbContextFactory<ErpDbContext>(builder => Configure(builder, options));
        services.TryAddScoped(sp => sp.GetRequiredService<IDbContextFactory<ErpDbContext>>().CreateDbContext());
        services.AddSingleton<IDbErrorClassifier, ProviderErrorClassifier>();
        return services;
    }

    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder builder, DatabaseOptions options)
    {
        return options.Provider switch
        {
            DatabaseProvider.SqlServer => builder.UseSqlServer(options.ConnectionString, sql =>
            {
                sql.MigrationsAssembly(SqlServerMigrationsAssembly);
                sql.CommandTimeout(60);
            }),
            DatabaseProvider.Postgres => builder.UseNpgsql(options.ConnectionString, pg =>
            {
                pg.MigrationsAssembly(PostgresMigrationsAssembly);
                pg.CommandTimeout(60);
            }),
            _ => throw new InvalidOperationException($"Unknown database provider {options.Provider}.")
        };
    }

    public static DbContextOptions<ErpDbContext> BuildOptions(DatabaseOptions options)
    {
        var builder = new DbContextOptionsBuilder<ErpDbContext>();
        Configure(builder, options);
        return builder.Options;
    }
}

public sealed class ProviderErrorClassifier : IDbErrorClassifier
{
    public bool IsUniqueViolation(DbUpdateException exception) => exception.InnerException switch
    {
        SqlException sql => sql.Number is 2601 or 2627,
        PostgresException pg => pg.SqlState == PostgresErrorCodes.UniqueViolation,
        _ => false
    };
}

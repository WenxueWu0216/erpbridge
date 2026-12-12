using ErpBridge.Core.Data;
using ErpBridge.Infrastructure;
using Microsoft.EntityFrameworkCore.Design;

namespace ErpBridge.Api.Infrastructure;

/// <summary>
/// Used only by "dotnet ef". Pick the provider after "--", for example:
/// dotnet ef migrations add Name --project src/ErpBridge.Migrations.Postgres --startup-project src/ErpBridge.Api -- --provider Postgres
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ErpDbContext>
{
    public ErpDbContext CreateDbContext(string[] args)
    {
        var provider = DatabaseProvider.SqlServer;
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == "--provider") provider = Enum.Parse<DatabaseProvider>(args[i + 1], ignoreCase: true);

        var options = new DatabaseOptions
        {
            Provider = provider,
            // Never opened at design time; migrations are generated from the model.
            ConnectionString = provider == DatabaseProvider.SqlServer
                ? "Server=localhost;Database=ErpBridge;Trusted_Connection=False;TrustServerCertificate=True"
                : "Host=localhost;Database=erpbridge"
        };
        return new ErpDbContext(DatabaseRegistration.BuildOptions(options));
    }
}

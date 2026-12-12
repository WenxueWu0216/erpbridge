using System.Net.Http.Json;
using DotNet.Testcontainers.Containers;
using ErpBridge.Core;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using ErpBridge.Infrastructure;
using ErpBridge.Mocks.Accounting;
using ErpBridge.Mocks.Common;
using ErpBridge.Mocks.Shipping;
using ErpBridge.Mocks.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace ErpBridge.IntegrationTests;

/// <summary>
/// One real database container and three in-process mock partner systems, shared by every integration test.
/// The database comes from ERPBRIDGE_TEST_DB: "SqlServer" (default) or "Postgres".
/// </summary>
public sealed class IntegrationFixture : IAsyncLifetime
{
    public const string SigningKey = "integration-test-signing-key-0123456789-abcdef";

    private IContainer? _container;
    private readonly List<WebApplication> _mocks = new();
    private readonly Dictionary<ExternalSystem, WebApplication> _mockBySystem = new();

    public DatabaseProvider Provider { get; } =
        Enum.Parse<DatabaseProvider>(Environment.GetEnvironmentVariable("ERPBRIDGE_TEST_DB") ?? "SqlServer", ignoreCase: true);

    public string ConnectionString { get; private set; } = string.Empty;
    public ServiceProvider Services { get; private set; } = null!;
    public IReadOnlyDictionary<string, string?> EngineSettings { get; } = new Dictionary<string, string?>
    {
        ["Sync:EnableWorkers"] = "false",
        ["Sync:BaseBackoffMs"] = "10",
        ["Sync:MaxBackoffMs"] = "50",
        ["Sync:MaxAttempts"] = "3",
        ["Sync:StoreFetchMaxAttempts"] = "3",
        ["Sync:StorePageSize"] = "500",
        ["ExternalSystems:StoreBaseUrl"] = "http://store",
        ["ExternalSystems:ShippingBaseUrl"] = "http://shipping",
        ["ExternalSystems:AccountingBaseUrl"] = "http://accounting",
        ["ExternalSystems:RequestTimeoutMs"] = "500",
        ["Reconciliation:EnableSchedule"] = "false",
        ["Reconciliation:FetchMaxAttempts"] = "3"
    };

    public async Task InitializeAsync()
    {
        if (Provider == DatabaseProvider.SqlServer)
        {
            var sql = new MsSqlBuilder().WithImage("mcr.microsoft.com/mssql/server:2022-latest").Build();
            _container = sql;
            await sql.StartAsync();
            ConnectionString = sql.GetConnectionString();
        }
        else
        {
            var pg = new PostgreSqlBuilder().WithImage("postgres:17").Build();
            _container = pg;
            await pg.StartAsync();
            ConnectionString = pg.GetConnectionString();
        }

        await StartMockAsync(ExternalSystem.Store, b => StoreMockApp.Create(Array.Empty<string>(), b));
        await StartMockAsync(ExternalSystem.Shipping, b => ShippingMockApp.Create(Array.Empty<string>(), b));
        await StartMockAsync(ExternalSystem.Accounting, b => AccountingMockApp.Create(Array.Empty<string>(), b));

        var config = new ConfigurationBuilder().AddInMemoryCollection(EngineSettings).Build();
        var services = new ServiceCollection();
        services.AddLogging(l => l.SetMinimumLevel(LogLevel.Warning));
        services.AddErpDatabase(new DatabaseOptions { Provider = Provider, ConnectionString = ConnectionString });
        services.AddErpBridgeCore(config, CreateHandler);
        Services = services.BuildServiceProvider();

        await using var db = Services.GetRequiredService<IDbContextFactory<ErpDbContext>>().CreateDbContext();
        await DbInitializer.InitializeAsync(db, new SeedUsersOptions(), TimeProvider.System, NullLogger.Instance, CancellationToken.None);
    }

    private async Task StartMockAsync(ExternalSystem system, Func<Action<WebApplicationBuilder>, WebApplication> create)
    {
        var app = create(b =>
        {
            b.WebHost.UseTestServer();
            b.Logging.SetMinimumLevel(LogLevel.Warning);
        });
        await app.StartAsync();
        _mocks.Add(app);
        _mockBySystem[system] = app;
    }

    public HttpMessageHandler CreateHandler(ExternalSystem system) => _mockBySystem[system].GetTestServer().CreateHandler();

    /// <summary>Client for a mock's own control endpoints (/_faults, /_admin, /_stats).</summary>
    public HttpClient MockClient(ExternalSystem system) => new(CreateHandler(system)) { BaseAddress = new Uri("http://mock") };

    public async Task SetFaultsAsync(ExternalSystem system, FaultSettings settings)
    {
        using var client = MockClient(system);
        (await client.PutAsJsonAsync("/_faults", settings)).EnsureSuccessStatusCode();
    }

    public async Task ClearAllFaultsAsync()
    {
        foreach (var system in new[] { ExternalSystem.Store, ExternalSystem.Shipping, ExternalSystem.Accounting })
        {
            await SetFaultsAsync(system, new FaultSettings { TimeoutDelayMs = 1500 });
            using var client = MockClient(system);
            (await client.PostAsJsonAsync("/_faults/outage", new OutageRequest(0))).EnsureSuccessStatusCode();
        }
    }

    public async Task<List<string>> GenerateStoreOrdersAsync(int count)
    {
        using var client = MockClient(ExternalSystem.Store);
        var response = await client.PostAsJsonAsync("/_admin/orders/generate", new GenerateRequest(count));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<GenerateResult>())!.OrderIds;
    }

    public async Task<long> MockStatAsync(ExternalSystem system, string name)
    {
        using var client = MockClient(system);
        var stats = await client.GetFromJsonAsync<Dictionary<string, long>>("/_stats");
        return stats!.GetValueOrDefault(name);
    }

    public ErpDbContext CreateDb() => Services.GetRequiredService<IDbContextFactory<ErpDbContext>>().CreateDbContext();

    public AsyncServiceScope CreateScope() => Services.CreateAsyncScope();

    public async Task DisposeAsync()
    {
        foreach (var app in _mocks) await app.DisposeAsync();
        if (Services is not null) await Services.DisposeAsync();
        if (_container is not null) await _container.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class IntegrationCollection : ICollectionFixture<IntegrationFixture>
{
    public const string Name = "integration";
}

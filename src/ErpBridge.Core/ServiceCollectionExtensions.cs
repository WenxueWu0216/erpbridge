using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using ErpBridge.Core.External;
using ErpBridge.Core.Reconciliation;
using ErpBridge.Core.Sync;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ErpBridge.Core;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the sync engine, reconciliation and the external-system clients.
    /// <paramref name="primaryHandler"/> lets tests route the clients to in-process mock servers.
    /// </summary>
    public static IServiceCollection AddErpBridgeCore(
        this IServiceCollection services, IConfiguration configuration, Func<ExternalSystem, HttpMessageHandler>? primaryHandler = null)
    {
        services.Configure<SyncOptions>(configuration.GetSection(SyncOptions.Section));
        services.Configure<ExternalSystemsOptions>(configuration.GetSection(ExternalSystemsOptions.Section));
        services.Configure<ReconciliationOptions>(configuration.GetSection(ReconciliationOptions.Section));
        services.Configure<SeedUsersOptions>(configuration.GetSection(SeedUsersOptions.Section));

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<RetryExecutor>();
        services.AddSingleton<SyncLogWriter>();
        services.AddSingleton<ChannelControl>();

        services.AddScoped<StoreOrderImporter>();
        services.AddScoped<InboundReplayProcessor>();
        services.AddScoped<OutboxDispatcher>();
        services.AddScoped<OutboxPump>();
        services.AddScoped<DeadLetterService>();
        services.AddScoped<ReconciliationService>();

        AddClient<IStoreClient, StoreClient>(services, ExternalSystem.Store, o => o.StoreBaseUrl, primaryHandler);
        AddClient<IShippingClient, ShippingClient>(services, ExternalSystem.Shipping, o => o.ShippingBaseUrl, primaryHandler);
        AddClient<IAccountingClient, AccountingClient>(services, ExternalSystem.Accounting, o => o.AccountingBaseUrl, primaryHandler);
        return services;
    }

    private static void AddClient<TClient, TImpl>(IServiceCollection services, ExternalSystem system,
        Func<ExternalSystemsOptions, string> baseUrl, Func<ExternalSystem, HttpMessageHandler>? primaryHandler)
        where TClient : class
        where TImpl : class, TClient
    {
        var builder = services.AddHttpClient<TClient, TImpl>((sp, client) =>
        {
            var options = sp.GetRequiredService<IOptions<ExternalSystemsOptions>>().Value;
            client.BaseAddress = new Uri(baseUrl(options));
            // Each call sets its own timeout (ExternalSystemsOptions.RequestTimeoutMs).
            client.Timeout = Timeout.InfiniteTimeSpan;
        });
        if (primaryHandler is not null) builder.ConfigurePrimaryHttpMessageHandler(() => primaryHandler(system));
    }
}

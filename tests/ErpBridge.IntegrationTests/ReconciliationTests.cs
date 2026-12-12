using System.Net.Http.Json;
using ErpBridge.Core.Domain;
using ErpBridge.Core.Reconciliation;
using ErpBridge.Core.Sync;
using ErpBridge.Mocks.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ErpBridge.IntegrationTests;

[Collection(IntegrationCollection.Name)]
public sealed class ReconciliationTests : IAsyncLifetime
{
    private readonly IntegrationFixture _f;

    public ReconciliationTests(IntegrationFixture fixture) => _f = fixture;

    public Task InitializeAsync() => _f.ClearAllFaultsAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Reconciliation_finds_every_injected_difference()
    {
        await _f.GenerateStoreOrdersAsync(8);
        await using (var scope = _f.CreateScope())
        {
            var importer = scope.ServiceProvider.GetRequiredService<StoreOrderImporter>();
            while ((await importer.PullOnceAsync(CancellationToken.None)).Received > 0) { }
            var dispatcher = scope.ServiceProvider.GetRequiredService<OutboxDispatcher>();
            for (var i = 0; i < 30 && await dispatcher.DispatchDueAsync(CancellationToken.None) > 0; i++) await Task.Delay(30);
        }

        // Ground truth: an order the ERP never pulled, and deliberate damage in the partner systems.
        var notPulled = (await _f.GenerateStoreOrdersAsync(1))[0];
        TamperResult accounting, shipping;
        using (var client = _f.MockClient(ExternalSystem.Accounting))
            accounting = (await (await client.PostAsJsonAsync("/_admin/tamper", new TamperRequest(1, 1, 2))).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<TamperResult>())!;
        using (var client = _f.MockClient(ExternalSystem.Shipping))
            shipping = (await (await client.PostAsJsonAsync("/_admin/tamper", new TamperRequest(1, 1))).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<TamperResult>())!;

        ReconciliationRun run;
        await using (var scope = _f.CreateScope())
            run = await scope.ServiceProvider.GetRequiredService<ReconciliationService>()
                .RunAsync(DateOnly.FromDateTime(DateTime.UtcNow), new Actor("operator"), CancellationToken.None);

        Assert.Equal(ReconciliationStatus.Completed, run.Status);
        await using var db = _f.CreateDb();
        var found = (await db.ReconciliationMismatches.Where(m => m.RunId == run.Id).ToListAsync())
            .Select(m => (m.System, m.EntityKey, m.Type)).ToHashSet();

        Assert.Contains((ExternalSystem.Store, notPulled, MismatchType.MissingInErp), found);
        Assert.Contains((ExternalSystem.Accounting, accounting.Deleted.Single(), MismatchType.MissingInExternal), found);
        Assert.Contains((ExternalSystem.Accounting, accounting.Duplicated.Single(), MismatchType.Duplicate), found);
        Assert.All(accounting.AmountChanged, c => Assert.Contains((ExternalSystem.Accounting, c.Key, MismatchType.AmountMismatch), found));
        Assert.Contains((ExternalSystem.Shipping, shipping.Deleted.Single(), MismatchType.MissingInExternal), found);
        Assert.Contains((ExternalSystem.Shipping, shipping.Duplicated.Single(), MismatchType.Duplicate), found);
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == AuditActions.ReconciliationRun && a.Username == "operator"));
    }

    [Fact]
    public async Task Reconciliation_run_is_marked_failed_when_a_partner_stays_down()
    {
        using (var client = _f.MockClient(ExternalSystem.Shipping))
            (await client.PostAsJsonAsync("/_faults/outage", new OutageRequest(300))).EnsureSuccessStatusCode();

        try
        {
            await using var scope = _f.CreateScope();
            var run = await scope.ServiceProvider.GetRequiredService<ReconciliationService>()
                .RunAsync(DateOnly.FromDateTime(DateTime.UtcNow), Actor.System, CancellationToken.None);

            Assert.Equal(ReconciliationStatus.Failed, run.Status);
            await using var db = _f.CreateDb();
            var stored = await db.ReconciliationRuns.SingleAsync(r => r.Id == run.Id);
            Assert.Equal(ReconciliationStatus.Failed, stored.Status);
            Assert.Contains("503", stored.Error, StringComparison.Ordinal);
        }
        finally
        {
            await _f.ClearAllFaultsAsync();
        }
    }
}

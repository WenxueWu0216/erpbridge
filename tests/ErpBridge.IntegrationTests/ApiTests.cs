using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ErpBridge.Api.Controllers;
using ErpBridge.Core.Common;
using ErpBridge.Core.Domain;
using ErpBridge.Core.External;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ErpBridge.IntegrationTests;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly IntegrationFixture _f;

    public ApiFactory(IntegrationFixture fixture) => _f = fixture;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Database:Provider", _f.Provider.ToString());
        builder.UseSetting("Database:ConnectionString", _f.ConnectionString);
        builder.UseSetting("Auth:SigningKey", IntegrationFixture.SigningKey);
        foreach (var (key, value) in _f.EngineSettings) builder.UseSetting(key, value);

        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient<IStoreClient, StoreClient>().ConfigurePrimaryHttpMessageHandler(() => _f.CreateHandler(ExternalSystem.Store));
            services.AddHttpClient<IShippingClient, ShippingClient>().ConfigurePrimaryHttpMessageHandler(() => _f.CreateHandler(ExternalSystem.Shipping));
            services.AddHttpClient<IAccountingClient, AccountingClient>().ConfigurePrimaryHttpMessageHandler(() => _f.CreateHandler(ExternalSystem.Accounting));
        });
    }
}

[Collection(IntegrationCollection.Name)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "xUnit disposes the factory through IAsyncLifetime.DisposeAsync.")]
public sealed class ApiTests : IAsyncLifetime
{
    private readonly IntegrationFixture _f;
    private ApiFactory _factory = null!;

    public ApiTests(IntegrationFixture fixture) => _f = fixture;

    public async Task InitializeAsync()
    {
        await _f.ClearAllFaultsAsync();
        _factory = new ApiFactory(_f);
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<HttpClient> LoginAsync(string username, string password)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(username, password));
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<LoginResponse>(Json.Options);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body!.Token);
        return client;
    }

    private async Task<long> CreateOpenDeadLetterAsync()
    {
        await using var db = _f.CreateDb();
        var dl = new DeadLetter
        {
            Direction = SyncDirection.Inbound, System = ExternalSystem.Store, MessageType = "StoreOrder", EntityKey = $"SO-API-{Guid.NewGuid():N}"[..20],
            Payload = "{}", Reason = DeadLetterReasons.Validation, Error = "test", Attempts = 1, Status = DeadLetterStatus.Open,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow, CorrelationId = "api-test"
        };
        db.DeadLetters.Add(dl);
        await db.SaveChangesAsync();
        return dl.Id;
    }

    [Fact]
    public async Task Health_endpoint_is_public()
    {
        var response = await _factory.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Api_requires_a_signed_in_user()
    {
        var response = await _factory.CreateClient().GetAsync("/api/dashboard/summary");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_returns_a_token_with_the_users_role_and_is_audited()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("operator", "Operator#2026"));
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<LoginResponse>(Json.Options);
        Assert.Equal(UserRole.Operator, body!.User.Role);
        Assert.False(string.IsNullOrEmpty(body.Token));

        await using var db = _f.CreateDb();
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == AuditActions.LoginSucceeded && a.Username == "operator"));
    }

    [Fact]
    public async Task Wrong_password_is_rejected_and_audited()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest("viewer", "not-the-password"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await using var db = _f.CreateDb();
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == AuditActions.LoginFailed && a.Username == "viewer"));
    }

    [Fact]
    public async Task Login_attempts_are_rate_limited()
    {
        var client = _factory.CreateClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 21; i++)
            statuses.Add((await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("viewer", "guess-" + i))).StatusCode);
        Assert.All(statuses.Take(20), s => Assert.Equal(HttpStatusCode.Unauthorized, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[20]);
    }

    [Fact]
    public async Task Viewer_can_read_but_cannot_replay()
    {
        var client = await LoginAsync("viewer", "Viewer#2026");
        var id = await CreateOpenDeadLetterAsync();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/dead-letters")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/dead-letters/{id}/replay", null)).StatusCode);
    }

    [Fact]
    public async Task Operator_replay_is_applied_and_audited_with_the_operators_name()
    {
        var client = await LoginAsync("operator", "Operator#2026");
        var id = await CreateOpenDeadLetterAsync();

        var response = await client.PostAsync($"/api/dead-letters/{id}/replay", null);
        response.EnsureSuccessStatusCode();

        await using var db = _f.CreateDb();
        var dl = await db.DeadLetters.SingleAsync(d => d.Id == id);
        Assert.Equal(DeadLetterStatus.Replaying, dl.Status);
        Assert.Equal("operator", dl.LastReplayedBy);
        var idText = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == AuditActions.DeadLetterReplay && a.Username == "operator" && a.EntityId == idText));
    }

    [Fact]
    public async Task Resolving_a_dead_letter_requires_a_note()
    {
        var client = await LoginAsync("operator", "Operator#2026");
        var id = await CreateOpenDeadLetterAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/dead-letters/{id}/resolve", new ResolveRequest(" "))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync($"/api/dead-letters/{id}/resolve", new ResolveRequest("Cancelled by customer"))).StatusCode);
    }

    [Fact]
    public async Task Audit_log_is_admin_only()
    {
        var operatorClient = await LoginAsync("operator", "Operator#2026");
        var adminClient = await LoginAsync("admin", "Admin#2026");
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/api/audit")).StatusCode);
    }

    [Fact]
    public async Task Admin_can_pause_a_channel_and_the_change_is_audited()
    {
        var admin = await LoginAsync("admin", "Admin#2026");
        var response = await admin.PutAsJsonAsync("/api/channels/Invoices", new ChannelUpdate(true, "Accounting month-end close"));
        response.EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync("/api/channels/Invoices", new ChannelUpdate(false, null))).EnsureSuccessStatusCode();

        await using var db = _f.CreateDb();
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == AuditActions.SyncChannelPause && a.EntityId == "Invoices" && a.Details == "Accounting month-end close"));
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == AuditActions.SyncChannelResume && a.EntityId == "Invoices"));
    }

    [Fact]
    public async Task Reconciliation_report_downloads_as_csv()
    {
        var client = await LoginAsync("operator", "Operator#2026");
        var start = await client.PostAsJsonAsync("/api/reconciliation/runs", new StartReconciliationRequest(null));
        start.EnsureSuccessStatusCode();
        var run = await start.Content.ReadFromJsonAsync<ReconciliationRunSummary>(Json.Options);

        var csv = await client.GetAsync($"/api/reconciliation/runs/{run!.Id}/report.csv");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        var text = await csv.Content.ReadAsStringAsync();
        Assert.StartsWith("RunId,BusinessDate,System", text.TrimStart('﻿'), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dashboard_summary_reports_per_system_statistics()
    {
        var client = await LoginAsync("viewer", "Viewer#2026");
        var summary = await client.GetFromJsonAsync<DashboardSummary>("/api/dashboard/summary?hours=24", Json.Options);
        Assert.NotNull(summary);
        Assert.Equal(24, summary!.WindowHours);
        Assert.Equal(3, summary.Channels.Count);
    }

    [Fact]
    public async Task Database_is_migrated_and_seeded()
    {
        await using var db = _f.CreateDb();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(50, await db.Products.CountAsync());
        Assert.Equal(3, await db.Users.CountAsync());
    }
}

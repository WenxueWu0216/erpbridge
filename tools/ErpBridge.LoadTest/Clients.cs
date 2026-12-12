using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ErpBridge.LoadTest;

public sealed record GenerateResult(int Count, long FirstSequence, long LastSequence, List<string> OrderIds);
public sealed record AmountChange(string Key, decimal OldAmount, decimal NewAmount);
public sealed record TamperResult(List<string> Deleted, List<string> Duplicated, List<AmountChange> AmountChanged);
public sealed record ListPage<T>(List<T> Items, int Total, int Page, int PageSize);
public sealed record ShipmentRow(string ShipmentId, string ShipmentNumber);
public sealed record InvoiceRow(string AccountingId, string InvoiceNumber, decimal Amount);
public sealed record ReplayResult(int Requested, int Queued, List<long> Skipped);
public sealed record RunSummary(int Id, DateOnly BusinessDate, string Status, int MismatchCount, int ErpRecordsChecked, int ExternalRecordsChecked, string? Error, DateTime StartedAt, DateTime? CompletedAt);

/// <summary>Talks to a mock's control endpoints. These are the ground truth for what was injected.</summary>
public sealed class MockAdmin : IDisposable
{
    public void Dispose() => _http.Dispose();

    private readonly HttpClient _http;

    public MockAdmin(string name, string baseUrl)
    {
        Name = name;
        _http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromMinutes(2) };
    }

    public string Name { get; }

    public async Task ResetAsync() => (await _http.PostAsync("/_admin/reset", null)).EnsureSuccessStatusCode();

    public async Task SetFaultsAsync(object settings) => (await _http.PutAsJsonAsync("/_faults", settings)).EnsureSuccessStatusCode();

    public async Task OutageAsync(int seconds) => (await _http.PostAsJsonAsync("/_faults/outage", new { seconds })).EnsureSuccessStatusCode();

    public async Task<Dictionary<string, long>> StatsAsync() => (await _http.GetFromJsonAsync<Dictionary<string, long>>("/_stats"))!;

    public async Task<GenerateResult> GenerateAsync(int count)
    {
        var response = await _http.PostAsJsonAsync("/_admin/orders/generate", new { count });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<GenerateResult>(Program.Json))!;
    }

    public async Task<TamperResult> TamperAsync(int deletes, int duplicates, int amounts, DateOnly date)
    {
        var response = await _http.PostAsJsonAsync("/_admin/tamper",
            new { deleteCount = deletes, duplicateCount = duplicates, amountMismatchCount = amounts, date = date.ToString("yyyy-MM-dd") });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TamperResult>(Program.Json))!;
    }

    /// <summary>Lists a partner's records directly. Uses the public list endpoint, retrying through injected faults.</summary>
    public async Task<List<T>> ListAllAsync<T>(string path, DateOnly date)
    {
        var all = new List<T>();
        for (var page = 1; ; page++)
        {
            var url = $"{path}?date={date:yyyy-MM-dd}&page={page}&pageSize=2000";
            ListPage<T>? result = null;
            for (var attempt = 1; result is null; attempt++)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    var response = await _http.GetAsync(url, cts.Token);
                    if (response.IsSuccessStatusCode) result = await response.Content.ReadFromJsonAsync<ListPage<T>>(Program.Json);
                }
                catch (Exception) when (attempt < 20) { }
                if (result is null) await Task.Delay(500);
            }
            all.AddRange(result.Items);
            if (result.Items.Count < result.PageSize) return all;
        }
    }
}

public sealed class ApiClient : IDisposable
{
    public void Dispose() => _http.Dispose();

    private readonly HttpClient _http;

    public ApiClient(string baseUrl) => _http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromMinutes(15) };

    public async Task LoginAsync(string username, string password)
    {
        var response = await _http.PostAsJsonAsync("/api/auth/login", new { username, password });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("token").GetString());
    }

    public async Task<bool> HealthyAsync()
    {
        try { return (await _http.GetAsync("/health")).IsSuccessStatusCode; }
        catch (HttpRequestException) { return false; }
    }

    public async Task<ReplayResult> ReplayAllOpenAsync()
    {
        var response = await _http.PostAsJsonAsync("/api/dead-letters/replay", new { allOpen = true });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ReplayResult>(Program.Json))!;
    }

    public async Task<RunSummary> ReconcileAsync(DateOnly date)
    {
        var response = await _http.PostAsJsonAsync("/api/reconciliation/runs", new { businessDate = date.ToString("yyyy-MM-dd") });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RunSummary>(Program.Json))!;
    }

    public async Task<string> CsvAsync(int runId) => await _http.GetStringAsync($"/api/reconciliation/runs/{runId}/report.csv");
}

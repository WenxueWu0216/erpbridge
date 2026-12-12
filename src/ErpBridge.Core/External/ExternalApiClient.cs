using System.Net.Http.Json;
using System.Text.Json;
using ErpBridge.Core.Common;
using ErpBridge.Core.Domain;

namespace ErpBridge.Core.External;

/// <summary>
/// Shared plumbing for the typed clients: per-request timeout, and turning every failure
/// (timeout, 5xx, 4xx, unreadable body, socket error) into one <see cref="ExternalCallException"/>.
/// </summary>
public abstract class ExternalApiClient
{
    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;

    protected ExternalApiClient(HttpClient http, ExternalSystem system, TimeSpan timeout)
    {
        _http = http;
        _timeout = timeout;
        System = system;
    }

    public ExternalSystem System { get; }

    protected async Task<T> SendAsync<T>(Func<HttpRequestMessage> buildRequest, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_timeout);
        using var request = buildRequest();
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ExternalCallException(System, ExternalFailureKind.Timeout,
                $"{System} did not answer within {_timeout.TotalMilliseconds:0} ms ({request.Method} {request.RequestUri}).", null, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new ExternalCallException(System, ExternalFailureKind.Network, $"{System} unreachable: {ex.Message}", null, ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await SafeReadAsync(response, ct).ConfigureAwait(false);
                throw new ExternalCallException(System, ExternalCallException.ClassifyStatus(response.StatusCode),
                    $"{System} returned {(int)response.StatusCode} for {request.Method} {request.RequestUri?.PathAndQuery}: {Truncate(body, 300)}",
                    (int)response.StatusCode);
            }

            try
            {
                var value = await response.Content.ReadFromJsonAsync<T>(Json.Options, ct).ConfigureAwait(false);
                return value ?? throw new JsonException("Response body was empty.");
            }
            catch (JsonException ex)
            {
                throw new ExternalCallException(System, ExternalFailureKind.BadResponse,
                    $"{System} sent a response ERPBridge could not read: {ex.Message}", (int)response.StatusCode, ex);
            }
        }
    }

    protected async Task<List<TItem>> GetAllPagesAsync<TItem>(string pathAndQuery, int pageSize, CancellationToken ct)
    {
        var all = new List<TItem>();
        for (var page = 1; ; page++)
        {
            var separator = pathAndQuery.Contains('?', StringComparison.Ordinal) ? '&' : '?';
            var url = $"{pathAndQuery}{separator}page={page}&pageSize={pageSize}";
            var result = await SendAsync<ListPage<TItem>>(() => new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false);
            all.AddRange(result.Items);
            if (result.Items.Count < pageSize || all.Count >= result.Total) return all;
        }
    }

    protected static HttpRequestMessage PostJson<TBody>(string path, TBody body, string idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: Json.Options) };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return request;
    }

    private static async Task<string> SafeReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try { return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false); }
        catch (Exception) { return string.Empty; }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "...";
}

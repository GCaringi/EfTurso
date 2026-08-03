namespace Turso.Data;

/// <summary>
/// Minimal HTTP client for the Hrana protocol (v2) over HTTP.
/// Wraps communication with a libSQL server via POST /v2/pipeline.
/// </summary>
public sealed class HranaHttpClient : IDisposable
{
    private readonly HttpClient _httpClient;
    // TODO: Track baton and base_url for stream lifecycle
    // private string? _baton;
    // private string? _baseUrl;

    public HranaHttpClient(string serverUrl)
    {
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(serverUrl.TrimEnd('/'))
        };
    }

    /// <summary>
    /// Sends a pipeline request and returns the raw JSON response.
    /// </summary>
    public async Task<string> SendPipelineAsync(string requestJson, CancellationToken cancellationToken = default)
    {
        var content = new StringContent(requestJson, System.Text.Encoding.UTF8, "application/json");
        var response = await _httpClient.PostAsync("/v2/pipeline", content, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public void Dispose() => _httpClient.Dispose();
}

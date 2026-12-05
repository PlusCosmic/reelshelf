using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Reelshelf.LegendEvalCli;

/// <summary>
/// Calls the scoped <c>/api/legend-detection/*</c> endpoints on prod or dev using
/// <c>Authorization: Bearer &lt;REELSHELF_EVAL_TOKEN&gt;</c> to inspect live evals or trigger confirmatory runs.
/// </summary>
public sealed class RemoteEvalClient(Uri baseUrl, string token) : IDisposable
{
    private readonly HttpClient http = new() { BaseAddress = baseUrl, Timeout = TimeSpan.FromMinutes(2) };

    public Task<string> ListEvalsJsonAsync(CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, "/api/legend-detection/evals", null, cancellationToken);

    public Task<string> ListProvidersJsonAsync(CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, "/api/legend-detection/providers", null, cancellationToken);

    public Task<string> GetMissesJsonAsync(Guid evalId, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, $"/api/legend-detection/evals/{evalId:D}/misses", null, cancellationToken);

    public Task<string> StartEvalJsonAsync(
        string? provider,
        string? model,
        string? reasoningEffort,
        CancellationToken cancellationToken)
    {
        string payload = JsonSerializer.Serialize(new
        {
            provider,
            model,
            reasoning_effort = reasoningEffort
        });
        return SendAsync(HttpMethod.Post, "/api/legend-detection/evals", payload, cancellationToken);
    }

    private async Task<string> SendAsync(
        HttpMethod method,
        string path,
        string? jsonBody,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (jsonBody is not null)
        {
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
        string raw = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"{method} {path} returned {(int)response.StatusCode}: {raw}",
                null,
                response.StatusCode);
        }

        return raw;
    }

    public void Dispose() => http.Dispose();
}

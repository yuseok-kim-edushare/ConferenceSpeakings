using System.Net.Http.Json;
using System.Text.Json;

namespace Demo.Mcp;

public sealed class WriteHostClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;

    public WriteHostClient(HttpClient http)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public async Task<string> PostAsync(string relativeUrl, object body, CancellationToken ct)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(relativeUrl, body, Json, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode)
                return text;

            return ErrorEnvelope((int)response.StatusCode, text, response.ReasonPhrase);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return JsonSerializer.Serialize(new
            {
                status = StatusCodes.Status503ServiceUnavailable,
                error = "host_unreachable",
                message = ex.Message
            }, Json);
        }
    }

    private static string ErrorEnvelope(int status, string body, string? reason)
    {
        string? error = null;
        string? message = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var errorProperty))
                error = errorProperty.GetString();
            if (document.RootElement.TryGetProperty("message", out var messageProperty))
                message = messageProperty.GetString();
        }
        catch (JsonException)
        {
            message = body;
        }

        return JsonSerializer.Serialize(new
        {
            status,
            error = error ?? "http_error",
            message = message ?? reason
        }, Json);
    }
}

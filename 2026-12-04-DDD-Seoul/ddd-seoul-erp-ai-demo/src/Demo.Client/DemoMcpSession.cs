using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Demo.Client;

public sealed class DemoMcpSession : IAsyncDisposable
{
    private readonly Uri _endpoint;
    private readonly Dictionary<string, McpClient> _clients = new(StringComparer.OrdinalIgnoreCase);

    public DemoMcpSession(string endpoint)
    {
        _endpoint = new Uri(endpoint);
    }

    public async Task<IReadOnlyList<string>> ListToolNamesAsync(string actor)
    {
        var client = await ClientForAsync(actor);
        var tools = await client.ListToolsAsync();
        return tools.Select(tool => tool.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }

    public async Task<JsonDocument> CallAsync(
        string actor,
        string tool,
        Dictionary<string, object?>? arguments = null)
    {
        var client = await ClientForAsync(actor);
        var result = await client.CallToolAsync(tool, arguments);
        var text = string.Join(
            "\n",
            result.Content.OfType<TextContentBlock>().Select(block => block.Text));

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException(
                result.IsError == true
                    ? $"Tool {tool} failed without a text payload."
                    : $"Tool {tool} returned no text.");
        }

        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Tool {tool} returned non-JSON text: {text}", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients.Values)
            await client.DisposeAsync();
        _clients.Clear();
    }

    private async Task<McpClient> ClientForAsync(string actor)
    {
        if (_clients.TryGetValue(actor, out var existing))
            return existing;

        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = _endpoint,
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string>
                {
                    ["X-Demo-Actor"] = actor
                }
            },
            http,
            loggerFactory: null,
            ownsHttpClient: true);

        try
        {
            var client = await McpClient.CreateAsync(transport);
            _clients[actor] = client;
            return client;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            http.Dispose();
            throw new InvalidOperationException(
                $"Demo.Mcp is not reachable at {_endpoint}. Run scripts/Start-Demo.ps1 first. {ex.Message}",
                ex);
        }
    }
}

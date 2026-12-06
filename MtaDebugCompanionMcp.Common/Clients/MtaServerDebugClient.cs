using System.Net;
using System.Text;
using System.Text.Json;
using MtaDebugCompanionMcp.Common.Configuration;

namespace MtaDebugCompanionMcp.Common.Clients;

/// <summary>
/// Thin transport over the MTA <c>debugCompanion</c> HTTP API.
/// Every export is reached through <c>/debugCompanion/call/&lt;export&gt;</c>.
/// </summary>
public sealed class MtaServerDebugClient(HttpClient httpClient, MtaDebugCompanionOptions options)
{
    private const int MaxErrorBodyLength = 2000;

    /// <summary>Runs server-side Lua via the <c>httpRun</c> export.</summary>
    public Task<string> RunCode(string code, CancellationToken cancellationToken = default) =>
        CallExportAsync("httpRun", [code], cancellationToken);

    /// <summary>Returns the debug log cache as a JSON array string.</summary>
    public Task<string> GetLogs(CancellationToken cancellationToken = default) =>
        CallExportAsync("httpGetDebugLog", [], cancellationToken);

    /// <summary>Starts a correlated Lua request on one player's MTA client.</summary>
    public Task<string> RunClientCode(
        string player,
        string code,
        int timeoutMs,
        CancellationToken cancellationToken = default) =>
        CallExportAsync("httpRunClient", [player, code, timeoutMs], cancellationToken);

    /// <summary>Polls the server-side cache for a client request's answer.</summary>
    public Task<string> GetClientResponse(string requestId, CancellationToken cancellationToken = default) =>
        CallExportAsync("httpGetClientResponse", [requestId], cancellationToken);

    /// <summary>
    /// Calls a debugCompanion export and unwraps MTA's HTTP envelope. The HTTP
    /// API responds with a JSON array containing the Lua return values, e.g.
    /// <c>["Command results: 10 [number]"]</c>.
    /// </summary>
    public async Task<string> CallExportAsync(string export, object?[] args, CancellationToken cancellationToken = default)
    {
        var path = $"/debugCompanion/call/{export}";

        try
        {
            // MTA's built-in HTTP server is picky: use a buffered StringContent
            // (with Content-Length) rather than JsonContent's chunked body.
            var json = JsonSerializer.Serialize(args);
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact
            };

            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return $"Error: debugCompanion export '{export}' returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}). {Truncate(body)}".Trim();
            }

            var result = Unwrap(body);

            if (string.Equals(result.Trim(), "Unauthorised", StringComparison.OrdinalIgnoreCase))
            {
                return "Error: the debugCompanion resource rejected the API key. Check 'apiKey' in appsettings.local.json.";
            }

            return result;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return $"Error: request to '{export}' timed out after {options.RequestTimeoutSeconds}s. Is the MTA server running and is debugCompanion started?";
        }
        catch (HttpRequestException ex)
        {
            var detail = ex.InnerException is null ? ex.Message : $"{ex.Message} ({ex.InnerException.Message})";
            return $"Error: cannot reach the MTA debugCompanion API at {options.ServerHost} ({detail}). Is the MTA server running?";
        }
    }

    private static string Unwrap(string body)
    {
        body = body.Trim();
        if (body.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Array)
            {
                if (root.GetArrayLength() == 0)
                {
                    return string.Empty;
                }

                var first = root[0];
                return first.ValueKind == JsonValueKind.String
                    ? first.GetString() ?? string.Empty
                    : first.GetRawText();
            }

            return root.ValueKind == JsonValueKind.String
                ? root.GetString() ?? string.Empty
                : body;
        }
        catch (JsonException)
        {
            // Not every proxy/setup returns JSON; pass the text through.
            return body;
        }
    }

    private static string Truncate(string value) =>
        value.Length <= MaxErrorBodyLength ? value : value[..MaxErrorBodyLength] + "…";
}

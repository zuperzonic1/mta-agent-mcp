using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using MtaDebugCompanionMcp.Common.Configuration;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Read-only connectivity diagnostics for the MTA HTTP API, the debugCompanion
/// key and the local MCP host. The configured API key is never returned.
/// </summary>
public sealed class DiagnosticsService(
    MtaDebugCompanionOptions options,
    IHttpClientFactory httpClientFactory,
    MtaDebugService debug)
{
    public async Task<string> GetConnectionDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var notes = new List<string>();
        var probe = await ProbeAsync(cancellationToken);
        if (probe.Error is not null)
        {
            errors.Add(probe.Error);
        }

        if (probe.ApiKeyValid == false)
        {
            errors.Add("The debugCompanion resource rejected the configured API key.");
        }

        Uri? hostUri = null;
        var hostParsed = Uri.TryCreate(options.ServerHost, UriKind.Absolute, out hostUri)
                         && hostUri.Scheme is "http" or "https";

        if (!hostParsed)
        {
            errors.Add($"serverHost is not a valid HTTP URL: {options.ServerHost}");
            notes.Add("Set 'serverHost' to the MTA HTTP endpoint, for example http://127.0.0.1:22005.");
        }

        var httpPort = hostParsed ? hostUri!.Port : 0;
        int? gamePort = null;
        var gamePortInferred = false;
        string? serverName = null;
        int? players = null;
        int? maxPlayers = null;
        int? httpPortReported = null;

        if (probe.ApiKeyValid != false)
        {
            var statusRaw = await debug.GetServerStatus();
            if (JsonToolOutput.IsErrorText(statusRaw))
            {
                errors.Add(statusRaw);
            }
            else
            {
                try
                {
                    using var document = JsonDocument.Parse(statusRaw);
                    var root = JsonToolOutput.Normalize(document.RootElement);
                    serverName = JsonToolOutput.GetString(root, "serverName");
                    players = JsonToolOutput.GetInt(root, "players");
                    maxPlayers = JsonToolOutput.GetInt(root, "maxPlayers");

                    if (root.TryGetProperty("ports", out var ports))
                    {
                        gamePort = JsonToolOutput.GetInt(ports, "game");
                        httpPortReported = JsonToolOutput.GetInt(ports, "http");
                    }
                }
                catch (JsonException ex)
                {
                    errors.Add($"Could not parse GetServerStatus response: {ex.Message}");
                }
            }
        }

        if (gamePort is null && httpPort > 2)
        {
            gamePort = httpPort - 2;
            gamePortInferred = true;
            notes.Add("Game port was inferred as HTTP port - 2 because GetServerStatus did not report it.");
        }

        PortCheck? httpCheck = null;
        PortCheck? gameCheck = null;
        if (hostParsed && httpPort > 0)
        {
            httpCheck = await CheckTcpAsync(hostUri!.Host, httpPort, cancellationToken);
            if (!httpCheck.Open)
            {
                errors.Add($"HTTP port {httpPort} is not accepting TCP connections.");
            }
        }

        if (hostParsed && gamePort is > 0)
        {
            gameCheck = await CheckTcpAsync(hostUri!.Host, gamePort.Value, cancellationToken);
            if (!gameCheck.Open)
            {
                // MTA's game port is UDP-only, so a failed TCP connect is
                // expected and is reported for information, not as an error.
                notes.Add($"Game port {gamePort} did not accept a TCP connection; MTA's game port is UDP, so this is informational only.");
            }
        }

        if (options.ApiKey == "default")
        {
            notes.Add("apiKey is still the default value. Generate a key and update appsettings.local.json.");
        }

        if (string.IsNullOrWhiteSpace(options.ServerLogPath))
        {
            notes.Add("serverLogPath is not configured; file-log tools will explain how to set it.");
        }
        else if (!File.Exists(options.ServerLogPath))
        {
            errors.Add($"serverLogPath does not exist: {options.ServerLogPath}");
        }

        using var process = Process.GetCurrentProcess();
        var uptimeSeconds = Math.Max(0, (long)(DateTime.Now - process.StartTime).TotalSeconds);
        var redactedErrors = errors.Select(Redact).Select(item => item ?? string.Empty).ToList();

        return JsonToolOutput.Serialize(new
        {
            ok = redactedErrors.Count == 0
                 && probe.Reachable
                 && probe.ApiKeyValid != false
                 && httpCheck?.Open == true,
            now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            mcp = new
            {
                processId = Environment.ProcessId,
                version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(),
                runtime = Environment.Version.ToString(),
                uptimeSeconds,
                transport = "streamable-http",
                stateless = true
            },
            configuration = new
            {
                serverHost = Redact(options.ServerHost),
                apiKey = new
                {
                    configured = !string.IsNullOrEmpty(options.ApiKey),
                    isDefault = options.ApiKey == "default",
                    lengthBucket = KeyLengthBucket(options.ApiKey)
                },
                serverLog = new
                {
                    configured = !string.IsNullOrWhiteSpace(options.ServerLogPath),
                    exists = !string.IsNullOrWhiteSpace(options.ServerLogPath) &&
                             File.Exists(options.ServerLogPath)
                },
                requestTimeoutSeconds = options.RequestTimeoutSeconds
            },
            http = new
            {
                url = Redact(hostParsed ? hostUri!.GetLeftPart(UriPartial.Path).TrimEnd('/') : options.ServerHost),
                reachable = probe.Reachable,
                statusCode = probe.StatusCode,
                latencyMs = probe.LatencyMs,
                apiKeyValid = probe.ApiKeyValid,
                debugLogEntries = probe.DebugLogEntries
            },
            server = new
            {
                name = serverName,
                players,
                maxPlayers,
                ports = new
                {
                    http = httpPortReported ?? (httpPort > 0 ? httpPort : (int?)null),
                    game = gamePort,
                    gameInferred = gamePortInferred
                }
            },
            ports = new
            {
                http = httpCheck,
                game = gameCheck
            },
            lastError = redactedErrors.Count == 0 ? null : redactedErrors[^1],
            errors = redactedErrors,
            notes
        });
    }

    // ------------------------------------------------------------- probe

    private async Task<ProbeResult> ProbeAsync(CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(options.ServerHost, UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https"))
        {
            return new ProbeResult(false, null, null, null, null,
                $"serverHost is not a valid HTTP URL: {options.ServerHost}");
        }

        var url = new Uri(
            baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/debugCompanion/call/httpGetDebugLog");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.RequestTimeoutSeconds, 2, 15)));

        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var client = httpClientFactory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json"),
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact
            };
            request.Headers.TryAddWithoutValidation("api-key", options.ApiKey);

            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseContentRead,
                timeout.Token);
            var body = await response.Content.ReadAsStringAsync(timeout.Token);
            stopwatch.Stop();

            var unauthorised = body.Contains("Unauthorised", StringComparison.OrdinalIgnoreCase);
            bool? keyValid;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || unauthorised)
            {
                keyValid = false;
            }
            else if (response.IsSuccessStatusCode)
            {
                keyValid = true;
            }
            else
            {
                keyValid = null;
            }

            int? entries = null;
            if (!unauthorised)
            {
                try
                {
                    using var document = JsonDocument.Parse(body);
                    if (document.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        entries = document.RootElement.GetArrayLength();
                    }
                }
                catch (JsonException)
                {
                    // The probe only needs reachability; an unexpected body is
                    // reported through the HTTP status and key validity.
                }
            }

            var error = unauthorised
                ? "The debugCompanion resource rejected the API key."
                : !response.IsSuccessStatusCode
                    ? $"debugCompanion returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase})."
                    : null;

            return new ProbeResult(
                true,
                (int)response.StatusCode,
                keyValid,
                stopwatch.ElapsedMilliseconds,
                entries,
                Redact(error));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return new ProbeResult(
                false,
                null,
                null,
                stopwatch.ElapsedMilliseconds,
                null,
                $"Request to {url} timed out. Is the MTA server running and debugCompanion started?");
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            var detail = ex.InnerException is null ? ex.Message : $"{ex.Message} ({ex.InnerException.Message})";
            return new ProbeResult(
                false,
                null,
                null,
                stopwatch.ElapsedMilliseconds,
                null,
                Redact($"Cannot reach {url}: {detail}"));
        }
    }

    // ------------------------------------------------------------- ports

    private static async Task<PortCheck> CheckTcpAsync(
        string host,
        int port,
        CancellationToken cancellationToken)
    {
        var addresses = await ResolveAsync(host, cancellationToken);
        if (addresses.Count == 0)
        {
            return new PortCheck(host, port, false, "Host name could not be resolved.");
        }

        var lastError = "Connection refused.";
        foreach (var address in addresses)
        {
            using var client = new TcpClient(address.AddressFamily);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));

            try
            {
                await client.ConnectAsync(address, port, timeout.Token);
                return new PortCheck(host, port, true, null);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = "Connection timed out.";
            }
            catch (SocketException ex)
            {
                lastError = ex.SocketErrorCode.ToString();
            }
        }

        return new PortCheck(host, port, false, lastError);
    }

    private static async Task<List<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var address))
        {
            return [address];
        }

        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return [IPAddress.Loopback, IPAddress.IPv6Loopback];
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
            return addresses
                .OrderBy(item => item.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                .ToList();
        }
        catch (SocketException)
        {
            return [];
        }
    }

    // ------------------------------------------------------------ helpers

    private string? Redact(string? text)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(options.ApiKey) || options.ApiKey == "default")
        {
            return text;
        }

        return text.Replace(options.ApiKey, "<redacted-api-key>", StringComparison.Ordinal);
    }

    private static string KeyLengthBucket(string? key)
    {
        if (key == "default")
        {
            return "default";
        }

        return key switch
        {
            null or "" => "none",
            { Length: < 8 } => "short",
            { Length: < 24 } => "medium",
            _ => "long"
        };
    }

    private sealed record ProbeResult(
        bool Reachable,
        int? StatusCode,
        bool? ApiKeyValid,
        long? LatencyMs,
        int? DebugLogEntries,
        string? Error);

    private sealed record PortCheck(string Host, int Port, bool Open, string? Error);
}

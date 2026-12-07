using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Configuration;
using MtaDebugCompanionMcp.Common.Security;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Diagnostics;

/// <summary>Runtime information supplied by the host process.</summary>
public sealed record McpRuntimeInfo(
    string ContentRootPath,
    string EnvironmentName,
    string Transport = "streamable-http (stateless)");

public sealed record SelfTestCheck(string Name, bool Ok, string Detail);

public sealed record SelfTestResult(bool Ok, IReadOnlyList<SelfTestCheck> Checks, IReadOnlyList<string> Warnings);

/// <summary>
/// Doctor/health support for the MCP server. Produces a redacted report covering
/// configuration, MTA connectivity, audit logging, permissions and screenshot
/// capability, plus a configuration self-test used by <c>--self-test</c>.
/// </summary>
public sealed class McpDiagnosticsService(
    MtaDebugCompanionOptions options,
    MtaDebugService debug,
    ToolPermissionPolicy policy,
    SecretRedactor redactor,
    AuditLogger audit,
    McpRuntimeInfo runtime,
    ILogger<McpDiagnosticsService> logger)
{
    private static readonly string[] GameProcessNames = ["gta_sa", "gta_sa_compact", "mtasa", "MTA"];

    public async Task<string> GetHealthAsync(bool checkMta = true, CancellationToken cancellationToken = default)
    {
        var issues = new List<string>();
        var warnings = new List<string>();
        var mtaReachable = false;

        if (!redactor.ApiKeyConfigured)
        {
            issues.Add("apiKey is still the default/placeholder value. Set a generated debugCompanion key in appsettings.local.json.");
        }

        var serverLogExists = false;
        long? serverLogSize = null;
        DateTimeOffset? serverLogLastWrite = null;
        if (string.IsNullOrWhiteSpace(options.ServerLogPath))
        {
            warnings.Add("serverLogPath is not configured; GetServerLog and the server-log fallback in GetResourceErrors are unavailable.");
        }
        else
        {
            try
            {
                var info = new FileInfo(options.ServerLogPath);
                serverLogExists = info.Exists;
                if (info.Exists)
                {
                    serverLogSize = info.Length;
                    serverLogLastWrite = info.LastWriteTimeUtc;
                }
                else
                {
                    warnings.Add($"serverLogPath does not exist: {options.ServerLogPath}");
                }
            }
            catch (Exception exception)
            {
                warnings.Add($"serverLogPath could not be inspected: {exception.Message}");
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            warnings.Add("Screenshot is Windows-only; it is unavailable on this host.");
        }
        else if (FindPowerShell() is null)
        {
            warnings.Add("powershell.exe was not found; Screenshot may fail even though the host is Windows.");
        }

        object mta;
        if (!checkMta)
        {
            mta = new
            {
                reachable = (bool?)null,
                detail = "MTA connectivity check skipped.",
            };
        }
        else
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var status = await debug.GetServerStatus(timeout.Token).ConfigureAwait(false);
                if (status.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
                {
                    var authenticated = !status.Contains("rejected the API key", StringComparison.OrdinalIgnoreCase);
                    mta = new
                    {
                        reachable = false,
                        authenticated,
                        error = redactor.Redact(status),
                    };
                    issues.Add(authenticated
                        ? "The MTA server was reached but debugCompanion returned an error."
                        : "The debugCompanion resource rejected the configured API key.");
                }
                else
                {
                    mtaReachable = true;
                    using var document = JsonDocument.Parse(status);
                    var root = document.RootElement;
                    mta = new
                    {
                        reachable = true,
                        authenticated = true,
                        serverName = GetString(root, "serverName"),
                        uptimeSeconds = GetInt64(root, "uptimeSeconds"),
                        players = GetInt32(root, "players"),
                        maxPlayers = GetInt32(root, "maxPlayers"),
                        resources = root.TryGetProperty("resources", out var resources)
                            ? JsonSerializer.Deserialize<JsonElement>(resources.GetRawText())
                            : (JsonElement?)null,
                        ports = root.TryGetProperty("ports", out var ports)
                            ? JsonSerializer.Deserialize<JsonElement>(ports.GetRawText())
                            : (JsonElement?)null,
                    };
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                mta = new
                {
                    reachable = false,
                    authenticated = (bool?)null,
                    error = "The MTA health check timed out after 5 seconds.",
                };
                issues.Add("The MTA server did not answer the health check within 5 seconds.");
            }
            catch (Exception exception)
            {
                mta = new
                {
                    reachable = false,
                    authenticated = (bool?)null,
                    error = redactor.Redact(exception.Message),
                };
                issues.Add("The MTA health check failed: " + exception.Message);
            }
        }

        var statusName = issues.Count == 0 ? "ok" : (checkMta && !mtaReachable ? "error" : "degraded");
        if (policy.ConfigurationWarnings.Count > 0)
        {
            issues.AddRange(policy.ConfigurationWarnings);
            statusName = statusName == "ok" ? "degraded" : statusName;
        }

        var environment = new
        {
            machineName = Environment.MachineName,
            userName = Environment.UserName,
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            processId = Environment.ProcessId,
            startedAtUtc = Process.GetCurrentProcess().StartTime.ToUniversalTime(),
            uptimeSeconds = Math.Max(0, (long)(DateTime.UtcNow - Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalSeconds),
        };

        var report = new
        {
            status = statusName,
            timestamp = DateTimeOffset.UtcNow,
            mcp = new
            {
                version = typeof(McpServer).Assembly.GetName().Version?.ToString() ?? "unknown",
                protocol = "2025-06-18 (negotiated by the SDK)",
                transport = runtime.Transport,
                contentRoot = runtime.ContentRootPath,
                environment = runtime.EnvironmentName,
            },
            runtime = new
            {
                framework = RuntimeInformation.FrameworkDescription,
                version = Environment.Version.ToString(),
                os = RuntimeInformation.OSDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                processId = environment.processId,
                startedAtUtc = environment.startedAtUtc,
                uptimeSeconds = environment.uptimeSeconds,
            },
            configuration = new
            {
                serverHost = options.ServerHost,
                requestTimeoutSeconds = options.RequestTimeoutSeconds,
                apiKey = new
                {
                    configured = redactor.ApiKeyConfigured,
                    value = "<redacted>",
                    hint = redactor.ApiKeyConfigured ? null : "Set a generated key from the MTA server console (/generatekey).",
                },
                serverLog = new
                {
                    configured = !string.IsNullOrWhiteSpace(options.ServerLogPath),
                    path = options.ServerLogPath,
                    exists = serverLogExists,
                    sizeBytes = serverLogSize,
                    lastWriteUtc = serverLogLastWrite,
                },
                files = new
                {
                    appsettings = DescribeFile(Path.Combine(runtime.ContentRootPath, "appsettings.json")),
                    localSettings = DescribeFile(Path.Combine(runtime.ContentRootPath, "appsettings.local.json")),
                },
            },
            security = new
            {
                readOnly = options.ReadOnly,
                requireConfirmation = options.RequireConfirmation,
                confirmationRequiredFor = policy.ConfirmationRequiredTools,
                audit = new
                {
                    enabled = audit.Enabled,
                    path = audit.Path,
                    exists = audit.Path is not null && File.Exists(audit.Path),
                    directoryExists = audit.Path is null ? false : Directory.Exists(Path.GetDirectoryName(audit.Path)),
                },
                permissions = policy.EffectiveScopes.ToDictionary(
                    pair => pair.Key,
                    pair => new
                    {
                        scope = ToolPermissionPolicy.ToName(pair.Value),
                        allowed = pair.Value != ToolScope.Disabled,
                    }),
                warnings = policy.ConfigurationWarnings,
            },
            screenshot = new
            {
                supported = OperatingSystem.IsWindows() && FindPowerShell() is not null,
                windows = OperatingSystem.IsWindows(),
                powershell = FindPowerShell(),
                gameProcesses = RunningProcesses(),
            },
            mta,
            issues,
            warnings,
        };

        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        return redactor.Redact(json);
    }

    public SelfTestResult SelfTest()
    {
        var checks = new List<SelfTestCheck>();
        var warnings = new List<string>();

        void Check(string name, bool ok, string detail) =>
            checks.Add(new SelfTestCheck(name, ok, redactor.Redact(detail)));

        Check(
            "serverHost",
            Uri.TryCreate(options.ServerHost, UriKind.Absolute, out var serverUri) &&
            (serverUri.Scheme == Uri.UriSchemeHttp || serverUri.Scheme == Uri.UriSchemeHttps),
            $"serverHost={options.ServerHost}");

        Check(
            "requestTimeoutSeconds",
            options.RequestTimeoutSeconds is >= 1 and <= 300,
            $"requestTimeoutSeconds={options.RequestTimeoutSeconds} (expected 1..300)");

        Check(
            "apiKey",
            redactor.ApiKeyConfigured,
            redactor.ApiKeyConfigured
                ? "A non-placeholder API key is configured."
                : "apiKey is default/placeholder; set the debugCompanion key before exposing the server.");

        var readOnlyPolicy = new ToolPermissionPolicy(new MtaDebugCompanionOptions
        {
            ReadOnly = true,
            RequireConfirmation = true,
            ToolPermissions = options.ToolPermissions,
        });
        Check(
            "readOnly.blocksWrite",
            !readOnlyPolicy.IsAllowed("RunCode") && !readOnlyPolicy.IsAllowed("StopResource"),
            "RunCode and StopResource must be unavailable when readOnly=true.");
        Check(
            "readOnly.allowsRead",
            readOnlyPolicy.IsAllowed("GetServerStatus") && readOnlyPolicy.IsAllowed("GetElementTree"),
            "Read tools must remain available when readOnly=true.");

        var normalPolicy = new ToolPermissionPolicy(new MtaDebugCompanionOptions
        {
            RequireConfirmation = true,
        });
        Check(
            "confirmation.required",
            !normalPolicy.Authorize("RunCode", confirmed: false).Allowed &&
            normalPolicy.Authorize("RunCode", confirmed: true).Allowed,
            "RunCode must require confirm=true and succeed when confirmed.");
        Check(
            "confirmation.notNeededForRead",
            normalPolicy.Authorize("GetServerStatus", confirmed: false).Allowed,
            "Read-only tools must not require confirmation.");

        var restrictivePolicy = new ToolPermissionPolicy(new MtaDebugCompanionOptions
        {
            ToolPermissions = "StopResource=read;NoSuchTool=read",
        });
        Check(
            "toolPermissions.restrict",
            restrictivePolicy.GetEffectiveScope("StopResource") == ToolScope.Read,
            "StopResource should be restricted to read by toolPermissions.");
        Check(
            "toolPermissions.warnUnknown",
            restrictivePolicy.ConfigurationWarnings.Count > 0,
            "Unknown toolPermissions entries should produce warnings.");

        const string syntheticSecret = "self-test-secret-1234567890";
        var syntheticRedactor = new SecretRedactor(new MtaDebugCompanionOptions { ApiKey = syntheticSecret });
        var redacted = syntheticRedactor.Redact($"apiKey={syntheticSecret}");
        Check(
            "redaction",
            !redacted.Contains(syntheticSecret, StringComparison.Ordinal) && redacted.Contains("<redacted", StringComparison.Ordinal),
            "Configured secrets and key/value shapes must be redacted.");

        if (audit.Path is null)
        {
            warnings.Add("Audit logging is disabled (auditLogDisabled=true).");
        }
        else
        {
            var directory = Path.GetDirectoryName(audit.Path);
            var writable = false;
            try
            {
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                    var probe = Path.Combine(directory, $".mcp-write-test-{Guid.NewGuid():N}.tmp");
                    File.WriteAllText(probe, "write-test");
                    File.Delete(probe);
                    writable = true;
                }
            }
            catch (Exception exception)
            {
                warnings.Add($"Audit directory is not writable: {exception.Message}");
            }

            Check("audit.writable", writable, $"auditLogPath={audit.Path}");
        }

        if (!OperatingSystem.IsWindows())
        {
            warnings.Add("Screenshot is unavailable: the host is not Windows.");
        }
        else if (FindPowerShell() is null)
        {
            warnings.Add("powershell.exe was not found in the system directory or PATH.");
        }

        if (string.IsNullOrWhiteSpace(options.ServerLogPath))
        {
            warnings.Add("serverLogPath is not configured; GetServerLog will be unavailable.");
        }
        else if (!File.Exists(options.ServerLogPath))
        {
            warnings.Add($"serverLogPath does not exist: {options.ServerLogPath}");
        }

        warnings.AddRange(policy.ConfigurationWarnings);
        return new SelfTestResult(checks.All(check => check.Ok), checks, warnings);
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt32(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : null;

    private static long? GetInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : null;

    private static object DescribeFile(string path) => new
    {
        path,
        exists = File.Exists(path),
    };

    private static string? FindPowerShell()
    {
        var system = Path.Combine(
            Environment.SystemDirectory,
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        if (File.Exists(system))
        {
            return system;
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(directory, "powershell.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Ignore malformed PATH entries.
            }
        }

        return null;
    }

    private string[] RunningProcesses()
    {
        var names = new List<string>();
        foreach (var name in GameProcessNames)
        {
            try
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    using (process)
                    {
                        names.Add(process.ProcessName);
                    }
                }
            }
            catch (Exception exception)
            {
                logger.LogDebug(exception, "Could not inspect process {ProcessName}.", name);
            }
        }

        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

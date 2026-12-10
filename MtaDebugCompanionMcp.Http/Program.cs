using System.Text.Json;
using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common;
using MtaDebugCompanionMcp.Common.Configuration;
using MtaDebugCompanionMcp.Common.Diagnostics;
using MtaDebugCompanionMcp.Common.Security;
using MtaDebugCompanionMcp.Common.Tools;
using MtaDebugCompanionMcp.Http.Security;

const string ServerVersion = "0.1.0";

var builder = WebApplication.CreateBuilder(args);

builder.Configuration
    .AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: true)
    .AddEnvironmentVariables("MTA_MCP_")
    .AddEnvironmentVariables();

var configuration = builder.Configuration;
var options = new MtaDebugCompanionOptions
{
    ServerHost = configuration["serverHost"]?.Trim() is { Length: > 0 } host
        ? host
        : "http://127.0.0.1:22005",
    ApiKey = configuration["apiKey"] is { Length: > 0 } apiKey ? apiKey : "default",
    ServerLogPath = NullIfEmpty(configuration["serverLogPath"]),
    RequestTimeoutSeconds = ClampInt(configuration["requestTimeoutSeconds"], 20, 1, 300),
    ReadOnly = ParseBool(configuration["readOnly"], false),
    RequireConfirmation = ParseBool(configuration["requireConfirmation"], true),
    ToolPermissions = NullIfEmpty(configuration["toolPermissions"]),
    AuditLogPath = NullIfEmpty(configuration["auditLogPath"]),
    AuditLogDisabled = ParseBool(configuration["auditLogDisabled"], false),
    AuditMaxArgumentLength = ClampInt(configuration["auditMaxArgumentLength"], 500, 64, 10_000),
};

builder.Services.AddMtaDebugCompanionMcpServices(options);
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IToolCallerAccessor, HttpToolCallerAccessor>();
builder.Services.AddSingleton(new McpRuntimeInfo(
    builder.Environment.ContentRootPath,
    builder.Environment.EnvironmentName));

builder.Services
    .AddMcpServer(mcp =>
    {
        mcp.ServerInfo = new Implementation
        {
            Name = "mta-debug-companion",
            Title = "MTA Debug Companion",
            Version = ServerVersion,
            Description = "Inspect and debug a running Multi Theft Auto: San Andreas server.",
            WebsiteUrl = "https://wiki.multitheftauto.com/",
        };
        mcp.ServerInstructions = """
            MTA Debug Companion controls a real MTA:SA server through the local debugCompanion resource.

            Safety model:
            - Tools are classified read, write or admin. GetMcpHealth reports the effective permissions.
            - If readOnly=true, only read tools are listed and callable; write/admin tools are hidden and rejected.
            - RunCode, RestartResourceSafe, RunClientCode, SendKey and StopResource require an explicit "confirm": true argument.
            - Every call is written to an append-only JSONL audit log with redacted arguments.
            - Never put API keys, passwords or other secrets into RunCode, chat or log content.

            Workflow:
            - Start with GetMcpHealth, GetServerStatus and GetServerMetrics.
            - Use purpose-built tools before RunCode. Use ListResources/GetResourceInfo and ListPlayers/GetPlayerInfo.
            - GetLogs/GetServerLog/GetResourceErrors/GetCrashReport show recent errors and crash signatures.
            - Element inspection is paginated; respect limit/offset and use nextOffset to continue.
            - LintResource before restarting; CaptureState/DiffState around test steps; StartEventTrace/GetEventTrace for event ordering.
            - After a resource or code change, check GetLogs for errors and confirm the resulting state.
            """;
        mcp.Capabilities = new ServerCapabilities
        {
            Tools = new ToolsCapability { ListChanged = false },
        };
        mcp.Filters.Request.CallToolFilters.Add(ToolSecurityFilters.CallTool);
        mcp.Filters.Request.ListToolsFilters.Add(ToolSecurityFilters.ListTools);
    })
    .WithToolsFromAssembly(typeof(MtaDebugCompanionTools).Assembly)
    .WithHttpTransport(transport => transport.Stateless = true);

var app = builder.Build();

if (HasFlag(args, "--help") || HasFlag(args, "-h"))
{
    PrintHelp();
    return;
}

if (HasFlag(args, "--version"))
{
    Console.WriteLine(ServerVersion);
    return;
}

if (HasFlag(args, "--init-config"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var bootstrapper = scope.ServiceProvider.GetRequiredService<ConfigBootstrapper>();
    Environment.ExitCode = await bootstrapper.InitAsync(
        GetOption(args, "--server-path"),
        GetOption(args, "--output"),
        HasFlag(args, "--force"));
    return;
}

if (HasFlag(args, "--doctor"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var diagnostics = scope.ServiceProvider.GetRequiredService<McpDiagnosticsService>();
    var report = await diagnostics.GetHealthAsync(checkMta: true);
    Console.WriteLine(report);
    try
    {
        using var document = JsonDocument.Parse(report);
        var status = document.RootElement.TryGetProperty("status", out var value)
            ? value.GetString()
            : null;
        Environment.ExitCode = string.Equals(status, "error", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
    }
    catch (JsonException)
    {
        Environment.ExitCode = 1;
    }

    return;
}

if (HasFlag(args, "--self-test"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var diagnostics = scope.ServiceProvider.GetRequiredService<McpDiagnosticsService>();
    var result = diagnostics.SelfTest();
    Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    Environment.ExitCode = result.Ok ? 0 : 1;
    return;
}

app.MapMcp("/");
app.Run();

static string? NullIfEmpty(string? value) =>
    string.IsNullOrWhiteSpace(value) ? null : value.Trim();

static int ClampInt(string? value, int fallback, int minimum, int maximum) =>
    int.TryParse(value, out var parsed) ? Math.Clamp(parsed, minimum, maximum) : fallback;

static bool ParseBool(string? value, bool fallback) =>
    bool.TryParse(value, out var parsed) ? parsed : fallback;

static bool HasFlag(string[] args, string name) =>
    args.Any(argument => string.Equals(argument, name, StringComparison.OrdinalIgnoreCase));

static string? GetOption(string[] args, string name)
{
    for (var index = 0; index < args.Length; index++)
    {
        if (string.Equals(args[index], name, StringComparison.OrdinalIgnoreCase))
        {
            return index + 1 < args.Length && !args[index + 1].StartsWith('-')
                ? args[index + 1]
                : null;
        }

        var prefix = name + "=";
        if (args[index].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return args[index][prefix.Length..];
        }
    }

    return null;
}

static void PrintHelp()
{
    Console.WriteLine("""
        MTA Debug Companion MCP server

        Usage:
          MtaDebugCompanionMcp.Http [options]

        Options:
          --init-config              Detect the MTA server and write appsettings.local.json
          --server-path <path>       MTA server root for --init-config
          --output <path>            Output file for --init-config (default: project/publish appsettings.local.json)
          --force                    Overwrite an existing config with --init-config
          --doctor                   Print a redacted health report and exit
          --self-test                Validate configuration, permissions and redaction; exit non-zero on failure
          --version                  Print the server version
          -h, --help                 Show this help

        Environment:
          Configuration keys can be overridden with MTA_MCP_<key>, for example
          MTA_MCP_readOnly=true or MTA_MCP_serverLogPath=C:\MTA\server\logs\server.log.
        """);
}

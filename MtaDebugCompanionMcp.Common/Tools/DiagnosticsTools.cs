using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>
/// MCP tools for log watching, per-resource error triage and connection
/// diagnostics. All tools in this class are read-only.
/// </summary>
[McpServerToolType]
[Description("Watch logs, summarize errors for one resource, and verify MTA/MCP connectivity without changing server state.")]
public class DiagnosticsTools(LogWatcherService logs, DiagnosticsService diagnostics)
{
    private const string MtaLogoUrl = "https://wiki.multitheftauto.com/images/thumb/5/58/Mtalogo.png/100px-Mtalogo.png";

    [McpServerTool(
        Name = nameof(WaitForLog),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Wait for a regex (default) or literal text match in MTA's in-memory debug log or server.log from disk.
        Returns the matching line, source, cursor and wait time, or a clean timeout result. Pass the returned
        cursor as sinceCursor to continue from the same position. timeoutMs is clamped to 0..60000; 0 performs
        one scan. source is auto, memory or file. Use GetResourceErrors or GetLogs when you need the surrounding lines.
        """)]
    public Task<string> WaitForLog(
        string pattern,
        int timeoutMs = 5000,
        string? sinceCursor = null,
        string source = "auto",
        string mode = "regex",
        bool ignoreCase = true,
        CancellationToken cancellationToken = default) =>
        logs.WaitForLogAsync(pattern, timeoutMs, sinceCursor, source, mode, ignoreCase, cancellationToken);

    [McpServerTool(
        Name = nameof(GetResourceErrors),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Summarize errors and warnings for one resource from MTA's in-memory debug log and the tail of server.log.
        Returns counts (errors, warnings, total) and the latest matching lines with timestamps and source. 'name'
        is required. 'lines' limits the latest lines (1..200). 'since' is an optional Unix timestamp in seconds;
        only entries at or after it are counted.
        """)]
    public Task<string> GetResourceErrors(
        string name,
        int lines = 20,
        long? since = null,
        CancellationToken cancellationToken = default) =>
        logs.GetResourceErrorsAsync(name, lines, since, cancellationToken);

    [McpServerTool(
        Name = nameof(GetConnectionDiagnostics),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Diagnose the MCP -> MTA connection in one call: configured host, HTTP reachability and latency, API key
        validity (the key itself is never returned), TCP checks for the HTTP and game ports, MTA server identity
        and player counts, MCP process details, and the last error. The game port is UDP, so its TCP check is
        informational. Use this first when other tools report unreachable or 'Unauthorised'.
        """)]
    public Task<string> GetConnectionDiagnostics(CancellationToken cancellationToken = default) =>
        diagnostics.GetConnectionDiagnosticsAsync(cancellationToken);
}

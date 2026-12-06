using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Diagnostics;
using MtaDebugCompanionMcp.Common.Security;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>Operational diagnostics, metrics and audit access.</summary>
[McpServerToolType]
[Description("MCP server health/doctor, live MTA performance metrics, and the local audit log.")]
public class MtaOperationsTools(
    McpDiagnosticsService diagnostics,
    MtaDebugService debug,
    AuditLogger audit)
{
    private const string MtaLogoUrl = "https://wiki.multitheftauto.com/images/thumb/5/58/Mtalogo.png/100px-Mtalogo.png";

    [McpServerTool(Name = nameof(GetMcpHealth), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("""
        Run a redacted doctor check of the MCP server and its MTA connection: SDK version, configuration
        presence (API key is never printed), MTA reachability/authentication, server.log and audit log
        paths, screenshot capability, read-only state and per-tool permissions.
        Set checkMta=false to skip the live MTA round-trip (useful when troubleshooting startup).
        """)]
    public Task<string> GetMcpHealth(bool checkMta = true, CancellationToken cancellationToken = default) =>
        diagnostics.GetHealthAsync(checkMta, cancellationToken);

    [McpServerTool(Name = nameof(GetServerMetrics), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("""
        Get live MTA server metrics in one call: FPS, uptime, Lua/server memory, player and entity
        counts, resource totals, game/HTTP ports, and network/performance stats when the MTA version
        exposes them. Unavailable fields are null or marked with *Available=false.
        """)]
    public Task<string> GetServerMetrics(CancellationToken cancellationToken = default) =>
        debug.GetServerMetrics(cancellationToken);

    [McpServerTool(Name = nameof(GetAuditLog), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("Read the newest entries from the append-only JSONL audit log (tool calls, outcomes, caller/session where available, redacted arguments). Admin scope; requires 'lines' 1-2000.")]
    public Task<string> GetAuditLog(int lines = 100, CancellationToken cancellationToken = default) =>
        Task.FromResult(audit.ReadTail(lines));
}

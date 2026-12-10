using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

[McpServerToolType]
public sealed class PerformanceStatsTools(PerformanceStatsService performance)
{
    private const string MtaLogoUrl = "https://multitheftauto.com/images/mta-logo.png";

    [McpServerTool(Name = nameof(GetPerformanceStats), IconSource = MtaLogoUrl, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        Return MTA's built-in getPerformanceStats table (columns and rows) as JSON. This is server-wide
        performance data, not specific to the resource being debugged. Use limit to cap large tables.
        """)]
    public Task<string> GetPerformanceStats(int limit = 200, CancellationToken cancellationToken = default) =>
        performance.GetAsync(limit, cancellationToken);
}

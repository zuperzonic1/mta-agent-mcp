using System.Text.Json;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Reads MTA's built-in performance table without knowing anything about the
/// target resource. The column/row shape is intentionally preserved so agents
/// can query the same data the MTA console exposes.
/// </summary>
public sealed class PerformanceStatsService(MtaDebugService debug)
{
    public async Task<string> GetAsync(int limit = 200, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 1000);
        var lua = $$"""
            (function()
                if type(getPerformanceStats) ~= "function" then
                    return toJSON({ available = false, reason = "getPerformanceStats is not available on this server" })
                end
                local ok, columns, rows = pcall(getPerformanceStats, "")
                if not ok then
                    return toJSON({ available = false, reason = tostring(columns) })
                end
                local output = {}
                local total = type(rows) == "table" and #rows or 0
                for index = 1, math.min(total, {{take}}) do
                    output[#output + 1] = rows[index]
                end
                return toJSON({
                    available = true,
                    columns = columns or {},
                    rows = output,
                    total = total,
                    returned = #output,
                    limited = total > #output
                })
            end)()
            """;
        return await debug.QueryJsonAsync(lua, cancellationToken);
    }
}

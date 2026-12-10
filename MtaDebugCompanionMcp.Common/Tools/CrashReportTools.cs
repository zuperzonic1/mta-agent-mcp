using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

[McpServerToolType]
public sealed class CrashReportTools(ServerLogReader serverLog)
{
    private const string MtaLogoUrl = "https://multitheftauto.com/images/mta-logo.png";
    private static readonly string[] ErrorMarkers =
    [
        "error", "exception", "crash", "failed", "failure", "access violation",
        "assert", "stack trace", "fatal", "abort"
    ];

    [McpServerTool(Name = nameof(GetCrashReport), IconSource = MtaLogoUrl, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        Scan the tail of the MTA server log for crash/error signatures and return a compact report:
        matched line count, the latest error, crash-like lines, and the most recent matches with line numbers.
        This is read-only and works even when the server is not currently accepting HTTP requests.
        """)]
    public Task<string> GetCrashReport(int lines = 300, string? contains = null, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(lines, 20, 2000);
        var tail = serverLog.ReadTail(take);
        if (string.IsNullOrEmpty(tail))
        {
            return Task.FromResult(JsonSerializer.Serialize(new
            {
                available = false,
                reason = "server log is unavailable; configure serverLogPath",
            }));
        }

        var filter = string.IsNullOrWhiteSpace(contains) ? null : contains.Trim();
        var all = tail.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var matches = new List<(int Line, string Text)>();
        for (var i = 0; i < all.Length; i++)
        {
            var text = all[i];
            if (filter is not null && !text.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (ErrorMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            {
                matches.Add((i + 1, text.Trim()));
            }
        }

        var crashLines = matches
            .Where(match => match.Text.Contains("crash", StringComparison.OrdinalIgnoreCase)
                || match.Text.Contains("exception", StringComparison.OrdinalIgnoreCase)
                || match.Text.Contains("access violation", StringComparison.OrdinalIgnoreCase)
                || match.Text.Contains("assert", StringComparison.OrdinalIgnoreCase)
                || match.Text.Contains("fatal", StringComparison.OrdinalIgnoreCase))
            .TakeLast(20)
            .Select(match => new { line = match.Line, text = match.Text })
            .ToArray();

        var recent = matches
            .TakeLast(30)
            .Select(match => new { line = match.Line, text = match.Text })
            .ToArray();

        return Task.FromResult(JsonSerializer.Serialize(new
        {
            available = true,
            scannedLines = all.Length,
            matched = matches.Count,
            lastError = matches.LastOrDefault().Text,
            lastErrorLine = matches.Count == 0 ? 0 : matches[^1].Line,
            crashLike = crashLines.Length,
            crashLines,
            recent,
            filter,
            note = matches.Count == 0 ? "No crash/error signatures found in the requested tail." : null,
        }));
    }
}

using System.Text;
using MtaDebugCompanionMcp.Common.Configuration;
using MtaDebugCompanionMcp.Common.Contracts;
using MtaDebugCompanionMcp.Common.Models;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Reads the tail of the MTA server's text log. The file is opened with
/// <see cref="FileShare.ReadWrite"/> so the running server can keep writing.
/// </summary>
public sealed class ServerLogReader(MtaDebugCompanionOptions options)
{
    public const int DefaultLines = 100;
    public const int MaxLines = 2000;

    private const int MaxTailBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Reads one page of the tail window. Without a cursor the newest
    /// <paramref name="lines"/> entries are returned (legacy behaviour); pass
    /// <see cref="PageInfo.PrevCursor"/> or a cursor from another page to walk
    /// backwards/forwards inside the current 2 MiB window.
    /// </summary>
    public ServerLogResult ReadPage(
        int lines,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lines = Math.Clamp(lines, 1, MaxLines);

        var path = options.ServerLogPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return ToolResult.Failure<ServerLogResult>(
                "config_missing",
                "'serverLogPath' is not configured. Set it to the absolute path of the MTA " +
                "server.log file in appsettings.local.json (for example " +
                "\"serverLogPath\": \"C:\\\\MTA Server\\\\mods\\\\deathmatch\\\\logs\\\\server.log\").");
        }

        if (!File.Exists(path))
        {
            return ToolResult.Failure<ServerLogResult>(
                "log_not_found",
                $"server log not found at '{path}'. Check 'serverLogPath' in appsettings.local.json.");
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 64 * 1024,
                FileOptions.SequentialScan);

            var length = stream.Length;
            if (length == 0)
            {
                return EmptyResult(path, lines, windowBytes: 0, windowTruncated: false);
            }

            var take = (int)Math.Min(length, MaxTailBytes);
            stream.Seek(length - take, SeekOrigin.Begin);

            var buffer = new byte[take];
            stream.ReadExactly(buffer);

            // If we started mid-file, drop the partial first line.
            var text = Encoding.UTF8.GetString(buffer);
            if (take < length)
            {
                var newline = text.IndexOf('\n');
                if (newline >= 0)
                {
                    text = text[(newline + 1)..];
                }
            }

            var allLines = text.Replace("\r\n", "\n").Split('\n');
            var count = allLines.Length;
            if (count > 0 && allLines[^1].Length == 0)
            {
                count--;
            }

            if (count == 0)
            {
                return EmptyResult(path, lines, take, take < length);
            }

            if (!PageInfo.TryResolveOffset(cursor, count, lines, tail: true, out var offset, out var error))
            {
                return ToolResult.Failure<ServerLogResult>(
                    "invalid_cursor",
                    error!,
                    new Dictionary<string, string?> { ["cursor"] = cursor });
            }

            var page = PageInfo.Create(count, offset, lines);
            var selected = new string[page.Returned];
            for (var i = 0; i < selected.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                selected[i] = RedactApiKey(allLines[offset + i]);
            }

            return new ServerLogResult
            {
                Path = path,
                Lines = selected,
                Count = selected.Length,
                TotalLines = count,
                WindowBytes = take,
                WindowTruncated = take < length,
                Page = page
            };
        }
        catch (IOException ex)
        {
            return ToolResult.Failure<ServerLogResult>(
                "log_read_failed",
                $"could not read server log '{path}': {ex.Message}",
                new Dictionary<string, string?> { ["path"] = path });
        }
        catch (UnauthorizedAccessException ex)
        {
            return ToolResult.Failure<ServerLogResult>(
                "log_access_denied",
                $"access denied reading server log '{path}': {ex.Message}",
                new Dictionary<string, string?> { ["path"] = path });
        }
    }

    /// <summary>Legacy text-only entry point.</summary>
    public string ReadTail(int lines)
    {
        var result = ReadPage(lines);
        if (!result.Ok)
        {
            return ToolResults.ErrorText(result);
        }

        return result.Lines is { Count: > 0 }
            ? string.Join('\n', result.Lines)
            : "(server.log is empty)";
    }

    private static ServerLogResult EmptyResult(string path, int lines, long windowBytes, bool windowTruncated) =>
        new()
        {
            Path = path,
            Lines = [],
            Count = 0,
            TotalLines = 0,
            WindowBytes = windowBytes,
            WindowTruncated = windowTruncated,
            Page = PageInfo.Create(0, 0, lines)
        };

    /// <summary>
    /// A generated debugCompanion key can end up in server.log (for example via
    /// the resource's /generatekey command). Never echo it back through a tool.
    /// </summary>
    private string RedactApiKey(string text)
    {
        var key = options.ApiKey;
        if (string.IsNullOrEmpty(key) || key == "default" || key.Length < 8)
        {
            return text;
        }

        return text.Replace(key, "<redacted-api-key>", StringComparison.Ordinal);
    }
}

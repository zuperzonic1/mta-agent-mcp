using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Waits for a pattern in the MTA in-memory debug log and/or the on-disk
/// server.log, and extracts resource-scoped errors from both sources.
/// </summary>
public sealed class LogWatcherService(MtaDebugService debug, ServerLogReader serverLog)
{
    private const int PollIntervalMs = 250;
    private const int MaxRegexLength = 2000;
    private const int MaxMatchesPerScan = 20;

    private static readonly Regex FileLevelPattern = new(
        @"^\[(?<time>[^\]]+)\]\s*(?<level>ERROR|WARNING):\s*(?<message>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ErrorHintPattern = new(
        @"\b(error|failed|failure|attempt to|access denied|bad argument|script error)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex WarningHintPattern = new(
        @"\b(warn|warning|deprecated)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // ------------------------------------------------------------ wait

    public async Task<string> WaitForLogAsync(
        string? pattern,
        int timeoutMs = 5000,
        string? sinceCursor = null,
        string? source = "auto",
        string? mode = "regex",
        bool ignoreCase = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return ErrorResult("pattern is required");
        }

        if (pattern.Length > MaxRegexLength)
        {
            return ErrorResult($"pattern is too long (max {MaxRegexLength} characters)");
        }

        source = NormalizeSource(source);
        if (source is null)
        {
            return ErrorResult("source must be 'auto', 'memory' or 'file'");
        }

        mode = (mode ?? "regex").Trim().ToLowerInvariant();
        if (mode is not ("regex" or "text"))
        {
            return ErrorResult("mode must be 'regex' or 'text'");
        }

        Regex? regex = null;
        if (mode == "regex")
        {
            try
            {
                regex = new Regex(
                    pattern,
                    RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None),
                    TimeSpan.FromMilliseconds(100));
            }
            catch (ArgumentException ex)
            {
                return ErrorResult($"invalid regular expression: {ex.Message}");
            }
        }

        timeoutMs = Math.Clamp(timeoutMs, 0, 60_000);

        if (!TryParseCursor(sinceCursor, out var cursor, out var cursorError))
        {
            return ErrorResult(cursorError!);
        }

        long? memoryTime = source is "auto" or "memory" ? cursor?.MemoryTime : null;
        var memoryCount = source is "auto" or "memory" ? cursor?.MemoryCount ?? 0 : 0;
        var fileOffset = source is "auto" or "file" ? cursor?.FileOffset : null;
        var started = Stopwatch.StartNew();
        var scannedMemory = 0;
        var scannedFile = 0;
        var memoryError = (string?)null;
        var fileError = (string?)null;
        var memoryAvailable = false;
        var fileAvailable = false;

        while (true)
        {
            var batch = new List<HybridLogLine>();

            if (source is "auto" or "memory")
            {
                var read = await ReadMemoryAsync(memoryTime, memoryCount, cancellationToken);
                memoryError = read.Error;
                memoryAvailable = read.Error is null;
                memoryTime = read.MaxTime;
                memoryCount = read.CountAtMaxTime;
                scannedMemory += read.Entries.Count;

                foreach (var entry in read.Entries)
                {
                    batch.Add(entry);
                }
            }

            if (source is "auto" or "file")
            {
                var read = serverLog.ReadFrom(fileOffset);
                fileError = read.Error;
                fileAvailable = read.Available;
                fileOffset = read.Available ? read.NextOffset : fileOffset;
                if (read.Available)
                {
                    var fileLines = SplitLines(read.Text);
                    scannedFile += fileLines.Count;
                    for (var i = 0; i < fileLines.Count; i++)
                    {
                        batch.Add(new HybridLogLine(
                            "file",
                            fileLines[i],
                            null,
                            null,
                            null,
                            null,
                            i));
                    }
                }
            }

            var matches = new List<HybridLogLine>();
            try
            {
                foreach (var line in batch)
                {
                    if (Matches(line.Text, pattern, mode, regex, ignoreCase))
                    {
                        matches.Add(line);
                        if (matches.Count >= MaxMatchesPerScan)
                        {
                            break;
                        }
                    }
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return ErrorResult("regular expression timed out while scanning the logs; simplify the pattern");
            }

            var nextCursor = BuildCursor(source, memoryTime, memoryCount, fileOffset);
            if (matches.Count > 0)
            {
                var first = matches[0];
                string firstMatch;
                try
                {
                    firstMatch = mode == "regex"
                        ? (regex!.Match(first.Text) is { Success: true } match ? match.Value : pattern)
                        : pattern;
                }
                catch (RegexMatchTimeoutException)
                {
                    return ErrorResult("regular expression timed out while matching the result; simplify the pattern");
                }

                return JsonToolOutput.Serialize(new
                {
                    matched = true,
                    timedOut = false,
                    pattern,
                    mode,
                    ignoreCase,
                    source = first.Source,
                    line = first.Text,
                    match = firstMatch,
                    index = first.Index,
                    lineNumber = first.LineNumber,
                    time = first.Time,
                    cursor = nextCursor,
                    waitedMs = started.ElapsedMilliseconds,
                    scanned = new
                    {
                        memory = scannedMemory,
                        file = scannedFile
                    },
                    matches = matches.Select(item => new
                    {
                        source = item.Source,
                        line = item.Text,
                        index = item.Index,
                        lineNumber = item.LineNumber,
                        time = item.Time
                    }).ToArray()
                });
            }

            if (started.ElapsedMilliseconds >= timeoutMs)
            {
                return JsonToolOutput.Serialize(new
                {
                    matched = false,
                    timedOut = true,
                    pattern,
                    mode,
                    ignoreCase,
                    source,
                    cursor = nextCursor,
                    waitedMs = started.ElapsedMilliseconds,
                    scanned = new
                    {
                        memory = scannedMemory,
                        file = scannedFile
                    },
                    memory = new
                    {
                        available = memoryAvailable,
                        error = memoryError
                    },
                    file = new
                    {
                        available = fileAvailable,
                        error = fileError
                    }
                });
            }

            var remaining = timeoutMs - (int)started.ElapsedMilliseconds;
            await Task.Delay(Math.Min(PollIntervalMs, Math.Max(1, remaining)), cancellationToken);
        }
    }

    // ------------------------------------------------------ resource errors

    public async Task<string> GetResourceErrorsAsync(
        string name,
        int lines = 20,
        long? since = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Error: resource name is required.";
        }

        name = name.Trim();
        lines = Math.Clamp(lines, 1, 200);

        var rows = new List<DiagnosticRow>();
        var notes = new List<string>();

        string? state = null;
        var info = await debug.GetResourceInfo(name);
        if (!JsonToolOutput.IsErrorText(info))
        {
            try
            {
                using var document = JsonDocument.Parse(info);
                var root = JsonToolOutput.Normalize(document.RootElement);
                state = JsonToolOutput.GetString(root, "state");
            }
            catch (JsonException)
            {
                // The state is useful but not required for the error report.
            }
        }
        else
        {
            notes.Add(serverLog.RedactApiKey(info));
        }

        var memoryAvailable = false;
        var memoryError = (string?)null;
        var memoryRaw = await debug.GetLogs(100);
        if (JsonToolOutput.IsErrorText(memoryRaw))
        {
            memoryError = memoryRaw;
        }
        else
        {
            memoryAvailable = true;
            try
            {
                using var document = JsonDocument.Parse(memoryRaw);
                foreach (var entry in EnumerateLogEntries(document.RootElement))
                {
                    var message = serverLog.RedactApiKey(
                        JsonToolOutput.GetString(entry, "message") ?? string.Empty);
                    var time = JsonToolOutput.GetLong(entry, "time");
                    var level = JsonToolOutput.GetInt(entry, "level");
                    var severity = ClassifyMemorySeverity(level, message);
                    if (severity is null)
                    {
                        continue;
                    }

                    var file = JsonToolOutput.GetString(entry, "file");
                    if (!MatchesResource($"{message} {file}", name))
                    {
                        continue;
                    }

                    if (since is not null && time is not null && time < since)
                    {
                        continue;
                    }

                    rows.Add(new DiagnosticRow(
                        "memory",
                        severity,
                        message,
                        time,
                        file,
                        JsonToolOutput.GetInt(entry, "line"),
                        level));
                }
            }
            catch (JsonException ex)
            {
                memoryAvailable = false;
                memoryError = $"Could not parse GetLogs response: {ex.Message}";
            }
        }

        var fileAvailable = false;
        var fileError = (string?)null;
        var tail = serverLog.ReadTail(2000);
        if (tail.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
        {
            fileError = tail;
        }
        else
        {
            fileAvailable = true;
            var fileLines = SplitLines(tail);
            for (var i = 0; i < fileLines.Count; i++)
            {
                var line = fileLines[i];
                var parsed = FileLevelPattern.Match(line);
                string severity;
                string message;
                DateTimeOffset? time = null;

                if (parsed.Success)
                {
                    severity = parsed.Groups["level"].Value.Equals("ERROR", StringComparison.OrdinalIgnoreCase)
                        ? "error"
                        : "warning";
                    message = parsed.Groups["message"].Value;
                    if (DateTime.TryParseExact(
                            parsed.Groups["time"].Value,
                            "yyyy-MM-dd HH:mm:ss",
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeLocal,
                            out var timestamp))
                    {
                        time = new DateTimeOffset(timestamp);
                    }
                }
                else if (line.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
                {
                    severity = "error";
                    message = line;
                }
                else if (line.Contains("WARNING:", StringComparison.OrdinalIgnoreCase))
                {
                    severity = "warning";
                    message = line;
                }
                else
                {
                    continue;
                }

                if (!MatchesResource(line, name))
                {
                    continue;
                }

                if (since is not null && time is not null && time.Value.ToUnixTimeSeconds() < since)
                {
                    continue;
                }

                rows.Add(new DiagnosticRow(
                    "file",
                    severity,
                    message,
                    time?.ToUnixTimeSeconds(),
                    null,
                    i + 1,
                    null));
            }
        }

        var errorCount = rows.Count(row => row.Severity == "error");
        var warningCount = rows.Count(row => row.Severity == "warning");
        var latest = rows
            .OrderByDescending(row => row.Time ?? 0)
            .ThenByDescending(row => row.Source)
            .Take(lines)
            .ToArray();

        if (!memoryAvailable && !fileAvailable)
        {
            notes.Add("Neither the in-memory log nor server.log could be read.");
        }

        return JsonToolOutput.Serialize(new
        {
            available = memoryAvailable || fileAvailable,
            resource = name,
            state,
            since,
            counts = new
            {
                errors = errorCount,
                warnings = warningCount,
                total = rows.Count
            },
            memory = new
            {
                available = memoryAvailable,
                error = memoryError
            },
            file = new
            {
                available = fileAvailable,
                error = fileError
            },
            latest,
            notes
        });
    }

    // Cursors are intentionally byte-based, so a restarted MCP scans the recent
    // 512 KB instead of replaying the whole file.

    // ------------------------------------------------------------ memory

    private async Task<MemoryRead> ReadMemoryAsync(
        long? cursorTime,
        int cursorCount,
        CancellationToken cancellationToken)
    {
        var raw = await debug.GetLogs(100, cancellationToken);
        if (JsonToolOutput.IsErrorText(raw))
        {
            return new MemoryRead([], cursorTime ?? 0, cursorCount,
                FormatMemoryCursor(cursorTime ?? 0, cursorCount), raw);
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var entries = EnumerateLogEntries(document.RootElement);
            if (entries.Count == 0 && document.RootElement.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
            {
                return new MemoryRead([], cursorTime ?? 0, cursorCount,
                    FormatMemoryCursor(cursorTime ?? 0, cursorCount),
                    "GetLogs returned an unexpected response");
            }

            var all = new List<HybridLogLine>();
            foreach (var entry in entries)
            {
                var message = serverLog.RedactApiKey(
                    JsonToolOutput.GetString(entry, "message") ?? string.Empty);
                all.Add(new HybridLogLine(
                    "memory",
                    message,
                    JsonToolOutput.GetLong(entry, "time"),
                    JsonToolOutput.GetString(entry, "file"),
                    JsonToolOutput.GetInt(entry, "line"),
                    MapDebugLevel(JsonToolOutput.GetInt(entry, "level")),
                    0));
            }

            // A cursor is encoded as the newest seen second plus the number of
            // entries already consumed at exactly that second.
            var fresh = new List<HybridLogLine>();
            var occurrences = 0;
            for (var i = 0; i < all.Count; i++)
            {
                var time = all[i].Time ?? 0;
                var include = cursorTime is null
                    ? true
                    : time > cursorTime
                      || (time == cursorTime && ++occurrences > cursorCount);

                if (include)
                {
                    fresh.Add(all[i] with { Index = i });
                }
            }

            var maxTime = all.Count == 0 ? 0 : all.Max(item => item.Time ?? 0);
            var countAtMax = all.Count(item => (item.Time ?? 0) == maxTime);
            return new MemoryRead(
                fresh,
                maxTime,
                countAtMax,
                FormatMemoryCursor(maxTime, countAtMax),
                null);
        }
        catch (JsonException ex)
        {
            return new MemoryRead([], cursorTime ?? 0, cursorCount,
                FormatMemoryCursor(cursorTime ?? 0, cursorCount),
                $"Could not parse GetLogs response: {ex.Message}");
        }
    }

    private static string FormatMemoryCursor(long time, int count) =>
        $"memory:{time}:{count}";

    // ------------------------------------------------------------- cursor

    private static bool TryParseCursor(string? value, out LogCursor? cursor, out string? error)
    {
        cursor = null;
        error = null;

        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        value = value.Trim();
        if (value.StartsWith("memory:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = value["memory:".Length..].Split(':');
            if (parts.Length != 2 ||
                !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var time) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
            {
                error = "Invalid memory cursor. Expected 'memory:<unixTime>:<count>'.";
                return false;
            }

            cursor = new LogCursor(time, count, null);
            return true;
        }

        if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!long.TryParse(value["file:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset))
            {
                error = "Invalid file cursor. Expected 'file:<byteOffset>'.";
                return false;
            }

            cursor = new LogCursor(null, 0, offset);
            return true;
        }

        if (value.StartsWith("auto:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = value["auto:".Length..].Split(':');
            if (parts.Length != 3 ||
                !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var time) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ||
                !long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset))
            {
                error = "Invalid auto cursor. Expected 'auto:<unixTime>:<count>:<byteOffset>'.";
                return false;
            }

            cursor = new LogCursor(time, count, offset);
            return true;
        }

        error = "Invalid cursor. Use the cursor returned by WaitForLog.";
        return false;
    }

    private static string BuildCursor(string source, long? memoryTime, int memoryCount, long? fileOffset) =>
        source switch
        {
            "memory" => FormatMemoryCursor(memoryTime ?? 0, memoryCount),
            "file" => $"file:{fileOffset ?? 0}",
            _ => $"auto:{memoryTime ?? 0}:{memoryCount}:{fileOffset ?? 0}"
        };

    // ------------------------------------------------------------- helpers

    private static string? NormalizeSource(string? source)
    {
        source = (source ?? "auto").Trim().ToLowerInvariant();
        return source is "auto" or "memory" or "file" ? source : null;
    }

    private static bool Matches(string line, string pattern, string mode, Regex? regex, bool ignoreCase) =>
        mode == "text"
            ? line.Contains(pattern, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            : regex!.IsMatch(line);

    private static string? ClassifyMemorySeverity(int? level, string message)
    {
        if (level == 1)
        {
            return "error";
        }

        if (level == 2)
        {
            return "warning";
        }

        if (ErrorHintPattern.IsMatch(message))
        {
            return "error";
        }

        return WarningHintPattern.IsMatch(message) ? "warning" : null;
    }

    private static string MapDebugLevel(int? level) =>
        level switch
        {
            1 => "error",
            2 => "warning",
            3 => "debug",
            _ => "info"
        };

    private static bool MatchesResource(string text, string name) =>
        text.Contains(name, StringComparison.OrdinalIgnoreCase) ||
        text.Contains($"resources/{name}/", StringComparison.OrdinalIgnoreCase) ||
        text.Contains($"resources\\{name}\\", StringComparison.OrdinalIgnoreCase);

    private static List<string> SplitLines(string text) =>
        text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

    private static List<JsonElement> EnumerateLogEntries(JsonElement root)
    {
        var entries = new List<JsonElement>();
        if (root.ValueKind == JsonValueKind.Array)
        {
            entries.AddRange(root.EnumerateArray());
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            entries.Add(root);
        }

        return entries;
    }

    private static string ErrorResult(string message) =>
        JsonToolOutput.Serialize(new
        {
            matched = false,
            timedOut = false,
            error = message
        });

    private sealed record LogCursor(long? MemoryTime, int MemoryCount, long? FileOffset);

    private sealed record MemoryRead(
        List<HybridLogLine> Entries,
        long MaxTime,
        int CountAtMaxTime,
        string Cursor,
        string? Error);

    private sealed record HybridLogLine(
        string Source,
        string Text,
        long? Time,
        string? File,
        int? LineNumber,
        string? Level,
        int Index);

    private sealed record DiagnosticRow(
        string Source,
        string Severity,
        string Message,
        long? Time,
        string? File,
        int? Line,
        int? DebugLevel);
}

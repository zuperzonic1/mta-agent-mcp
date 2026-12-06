using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MtaDebugCompanionMcp.Common.Clients;
using MtaDebugCompanionMcp.Common.Contracts;
using MtaDebugCompanionMcp.Common.Models;

namespace MtaDebugCompanionMcp.Common.Services;

public sealed partial class MtaDebugService
{
    public const int DefaultLogLines = 100;
    public const int MaxLogLines = 100;
    public const int DefaultResourceLimit = 500;
    public const int MaxResourceLimit = 500;
    public const int DefaultPlayerLimit = 100;
    public const int MaxPlayerLimit = 500;
    public const int DefaultTrackerSamples = 20;
    public const int MaxTrackerSamples = 900;
    public const int DefaultTrackerEvents = 50;
    public const int MaxTrackerEvents = 500;

    public async Task<RunCodeResult> RunCodeAsync(
        string? code,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return ToolResult.Failure<RunCodeResult>(
                "invalid_argument",
                "code is required.",
                new Dictionary<string, string?> { ["argument"] = "code" });
        }

        var raw = await client.RunCode(code, cancellationToken);
        if (IsError(raw))
        {
            return FromError<RunCodeResult>(raw);
        }

        var output = CleanRunOutput(raw);
        return new RunCodeResult
        {
            Output = output,
            OutputIsJson = TryPrettyJson(output) is not null
        };
    }

    public async Task<ServerStatusResult> GetServerStatusAsync(
        CancellationToken cancellationToken = default)
    {
        var outcome = await QueryAsync<ServerStatusResult>(ServerStatusLua, cancellationToken);
        return outcome.Result ?? outcome.Failure!;
    }

    public async Task<ListResourcesResult> ListResourcesAsync(
        string? state = null,
        int limit = DefaultResourceLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, MaxResourceLimit);
        var outcome = await QueryAsync<ListResourcesResult>(
            ListResourcesLua(state),
            cancellationToken);
        if (outcome.Result is not { } result)
        {
            return outcome.Failure!;
        }

        var all = result.Resources ?? [];
        var total = all.Count;
        if (!PageInfo.TryResolveOffset(cursor, total, limit, tail: false, out var offset, out var error))
        {
            return InvalidCursor<ListResourcesResult>(cursor, error!);
        }

        var page = PageInfo.Create(total, offset, limit);
        var rows = all.Skip(page.Offset).Take(page.Returned).ToList();

        return result with
        {
            Count = rows.Count,
            TotalCount = total,
            Resources = rows,
            Page = page
        };
    }

    public async Task<GetResourceInfoResult> GetResourceInfoAsync(
        string? name,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return ToolResult.Failure<GetResourceInfoResult>(
                "invalid_argument",
                "resource name is required.",
                new Dictionary<string, string?> { ["argument"] = "name" });
        }

        var outcome = await QueryAsync<GetResourceInfoResult>(
            GetResourceInfoLua(name.Trim()),
            cancellationToken);
        return outcome.Result ?? outcome.Failure!;
    }

    public async Task<ListPlayersResult> ListPlayersAsync(
        int limit = DefaultPlayerLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, MaxPlayerLimit);
        var outcome = await QueryAsync<ListPlayersResult>(ListPlayersLua, cancellationToken);
        if (outcome.Result is not { } result)
        {
            return outcome.Failure!;
        }

        var all = result.Players ?? [];
        var total = all.Count;
        if (!PageInfo.TryResolveOffset(cursor, total, limit, tail: false, out var offset, out var error))
        {
            return InvalidCursor<ListPlayersResult>(cursor, error!);
        }

        var page = PageInfo.Create(total, offset, limit);
        var rows = all.Skip(page.Offset).Take(page.Returned).ToList();

        return result with
        {
            Count = rows.Count,
            TotalCount = total,
            Players = rows,
            Page = page
        };
    }

    public async Task<GetPlayerInfoResult> GetPlayerInfoAsync(
        string? player,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return ToolResult.Failure<GetPlayerInfoResult>(
                "invalid_argument",
                "player name is required.",
                new Dictionary<string, string?> { ["argument"] = "player" });
        }

        var outcome = await QueryAsync<GetPlayerInfoResult>(
            GetPlayerInfoLua(player.Trim()),
            cancellationToken);
        return outcome.Result ?? outcome.Failure!;
    }

    public async Task<TrackerSnapshotResult> GetTrackerSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        var outcome = await QueryAsync<TrackerSnapshotResult>(TrackerSnapshotLua, cancellationToken);
        return outcome.Result ?? outcome.Failure!;
    }

    public async Task<TrackerHistoryResult> GetTrackerHistoryAsync(
        int samples = DefaultTrackerSamples,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        samples = Math.Clamp(samples, 1, MaxTrackerSamples);
        var outcome = await QueryAsync<TrackerHistoryResult>(
            TrackerHistoryLua(MaxTrackerSamples),
            cancellationToken);
        if (outcome.Result is not { } result)
        {
            return outcome.Failure!;
        }

        if (result.Available == false)
        {
            return result;
        }

        var all = result.Samples ?? [];
        var total = all.Count;
        if (!PageInfo.TryResolveOffset(cursor, total, samples, tail: true, out var offset, out var error))
        {
            return InvalidCursor<TrackerHistoryResult>(cursor, error!);
        }

        var page = PageInfo.Create(total, offset, samples);
        var rows = all.Skip(page.Offset).Take(page.Returned).ToList();

        return result with
        {
            SampleCount = rows.Count,
            TotalSamples = total,
            Samples = rows,
            Page = page
        };
    }

    public async Task<TrackerEventsResult> GetTrackerEventsAsync(
        int count = DefaultTrackerEvents,
        string? eventType = null,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        count = Math.Clamp(count, 1, MaxTrackerEvents);
        var outcome = await QueryAsync<TrackerEventsResult>(
            TrackerEventsLua(500, eventType),
            cancellationToken);
        if (outcome.Result is not { } result)
        {
            return outcome.Failure!;
        }

        if (result.Available == false)
        {
            return result;
        }

        var all = result.Events ?? [];
        var total = all.Count;
        if (!PageInfo.TryResolveOffset(cursor, total, count, tail: true, out var offset, out var error))
        {
            return InvalidCursor<TrackerEventsResult>(cursor, error!);
        }

        var page = PageInfo.Create(total, offset, count);
        var rows = all.Skip(page.Offset).Take(page.Returned).ToList();

        return result with
        {
            Count = rows.Count,
            Matched = total,
            Events = rows,
            Page = page
        };
    }

    public async Task<DebugLogsResult> GetLogsAsync(
        int lines = DefaultLogLines,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        lines = Math.Clamp(lines, 1, MaxLogLines);

        var raw = await client.GetLogs(cancellationToken);
        if (IsError(raw))
        {
            return FromError<DebugLogsResult>(raw);
        }

        List<DebugLogEntry> entries;
        if (string.IsNullOrWhiteSpace(raw))
        {
            entries = [];
        }
        else
        {
            try
            {
                using var document = JsonDocument.Parse(raw);
                var root = Normalize(document.RootElement);
                if (root.ValueKind != JsonValueKind.Array)
                {
                    return InvalidResponse<DebugLogsResult>(
                        "debug log response was not a JSON array.");
                }

                entries = root.Deserialize<List<DebugLogEntry>>(ToolResults.Json) ?? [];
            }
            catch (JsonException ex)
            {
                return InvalidResponse<DebugLogsResult>(
                    $"debug log response was invalid JSON: {ex.Message}");
            }
        }

        if (!PageInfo.TryResolveOffset(cursor, entries.Count, lines, tail: true, out var offset, out var error))
        {
            return InvalidCursor<DebugLogsResult>(cursor, error!);
        }

        var page = PageInfo.Create(entries.Count, offset, lines);
        var rows = entries.Skip(page.Offset).Take(page.Returned).ToList();

        return new DebugLogsResult
        {
            Count = rows.Count,
            TotalCount = entries.Count,
            Entries = rows,
            Page = page
        };
    }

    public Task<ResourceActionResult> StartResourceAsync(
        string? name,
        CancellationToken cancellationToken = default) =>
        ResourceActionTypedAsync("start", name, cancellationToken);

    public Task<ResourceActionResult> RestartResourceAsync(
        string? name,
        CancellationToken cancellationToken = default) =>
        ResourceActionTypedAsync("restart", name, cancellationToken);

    public Task<ResourceActionResult> StopResourceAsync(
        string? name,
        CancellationToken cancellationToken = default) =>
        ResourceActionTypedAsync("stop", name, cancellationToken);

    // ------------------------------------------------------------ resource ops

    private async Task<ResourceActionResult> ResourceActionTypedAsync(
        string action,
        string? name,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return ToolResult.Failure<ResourceActionResult>(
                "invalid_argument",
                "resource name is required.",
                new Dictionary<string, string?> { ["argument"] = "name" });
        }

        name = name.Trim();
        var function = action switch
        {
            "start" => "startResource",
            "restart" => "restartResource",
            "stop" => "stopResource",
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown resource action.")
        };

        var outcome = await QueryPayloadOutcomeAsync(
            ResourceActionLua(function, name),
            cancellationToken);

        if (outcome.Payload is not { } payload)
        {
            return FromError<ResourceActionResult>(outcome.Raw ?? string.Empty);
        }

        try
        {
            var data = payload.Deserialize<ResourceActionPayload>(ToolResults.Json);
            if (data is null)
            {
                return InvalidResponse<ResourceActionResult>(
                    "resource action returned an empty payload.");
            }

            var after = data.AfterState;
            var actionSucceeded = action switch
            {
                "start" => after == "running",
                "restart" => after == "running",
                "stop" => after != "running",
                _ => false
            };

            var result = new ResourceActionResult
            {
                Action = action,
                Name = data.Name ?? name,
                Found = data.Found,
                BeforeState = data.BeforeState,
                AfterState = after,
                ActionSucceeded = actionSucceeded
            };

            if (data.Found == false)
            {
                result.Ok = false;
                result.ErrorCode = "resource_not_found";
                result.Message =
                    $"Resource '{name}' was not found. Use ListResources to see installed resources.";
            }
            else if (!actionSucceeded)
            {
                result.Ok = false;
                result.ErrorCode = $"resource_{action}_failed";
                result.Message = result.ToLegacyText();
            }

            return result;
        }
        catch (JsonException ex)
        {
            return InvalidResponse<ResourceActionResult>(
                $"resource action returned invalid JSON: {ex.Message}");
        }
    }

    // ------------------------------------------------------------- execution

    private async Task<QueryOutcome<T>> QueryAsync<T>(
        string lua,
        CancellationToken cancellationToken)
        where T : ToolResult, new()
    {
        var raw = await client.RunCode(lua, cancellationToken);
        if (IsError(raw))
        {
            return new QueryOutcome<T>(null, FromError<T>(raw));
        }

        var payloadText = ExtractRunPayload(raw);
        if (payloadText is null)
        {
            return new QueryOutcome<T>(
                null,
                InvalidResponse<T>("debugCompanion returned an unexpected response."));
        }

        try
        {
            using var document = JsonDocument.Parse(payloadText);
            var payload = Normalize(document.RootElement).Clone();
            var result = payload.Deserialize<T>(ToolResults.Json);
            if (result is null)
            {
                return new QueryOutcome<T>(
                    null,
                    InvalidResponse<T>("debugCompanion returned an empty payload."));
            }

            result.Ok = true;
            result.ErrorCode = null;
            result.Message = null;
            result.Details = null;
            result.GeneratedAtUtc = DateTimeOffset.UtcNow;
            return new QueryOutcome<T>(result, null);
        }
        catch (JsonException ex)
        {
            // Keep the failure actionable but avoid echoing a potentially large
            // Lua traceback as structured data.
            return new QueryOutcome<T>(
                null,
                InvalidResponse<T>($"debugCompanion returned invalid JSON: {ex.Message}"));
        }
    }


    private async Task<RawQueryOutcome> QueryPayloadOutcomeAsync(
        string lua,
        CancellationToken cancellationToken)
    {
        var raw = await client.RunCode(lua, cancellationToken);
        if (IsError(raw))
        {
            return new RawQueryOutcome(null, raw);
        }

        var payloadText = ExtractRunPayload(raw);
        if (payloadText is null)
        {
            return new RawQueryOutcome(null, raw);
        }

        try
        {
            using var document = JsonDocument.Parse(payloadText);
            return new RawQueryOutcome(Normalize(document.RootElement).Clone(), null);
        }
        catch (JsonException)
        {
            return new RawQueryOutcome(null, raw);
        }
    }

    private static T InvalidResponse<T>(string message) where T : ToolResult, new() =>
        ToolResult.Failure<T>("invalid_response", message);

    private static T InvalidCursor<T>(string? cursor, string message) where T : ToolResult, new() =>
        ToolResult.Failure<T>(
            "invalid_cursor",
            message,
            new Dictionary<string, string?> { ["cursor"] = cursor });

    private static T FromError<T>(string raw) where T : ToolResult, new()
    {
        var message = raw.Trim();
        if (message.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
        {
            message = message["Error:".Length..].Trim();
        }

        return ToolResult.Failure<T>(
            "server_error",
            message.Length == 0 ? "The MTA server returned an empty error response." : message);
    }

    private sealed record QueryOutcome<T>(T? Result, T? Failure) where T : ToolResult;

    private sealed record RawQueryOutcome(JsonElement? Payload, string? Raw);

    private sealed record ResourceActionPayload
    {
        [JsonPropertyName("found")] public bool? Found { get; init; }
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("beforeState")] public string? BeforeState { get; init; }
        [JsonPropertyName("afterState")] public string? AfterState { get; init; }
    }

}



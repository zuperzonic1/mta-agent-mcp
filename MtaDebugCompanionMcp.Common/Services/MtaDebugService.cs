using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MtaDebugCompanionMcp.Common.Clients;
using MtaDebugCompanionMcp.Common.Contracts;
using MtaDebugCompanionMcp.Common.Models;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// High-level Debug Companion operations. Structured queries are implemented as
/// server-side Lua executed through the existing <c>httpRun</c> export, so the
/// MCP does not need a second transport or changes to the debug resource.
/// </summary>
public sealed partial class MtaDebugService(MtaServerDebugClient client)
{
    private const string ResultPrefix = "Command results: ";
    private const string StringSuffix = " [string]";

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

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // ---------------------------------------------------------------- tools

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
            TrackerEventsLua(eventType),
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

    public async Task<string> GetServerStatus(CancellationToken cancellationToken = default) =>
        JsonSerializer.Serialize(
            await GetServerStatusAsync(cancellationToken),
            ToolResults.Json);

    public async Task<string> GetResourceInfo(
        string name,
        CancellationToken cancellationToken = default) =>
        JsonSerializer.Serialize(
            await GetResourceInfoAsync(name, cancellationToken),
            ToolResults.Json);

    public async Task<string> GetLogs(
        int lines = 100,
        CancellationToken cancellationToken = default)
    {
        var result = await GetLogsAsync(lines, null, cancellationToken);
        return result.Ok
            ? JsonSerializer.Serialize(result.Entries ?? [], ToolResults.Json)
            : JsonSerializer.Serialize(result, ToolResults.Json);
    }

    public Task<ResourceActionResult> StartResourceAsync(
        string? name,
        CancellationToken cancellationToken = default) =>
        ResourceActionAsync("start", name, cancellationToken);

    public Task<ResourceActionResult> RestartResourceAsync(
        string? name,
        CancellationToken cancellationToken = default) =>
        ResourceActionAsync("restart", name, cancellationToken);

    public Task<ResourceActionResult> StopResourceAsync(
        string? name,
        CancellationToken cancellationToken = default) =>
        ResourceActionAsync("stop", name, cancellationToken);

    // ------------------------------------------------------------ resource ops

    private async Task<ResourceActionResult> ResourceActionAsync(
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

        var outcome = await QueryPayloadAsync(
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

    public async Task<string> QueryJsonAsync(
        string lua,
        CancellationToken cancellationToken = default)
    {
        var outcome = await QueryPayloadAsync(lua, cancellationToken);
        if (outcome.Payload is { } payload)
        {
            return payload.GetRawText();
        }

        return outcome.Raw ?? "null";
    }

    private async Task<RawQueryOutcome> QueryPayloadAsync(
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

    private static bool IsError(string text)
    {
        var trimmed = text.TrimStart();
        return trimmed.StartsWith("Error:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Unauthorised", StringComparison.OrdinalIgnoreCase);
    }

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

    private static T InvalidResponse<T>(string message) where T : ToolResult, new() =>
        ToolResult.Failure<T>("invalid_response", message);

    private static T InvalidCursor<T>(string? cursor, string message) where T : ToolResult, new() =>
        ToolResult.Failure<T>(
            "invalid_cursor",
            message,
            new Dictionary<string, string?> { ["cursor"] = cursor });

    /// <summary>
    /// httpRun wraps a single return value as <c>Command results: &lt;value&gt; [string]</c>.
    /// Extract the value. Only the wrapper used by our own queries is removed;
    /// multiple return values are left untouched.
    /// </summary>
    private static string? ExtractRunPayload(string raw)
    {
        if (!raw.StartsWith(ResultPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var payload = raw[ResultPrefix.Length..];
        return payload.EndsWith(StringSuffix, StringComparison.Ordinal)
            ? payload[..^StringSuffix.Length]
            : payload;
    }

    private static string CleanRunOutput(string raw)
    {
        var payload = ExtractRunPayload(raw) ?? raw;

        var match = SingleResultPattern().Match(payload);
        if (match.Success)
        {
            payload = match.Groups["value"].Value;
        }

        return TryPrettyJson(payload) ?? payload;
    }

    private static string? TryPrettyJson(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length < 2 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            return JsonSerializer.Serialize(Normalize(document.RootElement), PrettyJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// MTA's toJSON always encodes its argument inside an outer array, so a
    /// table <c>{a=1}</c> becomes <c>[{"a":1}]</c> and an array of rows becomes
    /// <c>[[...]]</c>. Unwrap exactly one level so agents see the value itself.
    /// </summary>
    private static JsonElement Normalize(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 1)
        {
            return root[0];
        }

        return root;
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

    // ------------------------------------------------------------ Lua source

    private const string ServerStatusLua = """
        (function()
            local resources = getResources()
            local counts = { running = 0, loaded = 0, stopped = 0, failed = 0 }
            for _, resource in ipairs(resources) do
                local state = getResourceState(resource)
                counts[state] = (counts[state] or 0) + 1
            end

            return toJSON({
                serverName = getServerName(),
                uptimeSeconds = math.floor(getTickCount() / 1000),
                players = #getElementsByType("player"),
                maxPlayers = getMaxPlayers(),
                resources = {
                    total = #resources,
                    running = counts.running,
                    loaded = counts.loaded,
                    stopped = counts.stopped,
                    failed = counts.failed
                },
                ports = {
                    game = getServerPort(),
                    http = getServerHttpPort()
                },
                now = getRealTime().timestamp
            })
        end)()
        """;

    private static string ListResourcesLua(string? state)
    {
        var filter = string.IsNullOrWhiteSpace(state)
            ? "nil"
            : LuaQuote(state.Trim().ToLowerInvariant());

        return $$"""
            (function(filter)
                local resources = getResources()
                local counts = { running = 0, loaded = 0, stopped = 0, failed = 0 }
                local rows = {}

                for _, resource in ipairs(resources) do
                    local state = getResourceState(resource)
                    counts[state] = (counts[state] or 0) + 1

                    if not filter or filter == "" or filter == state then
                        rows[#rows + 1] = {
                            name = getResourceName(resource),
                            state = state,
                            type = getResourceInfo(resource, "type") or nil,
                            author = getResourceInfo(resource, "author") or nil,
                            version = getResourceInfo(resource, "version") or nil,
                            description = getResourceInfo(resource, "description") or nil
                        }
                    end
                end

                table.sort(rows, function(a, b) return a.name < b.name end)
                return toJSON({
                    count = #rows,
                    available = #resources,
                    states = counts,
                    resources = rows
                })
            end)({{filter}})
            """;
    }

    private static string GetResourceInfoLua(string name)
    {
        return $$"""
            (function(name)
                local resource = getResourceFromName(name)
                if not resource then
                    return toJSON({ found = false, name = name })
                end

                local state = getResourceState(resource)
                local info = {}
                for _, attribute in ipairs({ "name", "author", "description", "version", "type" }) do
                    local ok, value = pcall(getResourceInfo, resource, attribute)
                    info[attribute] = (ok and value) or nil
                end

                local lastStart = nil
                if type(getResourceLastStartTime) == "function" then
                    local ok, value = pcall(getResourceLastStartTime, resource)
                    if ok then lastStart = value end
                end

                local lastStop = nil
                if type(getResourceLastStopTime) == "function" then
                    local ok, value = pcall(getResourceLastStopTime, resource)
                    if ok then lastStop = value end
                end

                local failure = nil
                if state == "failed" and type(getResourceLoadFailureReason) == "function" then
                    local ok, value = pcall(getResourceLoadFailureReason, resource)
                    if ok then failure = value end
                end

                return toJSON({
                    found = true,
                    name = getResourceName(resource),
                    state = state,
                    info = info,
                    lastStartTime = lastStart,
                    lastStopTime = lastStop,
                    loadFailureReason = failure
                })
            end)({{LuaQuote(name)}})
            """;
    }

    private const string ListPlayersLua = """
        (function()
            local function safe(fn, ...)
                if type(fn) ~= "function" then return nil end
                local ok, value = pcall(fn, ...)
                if not ok then return nil end
                return value
            end

            local function vec(fn, element)
                local ok, x, y, z = pcall(fn, element)
                if not ok then return nil end
                return { x = x, y = y, z = z }
            end

            local function speedKmh(element)
                local ok, vx, vy, vz = pcall(getElementVelocity, element)
                if not ok then return 0 end
                return math.floor(math.sqrt(vx * vx + vy * vy + vz * vz) * 1800 + 0.5) / 10
            end

            local rows = {}
            for _, player in ipairs(getElementsByType("player")) do
                local account = safe(getPlayerAccount, player)
                local team = safe(getPlayerTeam, player)
                local vehicle = safe(getPedOccupiedVehicle, player)

                rows[#rows + 1] = {
                    name = getPlayerName(player),
                    account = account and safe(getAccountName, account) or nil,
                    guest = account and safe(isGuestAccount, account) or nil,
                    ping = safe(getPlayerPing, player),
                    health = safe(getElementHealth, player),
                    armor = safe(getPedArmor, player),
                    team = team and safe(getTeamName, team) or nil,
                    vehicle = vehicle and safe(getVehicleName, vehicle) or nil,
                    dimension = safe(getElementDimension, player),
                    interior = safe(getElementInterior, player),
                    money = safe(getPlayerMoney, player),
                    wanted = safe(getPlayerWantedLevel, player),
                    position = vec(getElementPosition, player),
                    speedKmh = speedKmh(player)
                }
            end

            table.sort(rows, function(a, b) return a.name < b.name end)
            return toJSON({ count = #rows, players = rows })
        end)()
        """;

    private static string GetPlayerInfoLua(string player)
    {
        return $$"""
            (function(query)
                local function safe(fn, ...)
                    if type(fn) ~= "function" then return nil end
                    local ok, value = pcall(fn, ...)
                    if not ok then return nil end
                    return value
                end

                local function vec(fn, element)
                    local ok, x, y, z = pcall(fn, element)
                    if not ok then return nil end
                    return { x = x, y = y, z = z }
                end

                local function speedKmh(element)
                    local ok, vx, vy, vz = pcall(getElementVelocity, element)
                    if not ok then return 0 end
                    return math.floor(math.sqrt(vx * vx + vy * vy + vz * vz) * 1800 + 0.5) / 10
                end

                local function describe(value)
                    if isElement(value) then
                        local elementType = getElementType(value)
                        local name = tostring(value)
                        if elementType == "player" then
                            name = safe(getPlayerName, value) or name
                        elseif elementType == "vehicle" then
                            name = safe(getVehicleName, value) or name
                        elseif elementType == "team" then
                            name = safe(getTeamName, value) or name
                        elseif elementType == "account" then
                            name = safe(getAccountName, value) or name
                        end
                        return { element = elementType, name = name }
                    end
                    return value
                end

                local players = getElementsByType("player")
                local needle = string.lower(tostring(query))
                local target = nil

                for _, candidate in ipairs(players) do
                    if getPlayerName(candidate) == query then
                        target = candidate
                        break
                    end
                end

                if not target then
                    for _, candidate in ipairs(players) do
                        local candidateAccount = safe(getPlayerAccount, candidate)
                        if candidateAccount and safe(getAccountName, candidateAccount) == query then
                            target = candidate
                            break
                        end
                    end
                end

                if not target then
                    for _, candidate in ipairs(players) do
                        if string.find(string.lower(getPlayerName(candidate)), needle, 1, true) then
                            target = candidate
                            break
                        end
                    end
                end

                if not target then
                    local names = {}
                    for _, candidate in ipairs(players) do
                        names[#names + 1] = getPlayerName(candidate)
                    end
                    return toJSON({
                        found = false,
                        query = query,
                        onlineCount = #players,
                        online = names
                    })
                end

                local account = safe(getPlayerAccount, target)
                local team = safe(getPlayerTeam, target)
                local vehicle = safe(getPedOccupiedVehicle, target)

                local animation = nil
                local animOk, animBlock, animName, animTime = pcall(getPedAnimation, target)
                if animOk and animBlock then
                    animation = { block = animBlock, name = animName, time = animTime }
                end

                local vehicleData = nil
                if vehicle then
                    vehicleData = {
                        name = safe(getVehicleName, vehicle),
                        model = safe(getElementModel, vehicle),
                        type = safe(getVehicleType, vehicle),
                        health = safe(getElementHealth, vehicle),
                        seat = safe(getPedOccupiedVehicleSeat, target),
                        plate = safe(getVehiclePlateText, vehicle),
                        engine = safe(getVehicleEngineState, vehicle),
                        locked = safe(getVehicleLocked, vehicle),
                        position = vec(getElementPosition, vehicle),
                        rotation = vec(getElementRotation, vehicle),
                        speedKmh = speedKmh(vehicle)
                    }
                end

                local clientTelemetry = nil
                local clientReported = false
                local tracker = getResourceFromName("dev_tracker")
                if tracker and getResourceState(tracker) == "running" then
                    local ok, raw = pcall(function() return exports.dev_tracker:snapshotJson() end)
                    if ok and type(raw) == "string" then
                        local parsed, snapshot = pcall(fromJSON, raw)
                        if parsed and type(snapshot) == "table" and #snapshot == 1 and type(snapshot[1]) == "table" then
                            snapshot = snapshot[1]
                        end
                        if parsed and type(snapshot) == "table" and type(snapshot.players) == "table" then
                            for _, sample in ipairs(snapshot.players) do
                                if sample.name == getPlayerName(target) then
                                    clientTelemetry = sample.client
                                    clientReported = sample.clientReported == true
                                    break
                                end
                            end
                        end
                    end
                end

                return toJSON({
                    found = true,
                    name = getPlayerName(target),
                    account = account and safe(getAccountName, account) or nil,
                    guest = account and safe(isGuestAccount, account) or nil,
                    serial = safe(getPlayerSerial, target),
                    ip = safe(getPlayerIP, target),
                    version = safe(getPlayerVersion, target),
                    ping = safe(getPlayerPing, target),
                    health = safe(getElementHealth, target),
                    armor = safe(getPedArmor, target),
                    money = safe(getPlayerMoney, target),
                    wanted = safe(getPlayerWantedLevel, target),
                    skin = safe(getElementModel, target),
                    team = team and safe(getTeamName, team) or nil,
                    dimension = safe(getElementDimension, target),
                    interior = safe(getElementInterior, target),
                    frozen = safe(isElementFrozen, target),
                    alpha = safe(getElementAlpha, target),
                    position = vec(getElementPosition, target),
                    rotation = vec(getElementRotation, target),
                    velocity = vec(getElementVelocity, target),
                    speedKmh = speedKmh(target),
                    moveState = safe(getPedMoveState, target),
                    onGround = safe(isPedOnGround, target),
                    weapon = safe(getPedWeapon, target),
                    ammo = safe(getPedTotalAmmo, target),
                    clip = safe(getPedAmmoInClip, target),
                    target = describe(safe(getPedTarget, target)),
                    animation = animation,
                    vehicle = vehicleData,
                    clientReported = clientReported,
                    client = clientTelemetry
                })
            end)({{LuaQuote(player)}})
            """;
    }

    private const string TrackerSnapshotLua = """
        (function()
            local tracker = getResourceFromName("dev_tracker")
            if not tracker then
                return toJSON({ available = false, reason = "resource 'dev_tracker' is not installed on this server" })
            end

            local state = getResourceState(tracker)
            if state ~= "running" then
                return toJSON({ available = false, reason = "resource 'dev_tracker' is not running", state = state })
            end

            local ok, raw = pcall(function() return exports.dev_tracker:snapshotJson() end)
            if not ok or type(raw) ~= "string" then
                return toJSON({ available = false, reason = "snapshotJson() failed", error = tostring(raw) })
            end

            local parsed, snapshot = pcall(fromJSON, raw)
            if not parsed or type(snapshot) ~= "table" then
                return toJSON({ available = false, reason = "snapshotJson() returned invalid JSON" })
            end

            if #snapshot == 1 and type(snapshot[1]) == "table" then
                snapshot = snapshot[1]
            end

            return toJSON({
                available = true,
                now = snapshot.now,
                players = snapshot.players or {},
                events = snapshot.events or {}
            })
        end)()
        """;

    private static string TrackerHistoryLua(int samples)
    {
        return $$"""
            (function(limit)
                local tracker = getResourceFromName("dev_tracker")
                if not tracker then
                    return toJSON({ available = false, reason = "resource 'dev_tracker' is not installed on this server" })
                end

                local state = getResourceState(tracker)
                if state ~= "running" then
                    return toJSON({ available = false, reason = "resource 'dev_tracker' is not running", state = state })
                end

                local ok, raw = pcall(function() return exports.dev_tracker:historyJson(limit) end)
                if not ok or type(raw) ~= "string" then
                    return toJSON({ available = false, reason = "historyJson() failed", error = tostring(raw) })
                end

                local parsed, snapshot = pcall(fromJSON, raw)
                if not parsed or type(snapshot) ~= "table" then
                    return toJSON({ available = false, reason = "historyJson() returned invalid JSON" })
                end

                if #snapshot == 1 and type(snapshot[1]) == "table" then
                    snapshot = snapshot[1]
                end

                local history = snapshot.samples or {}
                return toJSON({
                    available = true,
                    now = snapshot.now,
                    sampleCount = #history,
                    samples = history
                })
            end)({{samples}})
            """;
    }

    private static string TrackerEventsLua(string? eventType)
    {
        var filter = string.IsNullOrWhiteSpace(eventType) ? "nil" : LuaQuote(eventType.Trim());

        return $$"""
            (function(filter)
                local tracker = getResourceFromName("dev_tracker")
                if not tracker then
                    return toJSON({ available = false, reason = "resource 'dev_tracker' is not installed on this server" })
                end

                local state = getResourceState(tracker)
                if state ~= "running" then
                    return toJSON({ available = false, reason = "resource 'dev_tracker' is not running", state = state })
                end

                local ok, raw = pcall(function() return exports.dev_tracker:historyJson(1) end)
                if not ok or type(raw) ~= "string" then
                    return toJSON({ available = false, reason = "historyJson() failed", error = tostring(raw) })
                end

                local parsed, snapshot = pcall(fromJSON, raw)
                if not parsed or type(snapshot) ~= "table" then
                    return toJSON({ available = false, reason = "historyJson() returned invalid JSON" })
                end

                if #snapshot == 1 and type(snapshot[1]) == "table" then
                    snapshot = snapshot[1]
                end

                local events = snapshot.events or {}
                local matches = {}
                for _, event in ipairs(events) do
                    if not filter or filter == "" or event.event == filter then
                        matches[#matches + 1] = event
                    end
                end

                return toJSON({
                    available = true,
                    totalEvents = #events,
                    matched = #matches,
                    events = matches
                })
            end)({{filter}})
            """;
    }

    private static string ResourceActionLua(string functionName, string name)
    {
        return $$"""
            (function(name)
                local resource = getResourceFromName(name)
                if not resource then
                    return toJSON({ found = false, name = name })
                end

                local beforeState = getResourceState(resource)
                {{functionName}}(resource)
                local afterState = getResourceState(resource)
                return toJSON({
                    found = true,
                    name = name,
                    beforeState = beforeState,
                    afterState = afterState
                })
            end)({{LuaQuote(name)}})
            """;
    }

    public static string LuaQuote(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\0':
                    break;
                default:
                    builder.Append(character);
                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    [GeneratedRegex(@"^(?<value>.*) \[(?<type>string|number|boolean|nil|table|userdata|function|thread|element:[a-z]+)\]$", RegexOptions.Singleline)]
    private static partial Regex SingleResultPattern();
}

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using MtaDebugCompanionMcp.Common.Clients;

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

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // ---------------------------------------------------------------- tools

    public async Task<string> RunCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "Error: code is required.";
        }

        var raw = await client.RunCode(code);
        return CleanRunOutput(raw);
    }

    public Task<string> GetServerStatus() =>
        QueryJsonAsync(ServerStatusLua);

    public Task<string> ListResources(string? state = null) =>
        QueryJsonAsync(ListResourcesLua(state));

    public Task<string> GetResourceInfo(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Task.FromResult("Error: resource name is required.");
        }

        return QueryJsonAsync(GetResourceInfoLua(name.Trim()));
    }

    public Task<string> ListPlayers() =>
        QueryJsonAsync(ListPlayersLua);

    public Task<string> GetPlayerInfo(string? player)
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return Task.FromResult("Error: player name is required.");
        }

        return QueryJsonAsync(GetPlayerInfoLua(player.Trim()));
    }

    public Task<string> GetTrackerSnapshot() =>
        QueryJsonAsync(TrackerSnapshotLua);

    public Task<string> GetTrackerHistory(int samples = 20) =>
        QueryJsonAsync(TrackerHistoryLua(Math.Clamp(samples, 1, 900)));

    public Task<string> GetTrackerEvents(int count = 50, string? eventType = null) =>
        QueryJsonAsync(TrackerEventsLua(Math.Clamp(count, 1, 500), eventType));

    public async Task<string> GetLogs(int lines = 100, CancellationToken cancellationToken = default)
    {
        var raw = await client.GetLogs(cancellationToken);
        if (IsError(raw))
        {
            return raw;
        }

        return TailJsonArray(raw, Math.Clamp(lines, 1, 100));
    }

    public Task<string> StartResource(string? name) => ResourceActionAsync("start", name);

    public Task<string> RestartResource(string? name) => ResourceActionAsync("restart", name);

    public Task<string> StopResource(string? name) => ResourceActionAsync("stop", name);

    // ------------------------------------------------------------ resource ops

    private async Task<string> ResourceActionAsync(string action, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Error: resource name is required.";
        }

        name = name.Trim();
        var function = action switch
        {
            "start" => "startResource",
            "restart" => "restartResource",
            "stop" => "stopResource",
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown resource action.")
        };

        var json = await QueryPayloadAsync(ResourceActionLua(function, name));
        return FormatResourceAction(action, name, json);
    }

    private static string FormatResourceAction(string action, string name, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = Normalize(document.RootElement);

            if (root.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.String &&
                error.GetString() == "resource_not_found")
            {
                return $"Resource '{name}' was not found. Use ListResources to see installed resources.";
            }

            var before = GetString(root, "before") ?? "unknown";
            var after = GetString(root, "after") ?? "unknown";

            return action switch
            {
                "start" when after == "running" =>
                    before == "running"
                        ? $"Resource '{name}' is already running."
                        : $"Started resource '{name}' ({before} -> {after}).",
                "restart" when after == "running" =>
                    $"Restarted resource '{name}' ({before} -> {after}).",
                "stop" when after != "running" =>
                    $"Stopped resource '{name}' ({before} -> {after}).",
                "start" =>
                    $"Failed to start resource '{name}' ({before} -> {after}). Check GetLogs for script errors.",
                "restart" =>
                    $"Failed to restart resource '{name}' ({before} -> {after}). Check GetLogs for script errors.",
                _ =>
                    $"Failed to stop resource '{name}' ({before} -> {after}). Check GetLogs for script errors."
            };
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // ------------------------------------------------------------- execution

    public async Task<string> QueryJsonAsync(string lua, CancellationToken cancellationToken = default)
    {
        var raw = await client.RunCode(lua, cancellationToken);
        if (IsError(raw))
        {
            return raw;
        }

        var payload = ExtractRunPayload(raw);
        if (payload is null)
        {
            return raw;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            return JsonSerializer.Serialize(Normalize(document.RootElement), PrettyJson);
        }
        catch (JsonException)
        {
            // Keep the original text (for example a Lua error or an older
            // debug resource that returns a different shape).
            return raw;
        }
    }

    private async Task<string> QueryPayloadAsync(string lua)
    {
        var raw = await client.RunCode(lua);
        if (IsError(raw))
        {
            return raw;
        }

        return ExtractRunPayload(raw) ?? raw;
    }

    private static bool IsError(string text)
    {
        var trimmed = text.TrimStart();
        return trimmed.StartsWith("Error:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Unauthorised", StringComparison.OrdinalIgnoreCase);
    }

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

    private static string TailJsonArray(string json, int lines)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return "[]";
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = Normalize(document.RootElement);
            if (root.ValueKind != JsonValueKind.Array)
            {
                return json;
            }

            var total = root.GetArrayLength();
            var take = Math.Min(lines, total);
            var start = total - take;

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartArray();
                for (var i = start; i < total; i++)
                {
                    root[i].WriteTo(writer);
                }

                writer.WriteEndArray();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException)
        {
            return json;
        }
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

    private static string TrackerEventsLua(int count, string? eventType)
    {
        var filter = string.IsNullOrWhiteSpace(eventType) ? "nil" : LuaQuote(eventType.Trim());

        return $$"""
            (function(count, filter)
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

                local start = #matches - count + 1
                if start < 1 then start = 1 end
                local rows = {}
                for i = start, #matches do
                    rows[#rows + 1] = matches[i]
                end

                return toJSON({
                    available = true,
                    totalEvents = #events,
                    matched = #matches,
                    count = #rows,
                    events = rows
                })
            end)({{count}}, {{filter}})
            """;
    }

    private static string ResourceActionLua(string functionName, string name)
    {
        return $$"""
            (function(name)
                local resource = getResourceFromName(name)
                if not resource then
                    return toJSON({ ok = false, error = "resource_not_found", name = name })
                end

                local before = getResourceState(resource)
                local ok = {{functionName}}(resource)
                local after = getResourceState(resource)
                return toJSON({ ok = ok, name = name, before = before, after = after })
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

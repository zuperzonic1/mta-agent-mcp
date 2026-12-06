using System.Globalization;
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
public sealed partial class MtaDebugService(MtaServerDebugClient client, ServerLogReader serverLog)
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

    public async Task<string> RunCode(string? code, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "Error: code is required.";
        }

        var raw = await client.RunCode(code, cancellationToken);
        return CleanRunOutput(raw);
    }

    public Task<string> GetServerStatus(CancellationToken cancellationToken = default) =>
        QueryJsonAsync(ServerStatusLua, cancellationToken);

    public Task<string> ListResources(string? state = null, CancellationToken cancellationToken = default) =>
        QueryJsonAsync(ListResourcesLua(state), cancellationToken);

    public Task<string> GetResourceInfo(string? name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Task.FromResult("Error: resource name is required.");
        }

        return QueryJsonAsync(GetResourceInfoLua(name.Trim()), cancellationToken);
    }

    public Task<string> ListPlayers(CancellationToken cancellationToken = default) =>
        QueryJsonAsync(ListPlayersLua, cancellationToken);

    public Task<string> GetPlayerInfo(string? player, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return Task.FromResult("Error: player name is required.");
        }

        return QueryJsonAsync(GetPlayerInfoLua(player.Trim()), cancellationToken);
    }

    public Task<string> GetTrackerSnapshot(CancellationToken cancellationToken = default) =>
        QueryJsonAsync(TrackerSnapshotLua, cancellationToken);

    public Task<string> GetTrackerHistory(int samples = 20, CancellationToken cancellationToken = default) =>
        QueryJsonAsync(TrackerHistoryLua(Math.Clamp(samples, 1, 900)), cancellationToken);

    public Task<string> GetTrackerEvents(int count = 50, string? eventType = null, CancellationToken cancellationToken = default) =>
        QueryJsonAsync(TrackerEventsLua(Math.Clamp(count, 1, 500), eventType), cancellationToken);

    public Task<string> GetServerMetrics(CancellationToken cancellationToken = default) =>
        QueryJsonAsync(ServerMetricsLua, cancellationToken);

    public Task<string> GetElementTree(
        string? root = null,
        int depth = 3,
        int limit = 100,
        int offset = 0,
        string? type = null,
        CancellationToken cancellationToken = default)
    {
        return QueryJsonAsync(
            ElementTreeLua(root, Math.Clamp(depth, 1, 10), Math.Clamp(limit, 1, 500), Math.Max(offset, 0), type),
            cancellationToken);
    }

    public Task<string> GetNearbyElements(
        string? player = null,
        double? x = null,
        double? y = null,
        double? z = null,
        double radius = 50,
        string? type = null,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(player) && (x is null || y is null || z is null))
        {
            return Task.FromResult("Error: provide player, or x, y and z coordinates.");
        }

        return QueryJsonAsync(
            NearbyElementsLua(player, x, y, z, Math.Clamp(radius, 1, 500), Math.Clamp(limit, 1, 500), type),
            cancellationToken);
    }

    public Task<string> GetElementData(
        string? element,
        string? key = null,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(element))
        {
            return Task.FromResult("Error: element is required (element ID, player name, resource name or 'root').");
        }

        return QueryJsonAsync(
            ElementDataLua(element.Trim(), key, Math.Clamp(limit, 1, 500), Math.Max(offset, 0)),
            cancellationToken);
    }

    public Task<string> GetRecentChat(int count = 50, CancellationToken cancellationToken = default) =>
        QueryJsonAsync(TrackerEventsLua(Math.Clamp(count, 1, 200), "chat"), cancellationToken);

    public async Task<string> GetCommandOutput(
        string? command = null,
        int lines = 100,
        CancellationToken cancellationToken = default)
    {
        lines = Math.Clamp(lines, 1, 200);
        var matches = new List<string>();

        var debugRaw = await client.GetLogs(cancellationToken);
        if (!IsError(debugRaw))
        {
            matches.AddRange(ExtractLogLines(debugRaw));
        }

        var serverTail = serverLog.ReadTail(500);
        if (!string.IsNullOrWhiteSpace(serverTail) &&
            !serverTail.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) &&
            !serverTail.StartsWith("(server.log", StringComparison.OrdinalIgnoreCase))
        {
            matches.AddRange(serverTail.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        var filtered = string.IsNullOrWhiteSpace(command)
            ? matches
            : matches.Where(line => line.Contains(command.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        var distinct = filtered.Distinct(StringComparer.Ordinal).ToList();
        var tail = distinct.Skip(Math.Max(0, distinct.Count - lines)).ToList();

        return JsonSerializer.Serialize(new
        {
            available = tail.Count > 0,
            command = string.IsNullOrWhiteSpace(command) ? null : command.Trim(),
            warnings = tail.Count == 0
                ? new[] { "No matching debugCompanion or server log lines were found. Configure serverLogPath or run the command first." }
                : Array.Empty<string>(),
            totalMatches = distinct.Count,
            count = tail.Count,
            lines = tail,
        }, PrettyJson);
    }

    public async Task<string> GetLogs(int lines = 100, CancellationToken cancellationToken = default)
    {
        var raw = await client.GetLogs(cancellationToken);
        if (IsError(raw))
        {
            return raw;
        }

        return TailJsonArray(raw, Math.Clamp(lines, 1, 100));
    }

    public Task<string> StartResource(string? name, CancellationToken cancellationToken = default) =>
        ResourceActionAsync("start", name, cancellationToken);

    public Task<string> RestartResource(string? name, CancellationToken cancellationToken = default) =>
        ResourceActionAsync("restart", name, cancellationToken);

    public Task<string> StopResource(string? name, CancellationToken cancellationToken = default) =>
        ResourceActionAsync("stop", name, cancellationToken);

    // ------------------------------------------------------------ resource ops

    private async Task<string> ResourceActionAsync(string action, string? name, CancellationToken cancellationToken)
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

        var json = await QueryPayloadAsync(ResourceActionLua(function, name), cancellationToken);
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

    public async Task<string> QueryJsonAsync(string lua, CancellationToken cancellationToken)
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

    private async Task<string> QueryPayloadAsync(string lua, CancellationToken cancellationToken)
    {
        var raw = await client.RunCode(lua, cancellationToken);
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

    /// <summary>Flattens the debugCompanion log JSON into plain lines.</summary>
    private static IEnumerable<string> ExtractLogLines(string raw)
    {
        var lines = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = Normalize(document.RootElement);
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    var line = DescribeLogItem(item);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        lines.Add(line);
                    }
                }
            }
            else
            {
                var line = DescribeLogItem(root);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    lines.Add(line);
                }
            }
        }
        catch (JsonException)
        {
            lines.AddRange(raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        return lines;
    }

    private static string? DescribeLogItem(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.String)
        {
            return item.GetString();
        }

        if (item.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in new[] { "message", "text", "line", "output" })
            {
                if (item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString();
                }
            }
        }

        return item.GetRawText();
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

    private const string ServerMetricsLua = """
        (function()
            local function safe(name, ...)
                local fn = _G[name]
                if type(fn) ~= "function" then return nil end
                local ok, value = pcall(fn, ...)
                if not ok then return nil end
                return value
            end

            local function sanitize(value, depth)
                depth = depth or 0
                if depth > 3 then return tostring(value) end
                local kind = type(value)
                if kind == "nil" or kind == "boolean" or kind == "number" or kind == "string" then
                    return value
                end
                if isElement(value) then
                    return { element = getElementType(value), id = getElementID(value) }
                end
                if kind ~= "table" then
                    return tostring(value)
                end

                local result = {}
                local count = 0
                for key, item in pairs(value) do
                    count = count + 1
                    if count > 100 then
                        result.__truncated = true
                        break
                    end
                    result[tostring(key)] = sanitize(item, depth + 1)
                end
                return result
            end

            local players = #getElementsByType("player")
            local vehicles = #getElementsByType("vehicle")
            local peds = #getElementsByType("ped")
            local objects = #getElementsByType("object")
            local pickups = #getElementsByType("pickup")
            local markers = #getElementsByType("marker")
            local blips = #getElementsByType("blip")
            local resources = getResources()
            local running = 0
            for _, resource in ipairs(resources) do
                if getResourceState(resource) == "running" then
                    running = running + 1
                end
            end

            local memoryKb = collectgarbage("count")
            local network = safe("getNetworkStats")
            local performance = safe("getPerformanceStats")

            return toJSON({
                serverName = getServerName(),
                fps = safe("getServerFPS"),
                uptimeSeconds = math.floor(getTickCount() / 1000),
                memory = {
                    luaKb = math.floor(memoryKb),
                    luaMb = math.floor(memoryKb / 1024 * 100) / 100,
                    serverBytes = safe("getServerMemoryUsage")
                },
                players = {
                    current = players,
                    max = getMaxPlayers()
                },
                entities = {
                    players = players,
                    vehicles = vehicles,
                    peds = peds,
                    objects = objects,
                    pickups = pickups,
                    markers = markers,
                    blips = blips
                },
                resources = {
                    total = #resources,
                    running = running
                },
                network = sanitize(network),
                networkAvailable = network ~= nil,
                performance = sanitize(performance),
                performanceAvailable = performance ~= nil,
                ports = {
                    game = getServerPort(),
                    http = getServerHttpPort()
                },
                now = getRealTime().timestamp
            })
        end)()
        """;

    private static string ElementTreeLua(string? root, int depth, int limit, int offset, string? type)
    {
        var rootRef = string.IsNullOrWhiteSpace(root) ? "nil" : LuaQuote(root.Trim());
        var typeFilter = string.IsNullOrWhiteSpace(type) ? "nil" : LuaQuote(type.Trim().ToLowerInvariant());

        return $$"""
            (function(rootRef, maxDepth, limit, offset, typeFilter)
                local function elementId(element)
                    local ok, id = pcall(getElementID, element)
                    if ok and id then return tostring(id) end
                    return nil
                end

                local function label(element)
                    local kind = getElementType(element)
                    if kind == "player" then return getPlayerName(element) end
                    if kind == "resource" then return getResourceName(element) end
                    local id = elementId(element)
                    if id then return id end
                    return tostring(element)
                end

                local function resolve(ref)
                    if not ref or ref == "" or ref == "root" then return getRootElement() end
                    local numeric = tonumber(ref)
                    if numeric then
                        local ok, element = pcall(getElementByID, tostring(ref))
                        if ok and element then return element end
                    end
                    local player = getPlayerFromName(ref)
                    if player then return player end
                    local resource = getResourceFromName(ref)
                    if resource and type(getResourceRootElement) == "function" then
                        local ok, element = pcall(getResourceRootElement, resource)
                        if ok and element then return element end
                    end
                    return nil
                end

                local startElement = resolve(rootRef)
                if not startElement then
                    return toJSON({
                        found = false,
                        root = rootRef,
                        hint = "Use root, an element ID, a player name or a resource name."
                    })
                end

                if typeFilter and typeFilter ~= "" then
                    typeFilter = string.lower(typeFilter)
                end

                local rows = {}
                local scanned = 0
                local matched = 0
                local maxScan = 10000

                local function walk(element, level)
                    if scanned >= maxScan then return end
                    scanned = scanned + 1
                    local kind = getElementType(element)
                    if not typeFilter or typeFilter == "" or kind == typeFilter then
                        matched = matched + 1
                        if matched > offset and #rows < limit then
                            rows[#rows + 1] = {
                                id = elementId(element),
                                type = kind,
                                name = label(element),
                                depth = level
                            }
                        end
                    end

                    if level < maxDepth then
                        local children = getElementChildren(element)
                        for _, child in ipairs(children) do
                            walk(child, level + 1)
                        end
                    end
                end

                walk(startElement, 0)

                return toJSON({
                    found = true,
                    root = { id = elementId(startElement), type = getElementType(startElement), name = label(startElement) },
                    depth = maxDepth,
                    offset = offset,
                    limit = limit,
                    scanned = scanned,
                    matched = matched,
                    count = #rows,
                    hasMore = matched > offset + #rows,
                    nextOffset = offset + #rows,
                    truncated = scanned >= maxScan,
                    elements = rows
                })
            end)({{rootRef}}, {{depth}}, {{limit}}, {{offset}}, {{typeFilter}})
            """;
    }

    private static string NearbyElementsLua(
        string? player,
        double? x,
        double? y,
        double? z,
        double radius,
        int limit,
        string? type)
    {
        var playerRef = string.IsNullOrWhiteSpace(player) ? "nil" : LuaQuote(player.Trim());
        var typeFilter = string.IsNullOrWhiteSpace(type) ? "nil" : LuaQuote(type.Trim().ToLowerInvariant());

        return $$"""
            (function(playerRef, px, py, pz, radius, limit, typeFilter)
                local function elementId(element)
                    local ok, id = pcall(getElementID, element)
                    if ok and id then return tostring(id) end
                    return nil
                end

                local function label(element)
                    local kind = getElementType(element)
                    if kind == "player" then return getPlayerName(element) end
                    if kind == "resource" then return getResourceName(element) end
                    local id = elementId(element)
                    if id then return id end
                    return tostring(element)
                end

                local source = nil
                if playerRef and playerRef ~= "" then
                    source = getPlayerFromName(playerRef)
                    if not source then
                        local needle = string.lower(playerRef)
                        for _, candidate in ipairs(getElementsByType("player")) do
                            if string.find(string.lower(getPlayerName(candidate)), needle, 1, true) then
                                source = candidate
                                break
                            end
                        end
                    end
                    if not source then
                        return toJSON({ found = false, reason = "player not found", player = playerRef })
                    end
                    local ok, sx, sy, sz = pcall(getElementPosition, source)
                    if not ok then
                        return toJSON({ found = false, reason = "player position is unavailable", player = playerRef })
                    end
                    px, py, pz = sx, sy, sz
                end

                if not px or not py or not pz then
                    return toJSON({ found = false, reason = "x, y and z are required when no player is supplied" })
                end

                local dimension = source and getElementDimension(source) or 0
                if typeFilter and typeFilter ~= "" then
                    typeFilter = string.lower(typeFilter)
                end

                local candidates = nil
                if typeFilter and typeFilter ~= "" then
                    candidates = getElementsByType(typeFilter)
                else
                    local gather = _G.getElements
                    if type(gather) == "function" then
                        local ok, result = pcall(gather)
                        if ok then
                            candidates = result
                        end
                    end
                    if type(candidates) ~= "table" then
                        candidates = {}
                        for _, kind in ipairs({ "player", "vehicle", "ped", "object", "pickup", "marker", "blip", "resource" }) do
                            for _, element in ipairs(getElementsByType(kind)) do
                                candidates[#candidates + 1] = element
                            end
                        end
                    end
                end

                local rows = {}
                for _, element in ipairs(candidates) do
                    local ok, ex, ey, ez = pcall(getElementPosition, element)
                    if ok and ex and ey and ez and getElementDimension(element) == dimension then
                        local dx, dy, dz = ex - px, ey - py, ez - pz
                        local distance = math.sqrt(dx * dx + dy * dy + dz * dz)
                        if distance <= radius then
                            rows[#rows + 1] = {
                                id = elementId(element),
                                type = getElementType(element),
                                name = label(element),
                                distance = math.floor(distance * 10 + 0.5) / 10,
                                position = { x = ex, y = ey, z = ez }
                            }
                        end
                    end
                end

                table.sort(rows, function(a, b) return a.distance < b.distance end)
                local result = {}
                for index = 1, math.min(#rows, limit) do
                    result[#result + 1] = rows[index]
                end

                return toJSON({
                    found = true,
                    source = {
                        player = source and getPlayerName(source) or nil,
                        position = { x = px, y = py, z = pz },
                        dimension = dimension,
                        radius = radius
                    },
                    totalMatched = #rows,
                    count = #result,
                    elements = result
                })
            end)({{playerRef}}, {{LuaNumber(x)}}, {{LuaNumber(y)}}, {{LuaNumber(z)}}, {{LuaNumber(radius)}}, {{limit}}, {{typeFilter}})
            """;
    }

    private static string ElementDataLua(string elementRef, string? key, int limit, int offset)
    {
        var keyRef = string.IsNullOrWhiteSpace(key) ? "nil" : LuaQuote(key.Trim());

        return $$"""
            (function(ref, key, limit, offset)
                local function elementId(element)
                    local ok, id = pcall(getElementID, element)
                    if ok and id then return tostring(id) end
                    return nil
                end

                local function label(element)
                    local kind = getElementType(element)
                    if kind == "player" then return getPlayerName(element) end
                    if kind == "resource" then return getResourceName(element) end
                    local id = elementId(element)
                    if id then return id end
                    return tostring(element)
                end

                local function resolve(value)
                    if not value or value == "" or value == "root" then return getRootElement() end
                    local numeric = tonumber(value)
                    if numeric then
                        local ok, element = pcall(getElementByID, tostring(value))
                        if ok and element then return element end
                    end
                    local player = getPlayerFromName(value)
                    if player then return player end
                    local resource = getResourceFromName(value)
                    if resource and type(getResourceRootElement) == "function" then
                        local ok, element = pcall(getResourceRootElement, resource)
                        if ok and element then return element end
                    end
                    return nil
                end

                local function encode(value)
                    local kind = type(value)
                    if kind == "nil" then return nil end
                    if kind == "string" or kind == "number" or kind == "boolean" then return value end
                    if isElement(value) then
                        return { type = getElementType(value), id = elementId(value), name = label(value) }
                    end
                    if kind == "table" then
                        local ok, json = pcall(toJSON, value)
                        if ok then return { type = "table", json = json } end
                        return tostring(value)
                    end
                    return tostring(value)
                end

                local element = resolve(ref)
                if not element then
                    return toJSON({ found = false, element = ref })
                end

                local rows = {}
                if key and key ~= "" then
                    local exists = true
                    if type(hasElementData) == "function" then
                        local ok, has = pcall(hasElementData, element, key)
                        exists = ok and has == true
                    end
                    local ok, value = pcall(getElementData, element, key)
                    if exists and ok then
                        rows[1] = { key = key, value = encode(value) }
                    end
                else
                    local ok, data = pcall(getAllElementData, element)
                    if ok and type(data) == "table" then
                        for dataKey, value in pairs(data) do
                            rows[#rows + 1] = { key = tostring(dataKey), value = encode(value) }
                        end
                    end
                end

                table.sort(rows, function(a, b) return a.key < b.key end)
                local total = #rows
                local result = {}
                for index = offset + 1, math.min(total, offset + limit) do
                    result[#result + 1] = rows[index]
                end

                return toJSON({
                    found = true,
                    element = { id = elementId(element), type = getElementType(element), name = label(element) },
                    key = key and key ~= "" and key or nil,
                    total = total,
                    count = #result,
                    offset = offset,
                    limit = limit,
                    hasMore = offset + #result < total,
                    nextOffset = offset + #result,
                    data = result
                })
            end)({{LuaQuote(elementRef)}}, {{keyRef}}, {{limit}}, {{offset}})
            """;
    }

    private static string LuaNumber(double? value) =>
        value is null || double.IsNaN(value.Value) || double.IsInfinity(value.Value)
            ? "nil"
            : value.Value.ToString("0.######", CultureInfo.InvariantCulture);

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
                    -- MTA returns false for missing optional metadata (for
                    -- example an author/version that is not in meta.xml).
                    -- Keep only real string values so ResourceMetadata binds.
                    info[attribute] = (ok and type(value) == "string") and value or nil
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
                    info = next(info) and info or nil,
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



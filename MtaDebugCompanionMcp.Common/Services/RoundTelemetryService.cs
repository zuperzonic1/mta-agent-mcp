using System.Globalization;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Round, dimension and filtered tracker telemetry. Round data is read from
/// element data exposed by <c>jfm_jefferson_pve</c>; no resource internals are
/// accessed and no mutating debug exports are called.
/// </summary>
public sealed class RoundTelemetryService(MtaDebugService debug)
{
    public Task<string> GetRoundState(int? roundId, CancellationToken cancellationToken = default) =>
        debug.QueryJsonAsync(GetRoundStateLua(roundId), cancellationToken);

    public Task<string> GetRoundPlayers(int? roundId, CancellationToken cancellationToken = default) =>
        debug.QueryJsonAsync(GetRoundPlayersLua(roundId), cancellationToken);

    public Task<string> GetDimensionPlayers(int dimension, CancellationToken cancellationToken = default) =>
        debug.QueryJsonAsync(GetDimensionPlayersLua(dimension), cancellationToken);

    public Task<string> GetTrackerEventsFiltered(
        string? player = null,
        int? dimension = null,
        long? since = null,
        long? until = null,
        string? eventType = null,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (since is not null && until is not null && since > until)
        {
            return Task.FromResult(JsonToolOutput.Serialize(new
            {
                available = false,
                reason = "since must be less than or equal to until"
            }));
        }

        return debug.QueryJsonAsync(
            GetTrackerEventsFilteredLua(
                player,
                dimension,
                since,
                until,
                eventType,
                Math.Clamp(limit, 1, 500)),
            cancellationToken);
    }

    // ---------------------------------------------------------- round state

    private static string GetRoundStateLua(int? roundId)
    {
        var requested = roundId?.ToString(CultureInfo.InvariantCulture) ?? "nil";

        return $$"""
            (function(requestedId)
                local resource = getResourceFromName("jfm_jefferson_pve")
                if not resource then
                    return toJSON({ available = false, reason = "resource 'jfm_jefferson_pve' is not installed" })
                end

                local state = getResourceState(resource)
                if state ~= "running" then
                    return toJSON({ available = false, reason = "resource 'jfm_jefferson_pve' is not running", state = state })
                end

                local function safe(fn, ...)
                    if type(fn) ~= "function" then return nil end
                    local ok, value = pcall(fn, ...)
                    if not ok then return nil end
                    return value
                end

                local function vec(element)
                    local ok, x, y, z = pcall(getElementPosition, element)
                    if not ok then return nil end
                    return { x = x, y = y, z = z }
                end

                local function roundIdOf(player)
                    return tonumber(safe(getElementData, player, "jfm_pve:round"))
                end

                local function playerRow(player)
                    local vehicle = safe(getPedOccupiedVehicle, player)
                    return {
                        name = getPlayerName(player),
                        account = safe(getAccountName, safe(getPlayerAccount, player)),
                        role = safe(getElementData, player, "jfm_pve:role"),
                        roundId = roundIdOf(player),
                        dimension = safe(getElementDimension, player),
                        interior = safe(getElementInterior, player),
                        health = safe(getElementHealth, player),
                        armor = safe(getPedArmor, player),
                        ping = safe(getPlayerPing, player),
                        downed = safe(getElementData, player, "jfm_pve:downed"),
                        bleedout = safe(getElementData, player, "jfm_pve:bleedout"),
                        invuln = safe(getElementData, player, "jfm_pve:invuln"),
                        position = vec(player),
                        vehicle = vehicle and safe(getVehicleName, vehicle) or nil
                    }
                end

                local players = getElementsByType("player")
                local rows = {}
                local grouped = {}
                for _, player in ipairs(players) do
                    local row = playerRow(player)
                    if row.roundId then
                        rows[#rows + 1] = row
                        grouped[row.roundId] = grouped[row.roundId] or {}
                        table.insert(grouped[row.roundId], row)
                    end
                end

                local rootHud = {
                    active = safe(getElementData, root, "jfm_pve:active"),
                    phase = safe(getElementData, root, "jfm_pve:phase"),
                    mobsLeft = safe(getElementData, root, "jfm_pve:mobsLeft"),
                    mobsTotal = safe(getElementData, root, "jfm_pve:mobsTotal"),
                    bossesLeft = safe(getElementData, root, "jfm_pve:bossesLeft"),
                    bossesTotal = safe(getElementData, root, "jfm_pve:bossesTotal"),
                    lootPool = safe(getElementData, root, "jfm_pve:lootPool"),
                    lootSecured = safe(getElementData, root, "jfm_pve:lootSecured"),
                    elapsed = safe(getElementData, root, "jfm_pve:elapsed"),
                    drugUnits = safe(getElementData, root, "jfm_pve:drugUnits"),
                    stage = safe(getElementData, root, "jfm_pve:stage"),
                    difficulty = safe(getElementData, root, "jfm_pve:difficulty")
                }

                if requestedId then
                    requestedId = tonumber(requestedId)
                    local roundPlayers = grouped[requestedId] or {}
                    local dimension = nil
                    for _, row in ipairs(roundPlayers) do
                        dimension = row.dimension
                        break
                    end
                    if not dimension then
                        dimension = 1000 + requestedId
                    end

                    return toJSON({
                        available = true,
                        roundId = requestedId,
                        dimension = dimension,
                        playerCount = #roundPlayers,
                        players = roundPlayers,
                        rootHud = rootHud,
                        rootHudScope = "lastPushedRound",
                        notes = {
                            "rootHud is shared element data from the last round that pushed its HUD; it is not guaranteed to belong to round " .. tostring(requestedId) .. ".",
                            "Round internals stay inside jfm_jefferson_pve; this view is built from jfm_pve element data."
                        }
                    })
                end

                local summary = {}
                for id, list in pairs(grouped) do
                    local dimension = list[1] and list[1].dimension or (1000 + id)
                    summary[#summary + 1] = {
                        roundId = id,
                        dimension = dimension,
                        playerCount = #list
                    }
                end
                table.sort(summary, function(a, b) return a.roundId < b.roundId end)

                local notes = {
                    "Rounds are discovered from online players' jfm_pve:round element data.",
                    "rootHud is shared element data from the last round that pushed its HUD."
                }
                if #rows == 0 then
                    notes[#notes + 1] = "No online player currently has jfm_pve:round set."
                end

                return toJSON({
                    available = true,
                    roundId = nil,
                    playerCount = #rows,
                    rounds = summary,
                    players = rows,
                    rootHud = rootHud,
                    rootHudScope = "lastPushedRound",
                    notes = notes
                })
            end)({{requested}})
            """;
    }

    // -------------------------------------------------------- round players

    private static string GetRoundPlayersLua(int? roundId)
    {
        var requested = roundId?.ToString(CultureInfo.InvariantCulture) ?? "nil";

        return $$"""
            (function(requestedId)
                local resource = getResourceFromName("jfm_jefferson_pve")
                if not resource then
                    return toJSON({ available = false, reason = "resource 'jfm_jefferson_pve' is not installed" })
                end

                local state = getResourceState(resource)
                if state ~= "running" then
                    return toJSON({ available = false, reason = "resource 'jfm_jefferson_pve' is not running", state = state })
                end

                local function safe(fn, ...)
                    if type(fn) ~= "function" then return nil end
                    local ok, value = pcall(fn, ...)
                    if not ok then return nil end
                    return value
                end

                local function vec(element)
                    local ok, x, y, z = pcall(getElementPosition, element)
                    if not ok then return nil end
                    return { x = x, y = y, z = z }
                end

                local function playerRow(player)
                    local vehicle = safe(getPedOccupiedVehicle, player)
                    return {
                        name = getPlayerName(player),
                        account = safe(getAccountName, safe(getPlayerAccount, player)),
                        role = safe(getElementData, player, "jfm_pve:role"),
                        roundId = tonumber(safe(getElementData, player, "jfm_pve:round")),
                        dimension = safe(getElementDimension, player),
                        interior = safe(getElementInterior, player),
                        health = safe(getElementHealth, player),
                        armor = safe(getPedArmor, player),
                        ping = safe(getPlayerPing, player),
                        downed = safe(getElementData, player, "jfm_pve:downed"),
                        bleedout = safe(getElementData, player, "jfm_pve:bleedout"),
                        invuln = safe(getElementData, player, "jfm_pve:invuln"),
                        position = vec(player),
                        vehicle = vehicle and safe(getVehicleName, vehicle) or nil
                    }
                end

                requestedId = requestedId and tonumber(requestedId) or nil
                local players = getElementsByType("player")
                local rows = {}
                local grouped = {}
                local untagged = 0
                for _, player in ipairs(players) do
                    local row = playerRow(player)
                    if row.roundId then
                        if not requestedId or row.roundId == requestedId then
                            rows[#rows + 1] = row
                        end
                        grouped[row.roundId] = grouped[row.roundId] or {}
                        table.insert(grouped[row.roundId], row)
                    else
                        untagged = untagged + 1
                    end
                end

                table.sort(rows, function(a, b) return a.name < b.name end)
                local summary = {}
                for id, list in pairs(grouped) do
                    local dimension = list[1] and list[1].dimension or (1000 + id)
                    summary[#summary + 1] = {
                        roundId = id,
                        dimension = dimension,
                        playerCount = #list
                    }
                end
                table.sort(summary, function(a, b) return a.roundId < b.roundId end)

                local dimension = nil
                if requestedId then
                    dimension = rows[1] and rows[1].dimension or (1000 + requestedId)
                end

                return toJSON({
                    available = true,
                    roundId = requestedId,
                    dimension = dimension,
                    playerCount = #rows,
                    untaggedPlayers = untagged,
                    rounds = summary,
                    players = rows,
                    notes = {
                        "A round id comes from each online player's jfm_pve:round element data; it does not include offline members.",
                        "Dimension is derived from the players when present, otherwise 1000 + roundId."
                    }
                })
            end)({{requested}})
            """;
    }

    // ------------------------------------------------------ dimension players

    private static string GetDimensionPlayersLua(int dimension)
    {
        var target = dimension.ToString(CultureInfo.InvariantCulture);

        return $$"""
            (function(targetDimension)
                targetDimension = tonumber(targetDimension) or 0

                local function safe(fn, ...)
                    if type(fn) ~= "function" then return nil end
                    local ok, value = pcall(fn, ...)
                    if not ok then return nil end
                    return value
                end

                local function vec(element)
                    local ok, x, y, z = pcall(getElementPosition, element)
                    if not ok then return nil end
                    return { x = x, y = y, z = z }
                end

                local function countInDimension(elementType)
                    local count = 0
                    for _, element in ipairs(getElementsByType(elementType)) do
                        if safe(getElementDimension, element) == targetDimension then
                            count = count + 1
                        end
                    end
                    return count
                end

                local players = {}
                for _, player in ipairs(getElementsByType("player")) do
                    if safe(getElementDimension, player) == targetDimension then
                        local vehicle = safe(getPedOccupiedVehicle, player)
                        players[#players + 1] = {
                            name = getPlayerName(player),
                            account = safe(getAccountName, safe(getPlayerAccount, player)),
                            role = safe(getElementData, player, "jfm_pve:role"),
                            roundId = tonumber(safe(getElementData, player, "jfm_pve:round")),
                            dimension = targetDimension,
                            interior = safe(getElementInterior, player),
                            health = safe(getElementHealth, player),
                            armor = safe(getPedArmor, player),
                            ping = safe(getPlayerPing, player),
                            downed = safe(getElementData, player, "jfm_pve:downed"),
                            invuln = safe(getElementData, player, "jfm_pve:invuln"),
                            position = vec(player),
                            vehicle = vehicle and safe(getVehicleName, vehicle) or nil
                        }
                    end
                end
                table.sort(players, function(a, b) return a.name < b.name end)

                return toJSON({
                    available = true,
                    dimension = targetDimension,
                    playerCount = #players,
                    counts = {
                        players = #players,
                        peds = countInDimension("ped"),
                        vehicles = countInDimension("vehicle")
                    },
                    players = players
                })
            end)({{target}})
            """;
    }

    // --------------------------------------------------- filtered events

    private static string GetTrackerEventsFilteredLua(
        string? player,
        int? dimension,
        long? since,
        long? until,
        string? eventType,
        int limit)
    {
        var playerFilter = string.IsNullOrWhiteSpace(player) ? "nil" : MtaDebugService.LuaQuote(player.Trim());
        var dimensionFilter = dimension?.ToString(CultureInfo.InvariantCulture) ?? "nil";
        var sinceFilter = since?.ToString(CultureInfo.InvariantCulture) ?? "nil";
        var untilFilter = until?.ToString(CultureInfo.InvariantCulture) ?? "nil";
        var eventFilter = string.IsNullOrWhiteSpace(eventType) ? "nil" : MtaDebugService.LuaQuote(eventType.Trim());

        return $$"""
            (function(playerFilter, dimensionFilter, sinceFilter, untilValue, eventFilter, limit)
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
                local liveDimensions = {}
                for _, player in ipairs(getElementsByType("player")) do
                    liveDimensions[getPlayerName(player)] = getElementDimension(player)
                end

                local function lower(value)
                    if type(value) ~= "string" then return nil end
                    return string.lower(value)
                end

                local needle = lower(playerFilter)
                local function nameMatches(value)
                    local name = value
                    if type(value) == "table" then
                        name = value.name
                    end
                    local lowered = lower(name)
                    if not needle or not lowered then return false end
                    return string.find(lowered, needle, 1, true) ~= nil
                end

                local function playerMatches(event)
                    if not needle then return true end
                    return nameMatches(event.player)
                        or nameMatches(event.attacker)
                        or nameMatches(event.killer)
                end

                local function normalizeTime(value)
                    local number = tonumber(value)
                    if not number then return nil end
                    if number > 100000000000 then
                        return number / 1000
                    end
                    return number
                end

                local function eventDimension(event)
                    if type(event.player) == "table" then
                        local value = tonumber(event.player.dimension)
                        if value then return value, "event" end
                        local live = liveDimensions[event.player.name]
                        if live then return live, "live" end
                    elseif type(event.player) == "string" then
                        local live = liveDimensions[event.player]
                        if live then return live, "live" end
                    end
                    return nil, "unknown"
                end

                local minimum = normalizeTime(sinceFilter)
                local maximum = normalizeTime(untilValue)
                local dimensionFilterNumber = tonumber(dimensionFilter)
                local eventTypeLower = lower(eventFilter)

                local matches = {}
                for _, event in ipairs(events) do
                    local include = true
                    if eventTypeLower and lower(event.event) ~= eventTypeLower then
                        include = false
                    end

                    local at = normalizeTime(event.at)
                    if include and minimum and (not at or at < minimum) then
                        include = false
                    end
                    if include and maximum and (not at or at > maximum) then
                        include = false
                    end

                    local effectiveDimension, dimensionSource = eventDimension(event)
                    if include and dimensionFilterNumber and effectiveDimension ~= dimensionFilterNumber then
                        include = false
                    end
                    if include and not playerMatches(event) then
                        include = false
                    end

                    if include then
                        event.dimension = effectiveDimension
                        event.dimensionSource = dimensionSource
                        matches[#matches + 1] = event
                    end
                end

                local start = #matches - limit + 1
                if start < 1 then start = 1 end
                local rows = {}
                for i = start, #matches do
                    rows[#rows + 1] = matches[i]
                end

                return toJSON({
                    available = true,
                    filters = {
                        player = playerFilter,
                        dimension = dimensionFilterNumber,
                        since = minimum,
                        untilTime = maximum,
                        eventType = eventTypeLower,
                        limit = limit
                    },
                    totalEvents = #events,
                    matched = #matches,
                    count = #rows,
                    omitted = #matches - #rows,
                    returnedNewest = true,
                    dimensionSource = "event.player.dimension when present, otherwise the live online-player dimension at query time",
                    events = rows
                })
            end)({{playerFilter}}, {{dimensionFilter}}, {{sinceFilter}}, {{untilFilter}}, {{eventFilter}}, {{limit}})
            """;
    }
}





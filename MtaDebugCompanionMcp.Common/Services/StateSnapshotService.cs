using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Stores a small, generic snapshot of MTA world state in the debugCompanion
/// resource and compares the current world against it. It intentionally avoids
/// any resource-specific fields so it works on any MTA server.
/// </summary>
public sealed class StateSnapshotService(MtaDebugService debug)
{
    private const string SnapshotLua = """
        local function snapshot()
            local data = {
                taken = getTickCount(),
                players = {},
                resources = {},
                counts = {}
            }
            for _, player in ipairs(getElementsByType("player")) do
                local x, y, z = getElementPosition(player)
                local account = getPlayerAccount(player)
                local vehicle = getPedOccupiedVehicle(player)
                local team = getPlayerTeam(player)
                data.players[getPlayerName(player)] = {
                    account = account and not isGuestAccount(account) and getAccountName(account) or nil,
                    health = getElementHealth(player),
                    armor = getPedArmor(player),
                    x = x, y = y, z = z,
                    dimension = getElementDimension(player),
                    interior = getElementInterior(player),
                    team = team and getTeamName(team) or nil,
                    vehicle = vehicle and getElementID(vehicle) or nil
                }
            end
            for _, resource in ipairs(getResources()) do
                data.resources[getResourceName(resource)] = getResourceState(resource)
            end
            for _, elementType in ipairs({ "player", "ped", "vehicle", "object", "pickup", "blip", "marker", "colshape", "team" }) do
                data.counts[elementType] = #getElementsByType(elementType)
            end
            return data
        end
        """;

    public async Task<string> CaptureAsync(CancellationToken cancellationToken = default)
    {
        var lua = $$"""
            (function()
                {{SnapshotLua}}
                local data = snapshot()
                _G.__mtaMcpStateSnapshot = data
                local players = 0
                for _ in pairs(data.players) do players = players + 1 end
                local resources = 0
                for _ in pairs(data.resources) do resources = resources + 1 end
                return toJSON({
                    ok = true,
                    taken = data.taken,
                    players = players,
                    resources = resources,
                    counts = data.counts
                })
            end)()
            """;
        return await debug.QueryJsonAsync(lua, cancellationToken);
    }

    public async Task<string> DiffAsync(CancellationToken cancellationToken = default)
    {
        var lua = $$"""
            (function()
                {{SnapshotLua}}
                local previous = _G.__mtaMcpStateSnapshot
                if type(previous) ~= "table" then
                    return toJSON({ available = false, reason = "no snapshot; call CaptureState first" })
                end
                local current = snapshot()
                local addedPlayers, removedPlayers, changedPlayers = {}, {}, {}
                for name, info in pairs(current.players) do
                    local old = previous.players[name]
                    if not old then
                        addedPlayers[#addedPlayers + 1] = name
                    else
                        local changes = {}
                        for _, field in ipairs({ "account", "health", "armor", "x", "y", "z", "dimension", "interior", "team", "vehicle" }) do
                            if old[field] ~= info[field] then
                                changes[field] = { from = old[field], to = info[field] }
                            end
                        end
                        if next(changes) then changedPlayers[#changedPlayers + 1] = { name = name, changes = changes } end
                    end
                end
                for name in pairs(previous.players) do
                    if not current.players[name] then removedPlayers[#removedPlayers + 1] = name end
                end

                local addedResources, removedResources, changedResources = {}, {}, {}
                for name, state in pairs(current.resources) do
                    local old = previous.resources[name]
                    if not old then addedResources[#addedResources + 1] = name
                    elseif old ~= state then changedResources[#changedResources + 1] = { name = name, from = old, to = state } end
                end
                for name in pairs(previous.resources) do
                    if not current.resources[name] then removedResources[#removedResources + 1] = name end
                end

                local countChanges = {}
                for elementType, count in pairs(current.counts) do
                    local old = previous.counts[elementType] or 0
                    if old ~= count then countChanges[elementType] = { from = old, to = count } end
                end

                local hasChanges = #addedPlayers + #removedPlayers + #changedPlayers + #addedResources + #removedResources + #changedResources + (next(countChanges) and 1 or 0) > 0
                return toJSON({
                    available = true,
                    hasChanges = hasChanges,
                    previousTaken = previous.taken,
                    currentTaken = current.taken,
                    elapsedMs = current.taken - previous.taken,
                    addedPlayers = addedPlayers,
                    removedPlayers = removedPlayers,
                    changedPlayers = changedPlayers,
                    addedResources = addedResources,
                    removedResources = removedResources,
                    changedResources = changedResources,
                    countChanges = countChanges
                })
            end)()
            """;
        return await debug.QueryJsonAsync(lua, cancellationToken);
    }
}

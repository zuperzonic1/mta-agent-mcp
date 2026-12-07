using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>Generic, resource-agnostic dimension inspection.</summary>
[McpServerToolType]
[Description("Inspect any MTA dimension without depending on a specific gamemode or resource.")]
public class DimensionTools(MtaDebugService debug)
{
    private const string MtaLogoUrl = "https://wiki.multitheftauto.com/images/thumb/5/58/Mtalogo.png/100px-Mtalogo.png";

    [McpServerTool(
        Name = nameof(GetDimensionPlayers),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        List every player in one MTA dimension with basic identity, health/armour, position and vehicle,
        plus ped/vehicle/object counts. Dimension 0 is the normal world. Works with any MTA resource.
        """)]
    public Task<string> GetDimensionPlayers(int dimension = 0, CancellationToken cancellationToken = default)
    {
        var dim = Math.Max(0, dimension).ToString(CultureInfo.InvariantCulture);
        var lua = $$"""
            (function(dimension)
                local function safe(fn, ...)
                    if type(fn) ~= "function" then return nil end
                    local ok, value = pcall(fn, ...)
                    if not ok then return nil end
                    return value
                end

                local players = {}
                for _, player in ipairs(getElementsByType("player")) do
                    if safe(getElementDimension, player) == dimension then
                        local vehicle = safe(getPedOccupiedVehicle, player)
                        local px, py, pz = getElementPosition(player)
                        players[#players + 1] = {
                            name = getPlayerName(player),
                            account = safe(getAccountName, safe(getPlayerAccount, player)),
                            health = safe(getElementHealth, player),
                            armor = safe(getPedArmor, player),
                            ping = safe(getPlayerPing, player),
                            interior = safe(getElementInterior, player),
                            position = { x = px, y = py, z = pz },
                            vehicle = vehicle and safe(getVehicleName, vehicle) or nil
                        }
                    end
                end

                local peds, vehicles, objects = 0, 0, 0
                for _, element in ipairs(getElementsByType("ped")) do
                    if safe(getElementDimension, element) == dimension then peds = peds + 1 end
                end
                peds = math.max(0, peds - #players)
                for _, element in ipairs(getElementsByType("vehicle")) do
                    if safe(getElementDimension, element) == dimension then vehicles = vehicles + 1 end
                end
                for _, element in ipairs(getElementsByType("object")) do
                    if safe(getElementDimension, element) == dimension then objects = objects + 1 end
                end

                return toJSON({
                    dimension = dimension,
                    playerCount = #players,
                    players = players,
                    pedCount = peds,
                    vehicleCount = vehicles,
                    objectCount = objects
                })
            end)({{dim}})
            """;
        return debug.QueryJsonAsync(lua, cancellationToken);
    }
}


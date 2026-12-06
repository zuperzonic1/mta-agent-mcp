using System.Text.Json;
using System.Text.Json.Serialization;
using MtaDebugCompanionMcp.Common.Contracts;

namespace MtaDebugCompanionMcp.Common.Models;

public sealed record Vector3
{
    [JsonPropertyName("x")] public double? X { get; init; }
    [JsonPropertyName("y")] public double? Y { get; init; }
    [JsonPropertyName("z")] public double? Z { get; init; }
}

public sealed record PlayerAnimation
{
    [JsonPropertyName("block")] public string? Block { get; init; }
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("time")] public double? Time { get; init; }
}

public sealed record PlayerSummary
{
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("account")] public string? Account { get; init; }
    [JsonPropertyName("guest")] public bool? Guest { get; init; }
    [JsonPropertyName("ping")] public int? Ping { get; init; }
    [JsonPropertyName("health")] public double? Health { get; init; }
    [JsonPropertyName("armor")] public double? Armor { get; init; }
    [JsonPropertyName("team")] public string? Team { get; init; }
    [JsonPropertyName("vehicle")] public string? Vehicle { get; init; }
    [JsonPropertyName("dimension")] public int? Dimension { get; init; }
    [JsonPropertyName("interior")] public int? Interior { get; init; }
    [JsonPropertyName("money")] public int? Money { get; init; }
    [JsonPropertyName("wanted")] public int? Wanted { get; init; }
    [JsonPropertyName("position")] public Vector3? Position { get; init; }
    [JsonPropertyName("speedKmh")] public double? SpeedKmh { get; init; }
}

public sealed record ListPlayersResult : ToolResult
{
    [JsonPropertyName("count")] public int? Count { get; init; }
    [JsonPropertyName("totalCount")] public int? TotalCount { get; init; }
    [JsonPropertyName("players")] public IReadOnlyList<PlayerSummary>? Players { get; init; }
    [JsonPropertyName("page")] public PageInfo? Page { get; init; }
}

public sealed record VehicleInfo
{
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("model")] public int? Model { get; init; }
    [JsonPropertyName("type")] public string? Type { get; init; }
    [JsonPropertyName("health")] public double? Health { get; init; }
    [JsonPropertyName("seat")] public int? Seat { get; init; }
    [JsonPropertyName("plate")] public string? Plate { get; init; }
    [JsonPropertyName("engine")] public bool? Engine { get; init; }
    [JsonPropertyName("locked")] public bool? Locked { get; init; }
    [JsonPropertyName("position")] public Vector3? Position { get; init; }
    [JsonPropertyName("rotation")] public Vector3? Rotation { get; init; }
    [JsonPropertyName("speedKmh")] public double? SpeedKmh { get; init; }
}

public sealed record GetPlayerInfoResult : ToolResult
{
    [JsonPropertyName("found")] public bool? Found { get; init; }

    // Not-found response.
    [JsonPropertyName("query")] public string? Query { get; init; }
    [JsonPropertyName("onlineCount")] public int? OnlineCount { get; init; }
    [JsonPropertyName("online")] public IReadOnlyList<string>? Online { get; init; }

    // Found response.
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("account")] public string? Account { get; init; }
    [JsonPropertyName("guest")] public bool? Guest { get; init; }
    [JsonPropertyName("serial")] public string? Serial { get; init; }
    [JsonPropertyName("ip")] public string? Ip { get; init; }
    [JsonPropertyName("version")] public string? Version { get; init; }
    [JsonPropertyName("ping")] public int? Ping { get; init; }
    [JsonPropertyName("health")] public double? Health { get; init; }
    [JsonPropertyName("armor")] public double? Armor { get; init; }
    [JsonPropertyName("money")] public int? Money { get; init; }
    [JsonPropertyName("wanted")] public int? Wanted { get; init; }
    [JsonPropertyName("skin")] public int? Skin { get; init; }
    [JsonPropertyName("team")] public string? Team { get; init; }
    [JsonPropertyName("dimension")] public int? Dimension { get; init; }
    [JsonPropertyName("interior")] public int? Interior { get; init; }
    [JsonPropertyName("frozen")] public bool? Frozen { get; init; }
    [JsonPropertyName("alpha")] public int? Alpha { get; init; }
    [JsonPropertyName("position")] public Vector3? Position { get; init; }
    [JsonPropertyName("rotation")] public Vector3? Rotation { get; init; }
    [JsonPropertyName("velocity")] public Vector3? Velocity { get; init; }
    [JsonPropertyName("speedKmh")] public double? SpeedKmh { get; init; }
    [JsonPropertyName("moveState")] public string? MoveState { get; init; }
    [JsonPropertyName("onGround")] public bool? OnGround { get; init; }
    [JsonPropertyName("weapon")] public int? Weapon { get; init; }
    [JsonPropertyName("ammo")] public int? Ammo { get; init; }
    [JsonPropertyName("clip")] public int? Clip { get; init; }
    [JsonPropertyName("target")] public JsonElement? Target { get; init; }
    [JsonPropertyName("animation")] public PlayerAnimation? Animation { get; init; }
    [JsonPropertyName("vehicle")] public VehicleInfo? Vehicle { get; init; }
    [JsonPropertyName("clientReported")] public bool? ClientReported { get; init; }
    [JsonPropertyName("client")] public JsonElement? Client { get; init; }
}

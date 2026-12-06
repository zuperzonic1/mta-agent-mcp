using System.Text.Json;
using System.Text.Json.Serialization;
using MtaDebugCompanionMcp.Common.Contracts;

namespace MtaDebugCompanionMcp.Common.Models;

public sealed record TrackerVelocity
{
    [JsonPropertyName("x")] public double? X { get; init; }
    [JsonPropertyName("y")] public double? Y { get; init; }
    [JsonPropertyName("z")] public double? Z { get; init; }
    [JsonPropertyName("speed")] public double? Speed { get; init; }
}

public sealed record TrackerPlayerSample
{
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("account")] public string? Account { get; init; }
    [JsonPropertyName("serial")] public string? Serial { get; init; }
    [JsonPropertyName("ip")] public string? Ip { get; init; }
    [JsonPropertyName("version")] public string? Version { get; init; }
    [JsonPropertyName("ping")] public int? Ping { get; init; }
    [JsonPropertyName("health")] public double? Health { get; init; }
    [JsonPropertyName("armor")] public double? Armor { get; init; }
    [JsonPropertyName("money")] public int? Money { get; init; }
    [JsonPropertyName("wanted")] public int? Wanted { get; init; }
    [JsonPropertyName("team")] public string? Team { get; init; }
    [JsonPropertyName("skin")] public int? Skin { get; init; }
    [JsonPropertyName("dimension")] public int? Dimension { get; init; }
    [JsonPropertyName("interior")] public int? Interior { get; init; }
    [JsonPropertyName("frozen")] public bool? Frozen { get; init; }
    [JsonPropertyName("alpha")] public int? Alpha { get; init; }
    [JsonPropertyName("pos")] public Vector3? Position { get; init; }
    [JsonPropertyName("rot")] public Vector3? Rotation { get; init; }
    [JsonPropertyName("vel")] public TrackerVelocity? Velocity { get; init; }
    [JsonPropertyName("moveState")] public string? MoveState { get; init; }
    [JsonPropertyName("onGround")] public bool? OnGround { get; init; }
    [JsonPropertyName("weapon")] public int? Weapon { get; init; }
    [JsonPropertyName("ammo")] public int? Ammo { get; init; }
    [JsonPropertyName("clip")] public int? Clip { get; init; }
    [JsonPropertyName("target")] public JsonElement? Target { get; init; }
    [JsonPropertyName("vehicle")] public JsonElement? Vehicle { get; init; }
    [JsonPropertyName("animation")] public PlayerAnimation? Animation { get; init; }
    [JsonPropertyName("client")] public JsonElement? Client { get; init; }
    [JsonPropertyName("clientReported")] public bool? ClientReported { get; init; }
}

public sealed record TrackerSample
{
    [JsonPropertyName("at")] public long? At { get; init; }
    [JsonPropertyName("ms")] public long? Ms { get; init; }
    [JsonPropertyName("players")] public IReadOnlyList<TrackerPlayerSample>? Players { get; init; }
}

/// <summary>
/// dev_tracker events carry a fixed core plus event-specific fields. The
/// extension data keeps every extra field (player, damage, command, ...).
/// </summary>
public sealed record TrackerEvent
{
    [JsonPropertyName("event")] public string? Event { get; init; }
    [JsonPropertyName("at")] public long? At { get; init; }
    [JsonPropertyName("ms")] public long? Ms { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalFields { get; init; }
}

public sealed record TrackerSnapshotResult : ToolResult
{
    [JsonPropertyName("available")] public bool? Available { get; init; }
    [JsonPropertyName("reason")] public string? Reason { get; init; }
    [JsonPropertyName("state")] public string? State { get; init; }
    [JsonPropertyName("now")] public long? Now { get; init; }
    [JsonPropertyName("players")] public IReadOnlyList<TrackerPlayerSample>? Players { get; init; }
    [JsonPropertyName("events")] public IReadOnlyList<TrackerEvent>? Events { get; init; }
}

public sealed record TrackerHistoryResult : ToolResult
{
    [JsonPropertyName("available")] public bool? Available { get; init; }
    [JsonPropertyName("reason")] public string? Reason { get; init; }
    [JsonPropertyName("state")] public string? State { get; init; }
    [JsonPropertyName("now")] public long? Now { get; init; }
    [JsonPropertyName("sampleCount")] public int? SampleCount { get; init; }
    [JsonPropertyName("totalSamples")] public int? TotalSamples { get; init; }
    [JsonPropertyName("samples")] public IReadOnlyList<TrackerSample>? Samples { get; init; }
    [JsonPropertyName("page")] public PageInfo? Page { get; init; }
}

public sealed record TrackerEventsResult : ToolResult
{
    [JsonPropertyName("available")] public bool? Available { get; init; }
    [JsonPropertyName("reason")] public string? Reason { get; init; }
    [JsonPropertyName("state")] public string? State { get; init; }
    [JsonPropertyName("totalEvents")] public int? TotalEvents { get; init; }
    [JsonPropertyName("matched")] public int? Matched { get; init; }
    [JsonPropertyName("count")] public int? Count { get; init; }
    [JsonPropertyName("events")] public IReadOnlyList<TrackerEvent>? Events { get; init; }
    [JsonPropertyName("page")] public PageInfo? Page { get; init; }
}

public sealed record RunCodeResult : ToolResult
{
    [JsonPropertyName("output")] public string? Output { get; init; }
    [JsonPropertyName("outputIsJson")] public bool? OutputIsJson { get; init; }
}

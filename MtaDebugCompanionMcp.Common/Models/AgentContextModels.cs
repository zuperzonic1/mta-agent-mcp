using System.Text.Json;
using System.Text.Json.Serialization;
using MtaDebugCompanionMcp.Common.Contracts;

namespace MtaDebugCompanionMcp.Common.Models;

/// <summary>
/// Compact server section for <see cref="AgentContextResult"/>. It intentionally
/// omits the result envelope so a context snapshot does not nest envelopes.
/// </summary>
public sealed record AgentContextServer
{
    [JsonPropertyName("serverName")] public string? ServerName { get; init; }
    [JsonPropertyName("uptimeSeconds")] public long? UptimeSeconds { get; init; }
    [JsonPropertyName("players")] public int? Players { get; init; }
    [JsonPropertyName("maxPlayers")] public int? MaxPlayers { get; init; }
    [JsonPropertyName("resources")] public ResourceStateCounts? Resources { get; init; }
    [JsonPropertyName("ports")] public ServerPorts? Ports { get; init; }
    [JsonPropertyName("now")] public long? Now { get; init; }
}

/// <summary>
/// One-call situational snapshot for an agent: server health, online players,
/// optional round telemetry, recent errors and failed resources. Section failures
/// are reported in <see cref="Warnings"/> instead of failing the whole snapshot.
/// </summary>
public sealed record AgentContextResult : ToolResult
{
    [JsonPropertyName("summary")] public string? Summary { get; init; }
    [JsonPropertyName("server")] public AgentContextServer? Server { get; init; }
    [JsonPropertyName("playerCount")] public int? PlayerCount { get; init; }
    [JsonPropertyName("players")] public IReadOnlyList<PlayerSummary>? Players { get; init; }
    [JsonPropertyName("round")] public JsonElement? Round { get; init; }
    [JsonPropertyName("recentErrors")] public IReadOnlyList<DebugLogEntry>? RecentErrors { get; init; }
    [JsonPropertyName("failedResources")] public IReadOnlyList<ResourceSummary>? FailedResources { get; init; }

    /// <summary>Actionable findings (failed resources, errors, empty server/round).</summary>
    [JsonPropertyName("attention")] public IReadOnlyList<string>? Attention { get; init; }

    /// <summary>Sections that could not be read; the rest of the snapshot is still valid.</summary>
    [JsonPropertyName("warnings")] public IReadOnlyList<string>? Warnings { get; init; }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using MtaDebugCompanionMcp.Common.Contracts;

namespace MtaDebugCompanionMcp.Common.Models;

public sealed record ResourceStateCounts
{
    [JsonPropertyName("total")] public int? Total { get; init; }
    [JsonPropertyName("running")] public int? Running { get; init; }
    [JsonPropertyName("loaded")] public int? Loaded { get; init; }
    [JsonPropertyName("stopped")] public int? Stopped { get; init; }
    [JsonPropertyName("failed")] public int? Failed { get; init; }
}

public sealed record ServerPorts
{
    [JsonPropertyName("game")] public int? Game { get; init; }
    [JsonPropertyName("http")] public int? Http { get; init; }
}

public sealed record ServerStatusResult : ToolResult
{
    [JsonPropertyName("serverName")] public string? ServerName { get; init; }
    [JsonPropertyName("uptimeSeconds")] public long? UptimeSeconds { get; init; }
    [JsonPropertyName("players")] public int? Players { get; init; }
    [JsonPropertyName("maxPlayers")] public int? MaxPlayers { get; init; }
    [JsonPropertyName("resources")] public ResourceStateCounts? Resources { get; init; }
    [JsonPropertyName("ports")] public ServerPorts? Ports { get; init; }
    [JsonPropertyName("now")] public long? Now { get; init; }
}

public sealed record ServerLogResult : ToolResult
{
    [JsonPropertyName("path")] public string? Path { get; init; }
    [JsonPropertyName("lines")] public IReadOnlyList<string>? Lines { get; init; }
    [JsonPropertyName("count")] public int? Count { get; init; }
    [JsonPropertyName("totalLines")] public int? TotalLines { get; init; }

    /// <summary>Bytes read from the tail window (at most 2 MiB).</summary>
    [JsonPropertyName("windowBytes")] public long? WindowBytes { get; init; }

    /// <summary>True when the file was larger than the 2 MiB tail window.</summary>
    [JsonPropertyName("windowTruncated")] public bool? WindowTruncated { get; init; }

    [JsonPropertyName("page")] public PageInfo? Page { get; init; }
}

public sealed record DebugLogEntry
{
    [JsonPropertyName("message")] public string? Message { get; init; }
    [JsonPropertyName("level")] public int? Level { get; init; }

    // MTA emits `false` when a field is unavailable. JsonElement preserves the
    // original JSON value instead of forcing it into a string.
    [JsonPropertyName("file")] public JsonElement? File { get; init; }
    [JsonPropertyName("line")] public JsonElement? Line { get; init; }

    [JsonPropertyName("color")] public IReadOnlyList<int>? Color { get; init; }
    [JsonPropertyName("time")] public long? Time { get; init; }
}

public sealed record DebugLogsResult : ToolResult
{
    [JsonPropertyName("count")] public int? Count { get; init; }
    [JsonPropertyName("totalCount")] public int? TotalCount { get; init; }
    [JsonPropertyName("entries")] public IReadOnlyList<DebugLogEntry>? Entries { get; init; }
    [JsonPropertyName("page")] public PageInfo? Page { get; init; }
}

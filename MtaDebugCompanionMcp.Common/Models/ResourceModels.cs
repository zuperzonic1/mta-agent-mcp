using System.Text.Json.Serialization;
using MtaDebugCompanionMcp.Common.Contracts;

namespace MtaDebugCompanionMcp.Common.Models;

public sealed record ResourceSummary
{
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("state")] public string? State { get; init; }
    [JsonPropertyName("type")] public string? Type { get; init; }
    [JsonPropertyName("author")] public string? Author { get; init; }
    [JsonPropertyName("version")] public string? Version { get; init; }
    [JsonPropertyName("description")] public string? Description { get; init; }
}

public sealed record ListResourcesResult : ToolResult
{
    [JsonPropertyName("count")] public int? Count { get; init; }
    [JsonPropertyName("totalCount")] public int? TotalCount { get; init; }
    [JsonPropertyName("available")] public int? Available { get; init; }
    [JsonPropertyName("states")] public ResourceStateCounts? States { get; init; }
    [JsonPropertyName("resources")] public IReadOnlyList<ResourceSummary>? Resources { get; init; }
    [JsonPropertyName("page")] public PageInfo? Page { get; init; }
}

public sealed record ResourceMetadata
{
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("author")] public string? Author { get; init; }
    [JsonPropertyName("description")] public string? Description { get; init; }
    [JsonPropertyName("version")] public string? Version { get; init; }
    [JsonPropertyName("type")] public string? Type { get; init; }
}

public sealed record GetResourceInfoResult : ToolResult
{
    [JsonPropertyName("found")] public bool? Found { get; init; }
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("state")] public string? State { get; init; }
    [JsonPropertyName("info")] public ResourceMetadata? Info { get; init; }
    [JsonPropertyName("lastStartTime")] public long? LastStartTime { get; init; }
    [JsonPropertyName("lastStopTime")] public long? LastStopTime { get; init; }
    [JsonPropertyName("loadFailureReason")] public string? LoadFailureReason { get; init; }
}

public sealed record ResourceActionResult : ToolResult
{
    [JsonPropertyName("action")] public string? Action { get; init; }
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("found")] public bool? Found { get; init; }
    [JsonPropertyName("beforeState")] public string? BeforeState { get; init; }
    [JsonPropertyName("afterState")] public string? AfterState { get; init; }
    [JsonPropertyName("actionSucceeded")] public bool? ActionSucceeded { get; init; }

    /// <summary>Text format used before structured output was added.</summary>
    public string ToLegacyText()
    {
        var name = Name ?? "unknown";
        if (Found == false)
        {
            return $"Resource '{name}' was not found. Use ListResources to see installed resources.";
        }

        var before = BeforeState ?? "unknown";
        var after = AfterState ?? "unknown";

        return Action switch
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
}

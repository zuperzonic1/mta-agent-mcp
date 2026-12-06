using System.Text.Json.Serialization;

namespace MtaDebugCompanionMcp.Common.Contracts;

/// <summary>
/// Stable envelope shared by every structured MCP tool result.
/// Successful results keep <see cref="Ok"/> true and leave the error fields
/// null; failures set <see cref="Ok"/> false and always populate
/// <see cref="ErrorCode"/> and <see cref="Message"/>.
/// </summary>
public abstract record ToolResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; } = true;

    [JsonPropertyName("errorCode")]
    public string? ErrorCode { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>
    /// Machine-readable context for a failure, for example the rejected cursor
    /// or the missing argument name. Values are strings so the shape stays stable.
    /// </summary>
    [JsonPropertyName("details")]
    public IReadOnlyDictionary<string, string?>? Details { get; set; }

    [JsonPropertyName("generatedAtUtc")]
    public DateTimeOffset GeneratedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public static T Failure<T>(
        string errorCode,
        string message,
        IReadOnlyDictionary<string, string?>? details = null)
        where T : ToolResult, new()
    {
        return new T
        {
            Ok = false,
            ErrorCode = errorCode,
            Message = message,
            Details = details,
            GeneratedAtUtc = DateTimeOffset.UtcNow
        };
    }
}

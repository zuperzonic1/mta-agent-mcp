using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace MtaDebugCompanionMcp.Common.Contracts;

/// <summary>
/// Serialization helpers that keep MCP <c>structuredContent</c> and the legacy
/// human-readable text content in sync. Text keeps the pre-structured-output
/// shape so existing clients and smoke tests continue to work.
/// </summary>
public static class ToolResults
{
    private static readonly string[] EnvelopeProperties =
    [
        "ok",
        "errorCode",
        "message",
        "details",
        "generatedAtUtc"
    ];

    public static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static JsonSerializerOptions Pretty { get; } = new(Json)
    {
        WriteIndented = true
    };

    public static JsonElement Serialize(ToolResult result) =>
        JsonSerializer.SerializeToElement(result, result.GetType(), Json);

    public static CallToolResult ToCallToolResult(ToolResult result, string? text = null)
    {
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = text ?? PayloadText(result) }],
            StructuredContent = Serialize(result),
            IsError = !result.Ok
        };
    }

    /// <summary>
    /// Pretty-prints the concrete payload without the envelope fields. This
    /// preserves the legacy text shapes (for example <c>GetServerStatus</c>
    /// still starts with <c>serverName</c>).
    /// </summary>
    public static string PayloadText(ToolResult result)
    {
        if (!result.Ok)
        {
            return ErrorText(result);
        }

        var element = Serialize(result);
        var node = JsonNode.Parse(element.GetRawText()) as JsonObject;
        if (node is null)
        {
            return "{}";
        }

        foreach (var property in EnvelopeProperties)
        {
            node.Remove(property);
        }

        return node.ToJsonString(Pretty);
    }

    public static string ErrorText(ToolResult result)
    {
        var message = result.Message ?? result.ErrorCode ?? "Unknown error.";
        return message.StartsWith("Error:", StringComparison.OrdinalIgnoreCase)
            ? message
            : $"Error: {message}";
    }

    /// <summary>GetLogs keeps its historical bare-array text representation.</summary>
    public static string ArrayText<T>(IReadOnlyList<T>? items) =>
        JsonSerializer.Serialize(items ?? [], Pretty);
}

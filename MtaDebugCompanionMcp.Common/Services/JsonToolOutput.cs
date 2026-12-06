using System.Text.Encodings.Web;
using System.Text.Json;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Shared JSON formatting and small parsing helpers for tools that build their
/// own result objects instead of returning a server-side query verbatim.
/// </summary>
internal static class JsonToolOutput
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Serialize(object value) =>
        JsonSerializer.Serialize(value, Options);

    /// <summary>
    /// MTA's toJSON wraps a value in an outer array. Unwrap exactly one level,
    /// matching <c>MtaDebugService</c>.
    /// </summary>
    public static JsonElement Normalize(JsonElement root) =>
        root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 1
            ? root[0]
            : root;

    public static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static int? GetInt(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var result)
            ? result
            : null;

    public static long? GetLong(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var result)
            ? result
            : null;

    public static bool? GetBool(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    public static bool IsErrorText(string? text) =>
        text is not null &&
        (text.TrimStart().StartsWith("Error:", StringComparison.OrdinalIgnoreCase) ||
         text.TrimStart().StartsWith("Unauthorised", StringComparison.OrdinalIgnoreCase));
}

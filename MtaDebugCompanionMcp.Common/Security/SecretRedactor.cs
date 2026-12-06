using System.Text.RegularExpressions;
using MtaDebugCompanionMcp.Common.Configuration;

namespace MtaDebugCompanionMcp.Common.Security;

/// <summary>
/// Best-effort secret redaction for tool output, error messages and audit entries.
/// It removes the configured API key and common key/value or bearer-token shapes.
/// It is deliberately conservative: content that never contains secret-shaped text
/// is returned unchanged, so normal Lua snippets and logs stay readable.
/// </summary>
public sealed class SecretRedactor
{
    private const string RedactedApiKey = "<redacted-api-key>";
    private const string RedactedValue = "<redacted>";

    private static readonly Regex KeyValuePattern = new(
        @"(?i)(?<prefix>""?(?:api[_-]?key|apikey|access[_-]?token|auth[_-]?token|token|secret|password|passwd|authorization)""?\s*[:=]\s*""?)(?<value>[^""\s,;{}\[\]()]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BearerPattern = new(
        @"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]{8,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] PlaceholderKeys =
    [
        "default",
        "change-me",
        "changeme",
        "your-api-key",
        "your-api-key-here",
        "replace-me",
        "none",
        "unset",
    ];

    private readonly string _apiKey;

    public SecretRedactor(MtaDebugCompanionOptions options)
    {
        _apiKey = options.ApiKey?.Trim() ?? string.Empty;
    }

    /// <summary>True when a real-looking API key is configured.</summary>
    public bool ApiKeyConfigured => IsRealApiKey(_apiKey);

    /// <summary>Returns true when a value looks like a real secret rather than a placeholder.</summary>
    public static bool IsRealApiKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length >= 4 && trimmed.StartsWith('<') && trimmed.EndsWith('>'))
        {
            return false;
        }

        return !PlaceholderKeys.Contains(trimmed, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Redacts secret-shaped values in <paramref name="text"/>.</summary>
    public string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = text;
        if (_apiKey.Length >= 4 && IsRealApiKey(_apiKey))
        {
            result = result.Replace(_apiKey, RedactedApiKey, StringComparison.Ordinal);
        }

        result = KeyValuePattern.Replace(result, static match =>
            match.Groups["prefix"].Value + RedactedValue);
        result = BearerPattern.Replace(result, "Bearer " + RedactedValue);

        return result;
    }
}

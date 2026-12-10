using MtaDebugCompanionMcp.Common.Configuration;

namespace MtaDebugCompanionMcp.Common.Security;

/// <summary>Result of checking a tool call against the configured policy.</summary>
public sealed record ToolAuthorization(
    bool Allowed,
    ToolScope Scope,
    bool RequiresConfirmation,
    string? DenialReason)
{
    public static ToolAuthorization Allow(ToolScope scope, bool requiresConfirmation) =>
        new(true, scope, requiresConfirmation, null);

    public static ToolAuthorization Deny(ToolScope scope, string reason, bool requiresConfirmation = false) =>
        new(false, scope, requiresConfirmation, reason);
}

/// <summary>
/// Classifies every tool as read/write/admin and applies configuration overrides.
/// Read-only mode is an absolute ceiling: tools whose built-in classification is
/// write or admin are unavailable even if a per-tool override tries to lower them.
/// </summary>
public sealed class ToolPermissionPolicy
{
    private static readonly IReadOnlyDictionary<string, ToolScope> BuiltInScopes =
        new Dictionary<string, ToolScope>(StringComparer.OrdinalIgnoreCase)
        {
            // Read-only inspection and diagnostics.
            ["GetServerStatus"] = ToolScope.Read,
            ["GetServerLog"] = ToolScope.Read,
            ["GetLogs"] = ToolScope.Read,
            ["Screenshot"] = ToolScope.Read,
            ["ListResources"] = ToolScope.Read,
            ["GetResourceInfo"] = ToolScope.Read,
            ["ListPlayers"] = ToolScope.Read,
            ["GetPlayerInfo"] = ToolScope.Read,
            ["GetMcpHealth"] = ToolScope.Read,
            ["GetServerMetrics"] = ToolScope.Read,
            ["GetElementTree"] = ToolScope.Read,
            ["GetNearbyElements"] = ToolScope.Read,
            ["GetElementData"] = ToolScope.Read,
            ["WaitForLog"] = ToolScope.Read,
            ["GetResourceErrors"] = ToolScope.Read,
            ["GetConnectionDiagnostics"] = ToolScope.Read,
            ["ValidateResource"] = ToolScope.Read,
            ["ListResourceFiles"] = ToolScope.Read,
            ["ReadResourceFile"] = ToolScope.Read,
            ["SearchResourceFiles"] = ToolScope.Read,
            ["GetACLInfo"] = ToolScope.Read,
            ["GetAgentContext"] = ToolScope.Read,
            ["WaitForPlayer"] = ToolScope.Read,
            ["WaitForResourceState"] = ToolScope.Read,
            ["GetClientState"] = ToolScope.Read,
            ["GetClientConsole"] = ToolScope.Read,
            ["CompareScreenshots"] = ToolScope.Read,
            ["GetGuiTree"] = ToolScope.Read,
            ["LintResource"] = ToolScope.Read,
            ["GetEventTrace"] = ToolScope.Read,
            ["GetCrashReport"] = ToolScope.Read,
            ["GetPerformanceStats"] = ToolScope.Read,
            ["DiffState"] = ToolScope.Read,
            ["CaptureState"] = ToolScope.Write,

            // Mutating operations.
            ["StartResource"] = ToolScope.Write,
            ["ClickGuiElement"] = ToolScope.Write,
            ["SetGuiText"] = ToolScope.Write,
            ["ScrollGuiElement"] = ToolScope.Write,
            ["StartEventTrace"] = ToolScope.Write,
            ["StopEventTrace"] = ToolScope.Write,
            ["RunCode"] = ToolScope.Admin,
            ["StopResource"] = ToolScope.Admin,
            ["RestartResourceSafe"] = ToolScope.Admin,
            ["RunClientCode"] = ToolScope.Admin,
            ["RunScenario"] = ToolScope.Admin,
            ["SendKey"] = ToolScope.Admin,

            // Sensitive operational data.
            ["GetAuditLog"] = ToolScope.Admin,
        };

    private static readonly HashSet<string> ConfirmationTools =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "RunCode",
            "StopResource",
            "RestartResourceSafe",
            "RunClientCode",
            "RunScenario",
            "SendKey",
        };

    private readonly MtaDebugCompanionOptions _options;
    private readonly Dictionary<string, ToolScope> _overrides =
        new(StringComparer.OrdinalIgnoreCase);

    public ToolPermissionPolicy(MtaDebugCompanionOptions options)
    {
        _options = options;
        ConfigurationWarnings = ParseOverrides(options.ToolPermissions, BuiltInScopes, _overrides);
    }

    /// <summary>Configuration problems discovered while parsing toolPermissions.</summary>
    public IReadOnlyList<string> ConfigurationWarnings { get; }

    public bool ReadOnly => _options.ReadOnly;

    public bool RequireConfirmation => _options.RequireConfirmation;

    public IReadOnlyDictionary<string, ToolScope> EffectiveScopes
    {
        get
        {
            var result = new Dictionary<string, ToolScope>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in BuiltInScopes.Keys)
            {
                result[name] = GetEffectiveScope(name);
            }

            return result;
        }
    }

    public IReadOnlyCollection<string> ConfirmationRequiredTools => ConfirmationTools;

    public bool IsAllowed(string toolName) => GetEffectiveScope(toolName) != ToolScope.Disabled;

    public bool ConfirmationRequired(string toolName) =>
        _options.RequireConfirmation && ConfirmationTools.Contains(toolName);

    /// <summary>
    /// Returns the effective scope after applying configured restrictions and the
    /// read-only ceiling. Unknown tools default to admin and are therefore hidden
    /// in read-only mode.
    /// </summary>
    public ToolScope GetEffectiveScope(string toolName)
    {
        var builtIn = BuiltInScopes.TryGetValue(toolName, out var known) ? known : ToolScope.Admin;
        var configured = _overrides.TryGetValue(toolName, out var configuredScope)
            ? configuredScope
            : builtIn;

        if (_options.ReadOnly && builtIn != ToolScope.Read)
        {
            return ToolScope.Disabled;
        }

        // Overrides can restrict but cannot elevate a tool above its built-in scope.
        return configured < builtIn ? configured : builtIn;
    }

    public ToolAuthorization Authorize(string toolName, bool confirmed)
    {
        var effective = GetEffectiveScope(toolName);
        if (effective == ToolScope.Disabled)
        {
            var builtIn = BuiltInScopes.TryGetValue(toolName, out var known) ? known : ToolScope.Admin;
            var reason = _options.ReadOnly && builtIn != ToolScope.Read
                ? $"tool '{toolName}' is unavailable because readOnly mode is enabled (it requires '{ToName(builtIn)}' permission)."
                : $"tool '{toolName}' is disabled by the toolPermissions configuration.";
            return ToolAuthorization.Deny(effective, reason);
        }

        var requiresConfirmation = ConfirmationRequired(toolName);
        if (requiresConfirmation && !confirmed)
        {
            return ToolAuthorization.Deny(
                effective,
                $"tool '{toolName}' is destructive and requires confirmation. Re-run the call with \"confirm\": true after reviewing the arguments.",
                requiresConfirmation: true);
        }

        return ToolAuthorization.Allow(effective, requiresConfirmation);
    }

    public static string ToName(ToolScope scope) => scope switch
    {
        ToolScope.Read => "read",
        ToolScope.Write => "write",
        ToolScope.Admin => "admin",
        _ => "disabled",
    };

    private static ToolScope? ParseScope(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "read" or "readonly" or "read-only" => ToolScope.Read,
            "write" or "mutate" or "mutation" => ToolScope.Write,
            "admin" or "administrator" => ToolScope.Admin,
            "disabled" or "disable" or "none" or "off" => ToolScope.Disabled,
            _ => null,
        };
    }

    private static List<string> ParseOverrides(
        string? raw,
        IReadOnlyDictionary<string, ToolScope> builtIn,
        Dictionary<string, ToolScope> target)
    {
        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return warnings;
        }

        var entries = raw.Split([';', ',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var entry in entries)
        {
            var separator = entry.IndexOf('=');
            if (separator <= 0 || separator == entry.Length - 1)
            {
                warnings.Add($"toolPermissions entry '{entry}' is not in the form Tool=scope; ignored.");
                continue;
            }

            var tool = entry[..separator].Trim();
            var scope = ParseScope(entry[(separator + 1)..]);
            if (scope is null)
            {
                warnings.Add($"toolPermissions entry '{entry}' has an unknown scope; use read, write, admin or disabled.");
                continue;
            }

            if (!builtIn.TryGetValue(tool, out var builtInScope))
            {
                warnings.Add($"toolPermissions entry '{entry}' names unknown tool '{tool}'; it will only affect future tools.");
                target[tool] = scope.Value;
                continue;
            }

            if (scope.Value > builtInScope)
            {
                warnings.Add($"toolPermissions entry '{entry}' tries to elevate beyond built-in scope '{ToName(builtInScope)}'; the stricter scope is kept.");
            }

            target[tool] = scope.Value < builtInScope ? scope.Value : builtInScope;
        }

        return warnings;
    }
}


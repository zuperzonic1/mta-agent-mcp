namespace MtaDebugCompanionMcp.Common.Configuration;

/// <summary>
/// Configuration for the Debug Companion bridge. Values are read from
/// appsettings.json and appsettings.local.json (the latter is git-ignored).
/// Every value can also be supplied with the <c>MTA_MCP_</c> environment
/// variable prefix, for example <c>MTA_MCP_readOnly=true</c>.
/// </summary>
public sealed class MtaDebugCompanionOptions
{
    /// <summary>Base address of the MTA server HTTP interface.</summary>
    public string ServerHost { get; init; } = "http://127.0.0.1:22005";

    /// <summary>Value sent in the <c>api-key</c> header to the debugCompanion resource.</summary>
    public string ApiKey { get; init; } = "default";

    /// <summary>
    /// Absolute path to the MTA server's <c>server.log</c>. When empty, GetServerLog
    /// explains how to configure it. It is intentionally not guessed because the
    /// server can live anywhere.
    /// </summary>
    public string? ServerLogPath { get; init; }

    /// <summary>Timeout for calls to the debugCompanion HTTP API.</summary>
    public int RequestTimeoutSeconds { get; init; } = 20;

    /// <summary>
    /// When true, only tools classified as read-only are available. Write and
    /// admin tools are hidden from tools/list and rejected at call time.
    /// </summary>
    public bool ReadOnly { get; init; }

    /// <summary>
    /// Require an explicit <c>"confirm": true</c> argument for destructive tools
    /// (RunCode, RestartResourceSafe, RunClientCode, SendKey and StopResource). Enabled by default.
    /// </summary>
    public bool RequireConfirmation { get; init; } = true;

    /// <summary>
    /// Optional per-tool scope overrides, in the form
    /// <c>"RunCode=disabled;StartResource=read;Screenshot=write"</c>. Scopes are
    /// <c>read</c>, <c>write</c>, <c>admin</c> or <c>disabled</c>. Overrides can
    /// only restrict a tool; read-only mode remains an absolute ceiling.
    /// </summary>
    public string? ToolPermissions { get; init; }

    /// <summary>
    /// Append-only JSONL audit log path. Relative paths are resolved against the
    /// application directory. Defaults to <c>logs/mcp-audit.jsonl</c>.
    /// </summary>
    public string? AuditLogPath { get; init; }

    /// <summary>Disable the audit log entirely (for example in a short-lived test).</summary>
    public bool AuditLogDisabled { get; init; }

    /// <summary>Maximum number of characters of tool arguments written to the audit log.</summary>
    public int AuditMaxArgumentLength { get; init; } = 500;
}

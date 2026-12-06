namespace MtaDebugCompanionMcp.Common.Configuration;

/// <summary>
/// Configuration for the Debug Companion bridge. Values are read from
/// appsettings.json and appsettings.local.json (the latter is git-ignored).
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
}

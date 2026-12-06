using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>
/// MCP tools for inspecting and debugging a running MTA:SA server through the
/// local debugCompanion resource.
/// </summary>
[McpServerToolType]
[Description("Inspect and debug a running MTA:SA server: server/resource status, players, the dev_tracker telemetry feed, logs, screenshots, and arbitrary server-side Lua.")]
public class MtaDebugCompanionTools(
    MtaDebugService debug,
    ServerLogReader serverLog,
    ScreenshotService screenshots)
{
    private const string MtaLogoUrl = "https://wiki.multitheftauto.com/images/thumb/5/58/Mtalogo.png/100px-Mtalogo.png";

    // ------------------------------------------------------------- server

    [McpServerTool(Name = nameof(GetServerStatus), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("Get a one-call health summary of the MTA server: name, uptime, player/max player counts, resource state counts, and game/HTTP ports.")]
    public Task<string> GetServerStatus(CancellationToken cancellationToken = default) =>
        debug.GetServerStatus(cancellationToken);

    [McpServerTool(Name = nameof(GetServerLog), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("Tail the MTA server's text log (server.log) from disk. Requires 'serverLogPath' in appsettings.local.json. Returns the last N lines as plain text.")]
    public Task<string> GetServerLog(int lines = 100, CancellationToken cancellationToken = default) =>
        Task.FromResult(serverLog.ReadTail(lines));

    [McpServerTool(Name = nameof(GetLogs), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("Get MTA's in-memory debug log (script errors, outputDebugString, client debug messages) as a JSON array. 'lines' limits how many of the newest entries are returned.")]
    public Task<string> GetLogs(int lines = 100, CancellationToken cancellationToken = default) =>
        debug.GetLogs(lines, cancellationToken);

    [McpServerTool(Name = nameof(Screenshot), IconSource = MtaLogoUrl)]
    [Description("Capture the MTA:SA game window (gta_sa / 'MTA: San Andreas') to a PNG and return its path, dimensions and size. Useful for checking the rendered game state.")]
    public Task<string> Screenshot() => screenshots.CaptureAsync();

    [McpServerTool(Name = nameof(RunCode), IconSource = MtaLogoUrl, Destructive = true, OpenWorld = true)]
    [Description("""
        Run arbitrary Lua on the MTA server and return its result. To return structured data, wrap the code in an IIFE and return toJSON(...):
        (function() return toJSON({ players = #getElementsByType("player") }) end)()
        This tool can change server state. Prefer the purpose-built tools when one exists. Destructive/admin scope:
        set "confirm": true after reviewing the code. Never put API keys or passwords in code.
        """)]
    public Task<string> RunCode(string? code = null, bool confirm = false, CancellationToken cancellationToken = default) =>
        debug.RunCode(code, cancellationToken);

    // ----------------------------------------------------------- resources

    [McpServerTool(Name = nameof(ListResources), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("List installed resources with their state, type, author and version. Optionally filter by state: running, loaded, stopped or failed.")]
    public Task<string> ListResources(string? state = null, CancellationToken cancellationToken = default) =>
        debug.ListResources(state, cancellationToken);

    [McpServerTool(Name = nameof(GetResourceInfo), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("Get details for one resource by name: state, metadata, last start/stop time, and load failure reason when it failed.")]
    public Task<string> GetResourceInfo(string? name = null, CancellationToken cancellationToken = default) =>
        debug.GetResourceInfo(name, cancellationToken);

    [McpServerTool(Name = nameof(StartResource), IconSource = MtaLogoUrl, Idempotent = true)]
    [Description("Start a resource by name. Reports before/after state and is a no-op when it is already running.")]
    public Task<string> StartResource(string? name = null, CancellationToken cancellationToken = default) =>
        debug.StartResource(name, cancellationToken);

    [McpServerTool(Name = nameof(RestartResource), IconSource = MtaLogoUrl, Destructive = true)]
    [Description("Restart a resource by name. Use after editing its scripts; check GetLogs for errors. Destructive/admin scope: set \"confirm\": true.")]
    public Task<string> RestartResource(string? name = null, bool confirm = false, CancellationToken cancellationToken = default) =>
        debug.RestartResource(name, cancellationToken);

    [McpServerTool(Name = nameof(StopResource), IconSource = MtaLogoUrl, Destructive = true)]
    [Description("Stop a running resource by name. Reports before/after state. Destructive/admin scope: set \"confirm\": true.")]
    public Task<string> StopResource(string? name = null, bool confirm = false, CancellationToken cancellationToken = default) =>
        debug.StopResource(name, cancellationToken);

    // ------------------------------------------------------------- players

    [McpServerTool(Name = nameof(ListPlayers), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("List online players with account, ping, health, armour, team, vehicle, position and speed. Works with zero players online.")]
    public Task<string> ListPlayers(CancellationToken cancellationToken = default) =>
        debug.ListPlayers(cancellationToken);

    [McpServerTool(Name = nameof(GetPlayerInfo), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("Get full details for one online player by exact name, account name or unique name fragment: stats, position, animation, vehicle and recent client telemetry.")]
    public Task<string> GetPlayerInfo(string? player = null, CancellationToken cancellationToken = default) =>
        debug.GetPlayerInfo(player, cancellationToken);

    // ------------------------------------------------------------- tracker

    [McpServerTool(Name = nameof(GetTrackerSnapshot), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("Get the dev_tracker live snapshot: per-player telemetry (position, vehicle, weapon, client FPS/camera) plus the last 100 tracked events.")]
    public Task<string> GetTrackerSnapshot(CancellationToken cancellationToken = default) =>
        debug.GetTrackerSnapshot(cancellationToken);

    [McpServerTool(Name = nameof(GetTrackerHistory), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("Get recent dev_tracker history samples (2-second interval, newest last). Use GetTrackerEvents for the event feed. 'samples' limits the number of samples (1-900).")]
    public Task<string> GetTrackerHistory(int samples = 20, CancellationToken cancellationToken = default) =>
        debug.GetTrackerHistory(samples, cancellationToken);

    [McpServerTool(Name = nameof(GetTrackerEvents), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("Get tracked gameplay events (join, quit, chat, command, damage, spawn, vehicleEnter/Exit, weaponSwitch, pickupHit, markerHit, click, login, logout, elementData). Optionally filter by event type.")]
    public Task<string> GetTrackerEvents(int count = 50, string? eventType = null, CancellationToken cancellationToken = default) =>
        debug.GetTrackerEvents(count, eventType, cancellationToken);
}

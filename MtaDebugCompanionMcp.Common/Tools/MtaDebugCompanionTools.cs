using System.ComponentModel;
using ModelContextProtocol.Protocol;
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

    [McpServerTool(Name = nameof(GetServerStatus), IconSource = MtaLogoUrl)]
    [Description("Get a one-call health summary of the MTA server: name, uptime, player/max player counts, resource state counts, and game/HTTP ports.")]
    public Task<string> GetServerStatus() => debug.GetServerStatus();

    [McpServerTool(Name = nameof(GetServerLog), IconSource = MtaLogoUrl)]
    [Description("Tail the MTA server's text log (server.log) from disk. Requires 'serverLogPath' in appsettings.local.json. Returns the last N lines as plain text.")]
    public Task<string> GetServerLog(int lines = 100) =>
        Task.FromResult(serverLog.ReadTail(lines));

    [McpServerTool(Name = nameof(GetLogs), IconSource = MtaLogoUrl)]
    [Description("Get MTA's in-memory debug log (script errors, outputDebugString, client debug messages) as a JSON array. 'lines' limits how many of the newest entries are returned.")]
    public Task<string> GetLogs(int lines = 100) => debug.GetLogs(lines);

    [McpServerTool(Name = nameof(Screenshot), IconSource = MtaLogoUrl)]
    [Description("""
        Capture the MTA:SA game client window and return it as a PNG image content block plus a text summary (saved path, dimensions, byte size, captured window).
        The window is restored and focused by default so the game renders before capture. Arguments: focus (default true), windowTitle (default "MTA: San Andreas"), processName (default "gta_sa"), delayMs (0-2000, default 150).
        Returns an actionable error when MTA is not running, the window is minimized and focus=false, or the capture is blocked.
        """)]
    public async Task<CallToolResult> Screenshot(
        bool focus = true,
        string windowTitle = ScreenshotService.DefaultWindowTitle,
        string processName = ScreenshotService.DefaultProcessName,
        int delayMs = ScreenshotService.DefaultDelayMs,
        CancellationToken cancellationToken = default)
    {
        var result = await screenshots.CaptureAsync(
            new ScreenshotRequest
            {
                Focus = focus,
                WindowTitle = windowTitle,
                ProcessName = processName,
                DelayMs = delayMs
            },
            cancellationToken);

        var content = new List<ContentBlock>
        {
            new TextContentBlock { Text = result.Message }
        };

        if (result.Success && result.PngBytes is { Length: > 0 } png)
        {
            content.Add(ImageContentBlock.FromBytes(png, "image/png"));
        }

        return new CallToolResult
        {
            Content = content,
            IsError = result.Success ? null : true
        };
    }

    [McpServerTool(Name = nameof(RunCode), IconSource = MtaLogoUrl)]
    [Description("""
        Run arbitrary Lua on the MTA server and return its result. To return structured data, wrap the code in an IIFE and return toJSON(...):
        (function() return toJSON({ players = #getElementsByType("player") }) end)()
        This tool can change server state; prefer the purpose-built tools when one exists.
        """)]
    public Task<string> RunCode(string? code = null) => debug.RunCode(code);

    // ----------------------------------------------------------- resources

    [McpServerTool(Name = nameof(ListResources), IconSource = MtaLogoUrl)]
    [Description("List installed resources with their state, type, author and version. Optionally filter by state: running, loaded, stopped or failed.")]
    public Task<string> ListResources(string? state = null) => debug.ListResources(state);

    [McpServerTool(Name = nameof(GetResourceInfo), IconSource = MtaLogoUrl)]
    [Description("Get details for one resource by name: state, metadata, last start/stop time, and load failure reason when it failed.")]
    public Task<string> GetResourceInfo(string? name = null) => debug.GetResourceInfo(name);

    [McpServerTool(Name = nameof(StartResource), IconSource = MtaLogoUrl)]
    [Description("Start a resource by name. Reports before/after state and is a no-op when it is already running.")]
    public Task<string> StartResource(string? name = null) => debug.StartResource(name);

    [McpServerTool(Name = nameof(RestartResource), IconSource = MtaLogoUrl)]
    [Description("Restart a resource by name. Use after editing its scripts; check GetLogs for errors.")]
    public Task<string> RestartResource(string? name = null) => debug.RestartResource(name);

    [McpServerTool(Name = nameof(StopResource), IconSource = MtaLogoUrl)]
    [Description("Stop a running resource by name. Reports before/after state.")]
    public Task<string> StopResource(string? name = null) => debug.StopResource(name);

    // ------------------------------------------------------------- players

    [McpServerTool(Name = nameof(ListPlayers), IconSource = MtaLogoUrl)]
    [Description("List online players with account, ping, health, armour, team, vehicle, position and speed. Works with zero players online.")]
    public Task<string> ListPlayers() => debug.ListPlayers();

    [McpServerTool(Name = nameof(GetPlayerInfo), IconSource = MtaLogoUrl)]
    [Description("Get full details for one online player by exact name, account name or unique name fragment: stats, position, animation, vehicle and recent client telemetry.")]
    public Task<string> GetPlayerInfo(string? player = null) => debug.GetPlayerInfo(player);

    // ------------------------------------------------------------- tracker

    [McpServerTool(Name = nameof(GetTrackerSnapshot), IconSource = MtaLogoUrl)]
    [Description("Get the dev_tracker live snapshot: per-player telemetry (position, vehicle, weapon, client FPS/camera) plus the last 100 tracked events.")]
    public Task<string> GetTrackerSnapshot() => debug.GetTrackerSnapshot();

    [McpServerTool(Name = nameof(GetTrackerHistory), IconSource = MtaLogoUrl)]
    [Description("Get recent dev_tracker history samples (2-second interval, newest last). Use GetTrackerEvents for the event feed. 'samples' limits the number of samples (1-900).")]
    public Task<string> GetTrackerHistory(int samples = 20) => debug.GetTrackerHistory(samples);

    [McpServerTool(Name = nameof(GetTrackerEvents), IconSource = MtaLogoUrl)]
    [Description("Get tracked gameplay events (join, quit, chat, command, damage, spawn, vehicleEnter/Exit, weaponSwitch, pickupHit, markerHit, click, login, logout, elementData). Optionally filter by event type.")]
    public Task<string> GetTrackerEvents(int count = 50, string? eventType = null) =>
        debug.GetTrackerEvents(count, eventType);
}

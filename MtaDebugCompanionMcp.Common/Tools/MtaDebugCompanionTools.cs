using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Contracts;
using MtaDebugCompanionMcp.Common.Models;
using MtaDebugCompanionMcp.Common.Services;
using ListResourcesResult = MtaDebugCompanionMcp.Common.Models.ListResourcesResult;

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

    [McpServerTool(
        Name = nameof(GetServerStatus),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ServerStatusResult))]
    [Description("Get a one-call health summary of the MTA server: name, uptime, player/max player counts, resource state counts, and game/HTTP ports.")]
    public Task<CallToolResult> GetServerStatus(CancellationToken cancellationToken = default) =>
        TextResult(debug.GetServerStatusAsync(cancellationToken));

    [McpServerTool(
        Name = nameof(GetServerLog),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ServerLogResult))]
    [Description("Tail the MTA server's text log (server.log) from disk. Requires 'serverLogPath' in appsettings.local.json. 'lines' is the page size (default 100, 1-2000); pass the returned page.prevCursor/nextCursor to walk the 2 MiB tail window.")]
    public Task<CallToolResult> GetServerLog(
        int lines = 100,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        var result = serverLog.ReadPage(lines, cursor, cancellationToken);
        var text = !result.Ok
            ? ToolResults.ErrorText(result)
            : result.Lines is { Count: > 0 }
                ? string.Join('\n', result.Lines)
                : "(server.log is empty)";
        return Task.FromResult(ToolResults.ToCallToolResult(result, text));
    }

    [McpServerTool(
        Name = nameof(GetLogs),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(DebugLogsResult))]
    [Description("Get MTA's in-memory debug log (script errors, outputDebugString, client debug messages). 'lines' is the page size (default 100, 1-100); the text fallback stays a JSON array. Use page.prevCursor/nextCursor to page through the cache.")]
    public async Task<CallToolResult> GetLogs(
        int lines = 100,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        var result = await debug.GetLogsAsync(lines, cursor, cancellationToken);
        var text = result.Ok
            ? ToolResults.ArrayText(result.Entries)
            : ToolResults.ErrorText(result);
        return ToolResults.ToCallToolResult(result, text);
    }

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

    [McpServerTool(
        Name = nameof(RunCode),
        IconSource = MtaLogoUrl,
        ReadOnly = false,
        Destructive = true,
        Idempotent = false,
        OpenWorld = true,
        UseStructuredContent = true,
        OutputSchemaType = typeof(RunCodeResult))]
    [Description("""
        Run arbitrary Lua on the MTA server and return its result. To return structured data, wrap the code in an IIFE and return toJSON(...):
        (function() return toJSON({ players = #getElementsByType("player") }) end)()
        This tool can change server state; prefer the purpose-built tools when one exists. Cancellation and progress notifications are supported.
        """)]
    public async Task<CallToolResult> RunCode(
        string? code = null,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(new ProgressNotificationValue
        {
            Progress = 0,
            Total = 2,
            Message = "Running server-side Lua"
        });

        var result = await debug.RunCodeAsync(code, cancellationToken);

        progress?.Report(new ProgressNotificationValue
        {
            Progress = 2,
            Total = 2,
            Message = result.Ok ? "Completed" : "Failed"
        });

        var text = result.Ok
            ? result.Output ?? string.Empty
            : ToolResults.ErrorText(result);
        return ToolResults.ToCallToolResult(result, text);
    }

    // ----------------------------------------------------------- resources

    [McpServerTool(
        Name = nameof(ListResources),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ListResourcesResult))]
    [Description("List installed resources with their state, type, author and version. Optionally filter by state: running, loaded, stopped or failed. 'limit' is the page size (default 500, 1-500); use page.nextCursor/prevCursor to page.")]
    public Task<CallToolResult> ListResources(
        string? state = null,
        int limit = MtaDebugService.DefaultResourceLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        TextResult(debug.ListResourcesAsync(state, limit, cursor, cancellationToken));

    [McpServerTool(
        Name = nameof(GetResourceInfo),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(GetResourceInfoResult))]
    [Description("Get details for one resource by name: state, metadata, last start/stop time, and load failure reason when it failed.")]
    public Task<CallToolResult> GetResourceInfo(
        string? name = null,
        CancellationToken cancellationToken = default) =>
        TextResult(debug.GetResourceInfoAsync(name, cancellationToken));

    [McpServerTool(
        Name = nameof(StartResource),
        IconSource = MtaLogoUrl,
        ReadOnly = false,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ResourceActionResult))]
    [Description("Start a resource by name. Reports before/after state and is a no-op when it is already running. Cancellation and progress notifications are supported.")]
    public async Task<CallToolResult> StartResource(
        string? name = null,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(ResourceProgress("Starting resource", 0));
        var result = await debug.StartResourceAsync(name, cancellationToken);
        progress?.Report(ResourceProgress(result.Ok ? "Completed" : "Failed", 2));
        return ResourceText(result);
    }

    [McpServerTool(
        Name = nameof(RestartResource),
        IconSource = MtaLogoUrl,
        ReadOnly = false,
        Destructive = true,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ResourceActionResult))]
    [Description("Restart a resource by name. Use after editing its scripts; check GetLogs for errors. Cancellation and progress notifications are supported.")]
    public async Task<CallToolResult> RestartResource(
        string? name = null,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(ResourceProgress("Restarting resource", 0));
        var result = await debug.RestartResourceAsync(name, cancellationToken);
        progress?.Report(ResourceProgress(result.Ok ? "Completed" : "Failed", 2));
        return ResourceText(result);
    }

    [McpServerTool(
        Name = nameof(StopResource),
        IconSource = MtaLogoUrl,
        ReadOnly = false,
        Destructive = true,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ResourceActionResult))]
    [Description("Stop a running resource by name. Reports before/after state. Cancellation and progress notifications are supported.")]
    public async Task<CallToolResult> StopResource(
        string? name = null,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(ResourceProgress("Stopping resource", 0));
        var result = await debug.StopResourceAsync(name, cancellationToken);
        progress?.Report(ResourceProgress(result.Ok ? "Completed" : "Failed", 2));
        return ResourceText(result);
    }

    // ------------------------------------------------------------- players

    [McpServerTool(
        Name = nameof(ListPlayers),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ListPlayersResult))]
    [Description("List online players with account, ping, health, armour, team, vehicle, position and speed. Works with zero players online. 'limit' is the page size (default 100, 1-500); use page cursors to page.")]
    public Task<CallToolResult> ListPlayers(
        int limit = MtaDebugService.DefaultPlayerLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        TextResult(debug.ListPlayersAsync(limit, cursor, cancellationToken));

    [McpServerTool(
        Name = nameof(GetPlayerInfo),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(GetPlayerInfoResult))]
    [Description("Get full details for one online player by exact name, account name or unique name fragment: stats, position, animation, vehicle and recent client telemetry.")]
    public Task<CallToolResult> GetPlayerInfo(
        string? player = null,
        CancellationToken cancellationToken = default) =>
        TextResult(debug.GetPlayerInfoAsync(player, cancellationToken));

    // ------------------------------------------------------------- tracker

    [McpServerTool(
        Name = nameof(GetTrackerSnapshot),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(TrackerSnapshotResult))]
    [Description("Get the dev_tracker live snapshot: per-player telemetry (position, vehicle, weapon, client FPS/camera) plus the last 100 tracked events.")]
    public Task<CallToolResult> GetTrackerSnapshot(CancellationToken cancellationToken = default) =>
        TextResult(debug.GetTrackerSnapshotAsync(cancellationToken));

    [McpServerTool(
        Name = nameof(GetTrackerHistory),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(TrackerHistoryResult))]
    [Description("Get recent dev_tracker history samples (2-second interval, newest last). 'samples' is the page size (default 20, 1-900); omit the cursor for the newest page or use page.prevCursor/nextCursor.")]
    public Task<CallToolResult> GetTrackerHistory(
        int samples = MtaDebugService.DefaultTrackerSamples,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        TextResult(debug.GetTrackerHistoryAsync(samples, cursor, cancellationToken));

    [McpServerTool(
        Name = nameof(GetTrackerEvents),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(TrackerEventsResult))]
    [Description("Get tracked gameplay events (join, quit, chat, command, damage, spawn, vehicleEnter/Exit, weaponSwitch, pickupHit, markerHit, click, login, logout, elementData). Optionally filter by event type. 'count' is the page size (default 50, 1-500); omit the cursor for the newest page or use page cursors.")]
    public Task<CallToolResult> GetTrackerEvents(
        int count = MtaDebugService.DefaultTrackerEvents,
        string? eventType = null,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        TextResult(debug.GetTrackerEventsAsync(count, eventType, cursor, cancellationToken));

    // ------------------------------------------------------------- helpers

    private static async Task<CallToolResult> TextResult<T>(Task<T> pending) where T : ToolResult
    {
        var result = await pending;
        return ToolResults.ToCallToolResult(result);
    }

    private static CallToolResult ResourceText(ResourceActionResult result) =>
        ToolResults.ToCallToolResult(
            result,
            result.Ok ? result.ToLegacyText() : ToolResults.ErrorText(result));

    private static ProgressNotificationValue ResourceProgress(string message, float progress) =>
        new()
        {
            Progress = progress,
            Total = 2,
            Message = message
        };
}

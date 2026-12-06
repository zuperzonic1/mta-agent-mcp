using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>
/// MCP tools for inspecting and driving one connected MTA:SA client through
/// the client half of the debugCompanion resource.
/// </summary>
[McpServerToolType]
[Description("Debug one connected MTA:SA player client: run client-side Lua, inspect UI/game state, and send guarded keyboard/ped controls. ClickUI is documented as unavailable because MTA has no safe synthetic mouse-click API.")]
public class MtaClientDebugTools(MtaClientDebugService clientDebug)
{
    private const string MtaLogoUrl = "https://wiki.multitheftauto.com/images/thumb/5/58/Mtalogo.png/100px-Mtalogo.png";

    [McpServerTool(Name = nameof(RunClientCode), IconSource = MtaLogoUrl)]
    [Description("""
        Run arbitrary Lua on one online player's MTA client and return its result.
        The debugCompanion client script executes it and the MCP polls a correlated answer, so a loading or frozen client
        returns a clear timeout instead of hanging. Return structured data with an IIFE and toJSON(...):
        (function() return toJSON({ player = getPlayerName(localPlayer) }) end)()
        Client code runs with that client's privileges and can change client/UI state.
        """)]
    public Task<string> RunClientCode(string? player = null, string? code = null, int timeoutMs = 5000) =>
        clientDebug.RunClientCode(player, code, timeoutMs);

    [McpServerTool(Name = nameof(GetClientState), IconSource = MtaLogoUrl)]
    [Description("""
        Get generic client-side state for one online player, useful for testing UI and gameplay:
        interior/dimension, position/rotation/velocity, health/armour, dead/ducked/onGround/moveState, downed element
        data when present, screen size, camera position/target/roll/FOV, weapon/ammo, HUD component visibility, cursor,
        vehicle and ped control states. Optional values are omitted when the client cannot provide them.
        """)]
    public Task<string> GetClientState(string? player = null) => clientDebug.GetClientState(player);

    [McpServerTool(Name = nameof(SendKey), IconSource = MtaLogoUrl)]
    [Description("""
        Press and release one MTA ped control on a player's client as a guarded test helper. downMs defaults to 120 and
        is clamped to 1-5000; the client auto-releases the control and the tool waits for that release window.
        Shortcuts: w/up, s/down, a, d, space, shift, ctrl, mouse1, mouse2, q. Direct control names such as 'forwards',
        'jump' and 'fire' are also accepted. enter_exit and non-working radio controls are rejected.
        """)]
    public Task<string> SendKey(string? player = null, string? key = null, int downMs = 120) =>
        clientDebug.SendKey(player, key, downMs);

    [McpServerTool(Name = nameof(ClickUI), IconSource = MtaLogoUrl)]
    [Description("""
        Not available. MTA:SA has no safe client API to synthesize a mouse click at arbitrary screen coordinates; faking
        onClientGUIClick would bypass input handling. This tool always returns an explanation with alternatives
        (RunClientCode for a target handler/export, or SendKey for keyboard controls).
        """)]
    public Task<string> ClickUI(string? player = null, int screenX = 0, int screenY = 0) =>
        Task.FromResult(MtaClientDebugService.ClickUI(player, screenX, screenY));
}

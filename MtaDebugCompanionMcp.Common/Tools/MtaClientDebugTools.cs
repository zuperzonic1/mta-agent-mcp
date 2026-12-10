using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>
/// MCP tools for inspecting and driving one connected MTA:SA client through
/// the client half of the debugCompanion resource.
/// </summary>
[McpServerToolType]
[Description("Debug one connected MTA:SA player client: run client-side Lua, inspect UI/game state, and send guarded keyboard/ped controls.")]
public class MtaClientDebugTools(MtaClientDebugService clientDebug)
{
    private const string MtaLogoUrl = "https://wiki.multitheftauto.com/images/thumb/5/58/Mtalogo.png/100px-Mtalogo.png";

    [McpServerTool(Name = nameof(RunClientCode), IconSource = MtaLogoUrl, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("""
        Run arbitrary Lua on one online player's MTA client and return its result.
        The debugCompanion client script executes it and the MCP polls a correlated answer, so a loading or frozen client
        returns a clear timeout instead of hanging. Return structured data with an IIFE and toJSON(...):
        (function() return toJSON({ player = getPlayerName(localPlayer) }) end)()
        Client code runs with that client's privileges and can change client/UI state.
        """)]
    public Task<string> RunClientCode(string? player = null, string? code = null, int timeoutMs = 5000, bool confirm = false) =>
        clientDebug.RunClientCode(player, code, timeoutMs);

    [McpServerTool(Name = nameof(GetClientState), IconSource = MtaLogoUrl, ReadOnly = true, Destructive = false, Idempotent = true)]
    [Description("""
        Get generic client-side state for one online player, useful for testing UI and gameplay:
        interior/dimension, position/rotation/velocity, health/armour, dead/ducked/onGround/moveState, downed element
        data when present, screen size, camera position/target/roll/FOV, weapon/ammo, HUD component visibility, cursor,
        vehicle and ped control states. Optional values are omitted when the client cannot provide them.
        """)]
    public Task<string> GetClientState(string? player = null) => clientDebug.GetClientState(player);

    [McpServerTool(Name = nameof(GetGuiTree), IconSource = MtaLogoUrl, ReadOnly = true, Destructive = false, Idempotent = true)]
    [Description("""
        Read the connected player's GUI tree as JSON: screen size and every visible MTA GUI element
        with type, text, absolute position/size, visibility, enabled state, alpha, font and parent.
        Use this to verify layouts, clipping and whether the right window is open. Set includeHidden=true
        to include invisible elements. Read-only; does not click or change the client.
        """)]
    public Task<string> GetGuiTree(string? player = null, bool includeHidden = false) =>
        clientDebug.GetGuiTree(player, includeHidden);

    [McpServerTool(Name = nameof(ClickGuiElement), IconSource = MtaLogoUrl, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("""
        Click a visible, enabled MTA GUI element on a player's client. Select it by element ID from GetGuiTree,
        or by its exact label text. Uses MTA's simulated mouse click when available and falls back to the normal
        onClientGUIClick event. Returns the resolved element, screen rectangle, cursor position and click method.
        This is a UI test helper; it can trigger the same action as a real click.
        """)]
    public Task<string> ClickGuiElement(string? player = null, string? element = null, string? button = "left") =>
        clientDebug.ClickGuiElement(player, element, button ?? "left");

    [McpServerTool(Name = nameof(SetGuiText), IconSource = MtaLogoUrl, ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("""
        Set the text of one MTA GUI element on a player's client, selected by element ID or exact current label.
        Useful for filling gui-edit controls and testing validation. Returns the old and new text, element ID and type.
        """)]
    public Task<string> SetGuiText(string? player = null, string? element = null, string? text = "") =>
        clientDebug.SetGuiText(player, element, text);

    [McpServerTool(Name = nameof(ScrollGuiElement), IconSource = MtaLogoUrl, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("""
        Scroll an MTA gui-scrollpane by a percentage delta (negative up, positive down). Select it by element ID
        from GetGuiTree. Returns the before/after vertical scroll position. Fails clearly if the element is not
        a scroll pane. This is the deterministic alternative to raw mouse-wheel events.
        """)]
    public Task<string> ScrollGuiElement(string? player = null, string? element = null, int amount = 10) =>
        clientDebug.ScrollGuiElement(player, element, amount);

    [McpServerTool(Name = nameof(SendKey), IconSource = MtaLogoUrl, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("""
        Press and release one MTA ped control on a player's client as a guarded test helper. downMs defaults to 120 and
        is clamped to 1-5000; the client auto-releases the control and the tool waits for that release window.
        Shortcuts: w/up, s/down, a, d, space, shift, ctrl, mouse1, mouse2, q. Direct control names such as 'forwards',
        'jump' and 'fire' are also accepted. enter_exit and non-working radio controls are rejected.
        """)]
    public Task<string> SendKey(string? player = null, string? key = null, int downMs = 120, bool confirm = false) =>
        clientDebug.SendKey(player, key, downMs);
}


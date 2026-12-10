using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using MtaDebugCompanionMcp.Common.Clients;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Client-side debugging through the correlated debugCompanion client bridge.
/// A request starts immediately on the MTA server; the MCP then polls for the
/// answer, so a loading or frozen game client cannot block the HTTP call.
/// </summary>
public sealed partial class MtaClientDebugService(MtaServerDebugClient client)
{
    private const int DefaultTimeoutMs = 5000;
    private const int MinTimeoutMs = 250;
    private const int MaxTimeoutMs = 30000;
    private const int PollIntervalMs = 150;
    private const int McpDeadlineGraceMs = 1000;
    private const string ResultPrefix = "Command results: ";
    private const string StringSuffix = " [string]";

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Dictionary<string, string> KeyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["w"] = "forwards",
        ["up"] = "forwards",
        ["s"] = "backwards",
        ["down"] = "backwards",
        ["a"] = "left",
        ["d"] = "right",
        ["space"] = "jump",
        ["shift"] = "sprint",
        ["lshift"] = "sprint",
        ["ctrl"] = "crouch",
        ["control"] = "crouch",
        ["lctrl"] = "crouch",
        ["mouse1"] = "fire",
        ["lmb"] = "fire",
        ["leftmouse"] = "fire",
        ["mouse2"] = "aim_weapon",
        ["rmb"] = "aim_weapon",
        ["rightmouse"] = "aim_weapon",
        ["q"] = "previous_weapon"
    };

    // enter_exit / enter_passenger cannot be driven with setPedControlState on a
    // ped, and radio_next / radio_previous are documented as non-working.
    private static readonly HashSet<string> Controls = new(StringComparer.OrdinalIgnoreCase)
    {
        "fire", "aim_weapon", "next_weapon", "previous_weapon",
        "forwards", "backwards", "left", "right",
        "zoom_in", "zoom_out", "change_camera", "jump", "sprint",
        "look_behind", "crouch", "action", "walk",
        "conversation_yes", "conversation_no",
        "group_control_forwards", "group_control_back",
        "vehicle_fire", "vehicle_secondary_fire", "vehicle_left", "vehicle_right",
        "steer_forward", "steer_back", "accelerate", "brake_reverse",
        "radio_user_track_skip", "horn", "sub_mission", "handbrake",
        "vehicle_look_left", "vehicle_look_right", "vehicle_look_behind", "vehicle_mouse_look",
        "special_control_left", "special_control_right", "special_control_down", "special_control_up"
    };

    public async Task<string> RunClientCode(string? player, string? code, int timeoutMs = DefaultTimeoutMs)
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return "Error: player is required (online player name, account name, or unique name fragment).";
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return "Error: code is required.";
        }

        var timeout = NormalizeTimeout(timeoutMs);
        return await ExecuteAsync(player.Trim(), code, timeout);
    }

    public async Task<string> GetClientState(string? player)
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return "Error: player is required (online player name, account name, or unique name fragment).";
        }

        return await ExecuteAsync(player.Trim(), ClientStateLua, DefaultTimeoutMs);
    }

    public async Task<string> GetClientConsole(string? player, int lines = 50)
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return "Error: player is required (online player name, account name, or unique name fragment).";
        }

        var limit = Math.Clamp(lines, 1, 200);
        return await ExecuteAsync(
            player.Trim(),
            $"toJSON({{ lines = getClientConsole({limit}) }})",
            DefaultTimeoutMs);
    }

    public async Task<string> GetGuiTree(string? player, bool includeHidden = false)
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return "Error: player is required (online player name, account name, or unique name fragment).";
        }

        return await ExecuteAsync(player.Trim(), GuiTreeLua(includeHidden), DefaultTimeoutMs);
    }

    public async Task<string> ClickGuiElement(string? player, string? element, string button = "left")
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return "Error: player is required (online player name, account name, or unique name fragment).";
        }

        if (string.IsNullOrWhiteSpace(element))
        {
            return "Error: element is required (GUI element ID from GetGuiTree, or exact label text).";
        }

        var normalizedButton = button?.Trim().ToLowerInvariant() switch
        {
            "right" => "right",
            "middle" => "middle",
            _ => "left"
        };

        return await ExecuteAsync(player.Trim(), ClickGuiLua(element.Trim(), normalizedButton), DefaultTimeoutMs);
    }

    public async Task<string> SetGuiText(string? player, string? element, string? text)
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return "Error: player is required (online player name, account name, or unique name fragment).";
        }

        if (string.IsNullOrWhiteSpace(element))
        {
            return "Error: element is required (GUI element ID from GetGuiTree, or exact label text).";
        }

        return await ExecuteAsync(player.Trim(), SetGuiTextLua(element.Trim(), text ?? string.Empty), DefaultTimeoutMs);
    }

    public async Task<string> ScrollGuiElement(string? player, string? element, int amount = 10)
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return "Error: player is required (online player name, account name, or unique name fragment).";
        }

        if (string.IsNullOrWhiteSpace(element))
        {
            return "Error: element is required (GUI scroll-pane element ID from GetGuiTree).";
        }

        return await ExecuteAsync(player.Trim(), ScrollGuiLua(element.Trim(), Math.Clamp(amount, -100, 100)), DefaultTimeoutMs);
    }

    public async Task<string> SendKey(string? player, string? key, int downMs = 120)
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return "Error: player is required (online player name, account name, or unique name fragment).";
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return "Error: key is required. " + SupportedKeysMessage;
        }

        var control = ResolveControl(key.Trim());
        if (control is null)
        {
            return $"Error: unsupported key '{key.Trim()}'. {SupportedKeysMessage}";
        }

        var duration = Math.Clamp(downMs <= 0 ? 120 : downMs, 1, 5000);
        var timeout = Math.Max(DefaultTimeoutMs, duration + 2500);
        var result = await ExecuteAsync(player.Trim(), SendKeyLua(control, duration), timeout);

        if (IsError(result))
        {
            return result;
        }

        var payload = TryParsePayload(result);
        if (payload is { } value &&
            value.TryGetProperty("ok", out var ok) &&
            ok.ValueKind == JsonValueKind.False)
        {
            var error = GetString(value, "error") ?? "the control could not be set";
            return $"Error: failed to press '{key.Trim()}' on '{player.Trim()}': {error}.";
        }

        // Let the client-side setTimer release the control before the tool
        // returns, so a following action does not run while the key is down.
        await Task.Delay(duration + 50).ConfigureAwait(false);
        return result;
    }


    // ------------------------------------------------------------ execution

    private async Task<string> ExecuteAsync(string player, string code, int timeoutMs)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeoutMs + 3000));
        var total = Stopwatch.StartNew();

        try
        {
            var startRaw = await client.RunClientCode(player, code, timeoutMs, deadline.Token);
            if (IsError(startRaw))
            {
                return WithDeploymentHint(startRaw);
            }

            var start = TryParsePayload(startRaw);
            if (start is not { } startRoot)
            {
                return Unexpected("start", startRaw);
            }

            if (!startRoot.TryGetProperty("ok", out var okElement) ||
                (okElement.ValueKind != JsonValueKind.True && okElement.ValueKind != JsonValueKind.False))
            {
                return Unexpected("start", startRaw);
            }

            if (okElement.ValueKind == JsonValueKind.False)
            {
                return FormatStartError(player, startRoot, startRaw);
            }

            var requestId = GetString(startRoot, "requestId");
            if (string.IsNullOrWhiteSpace(requestId))
            {
                return Unexpected("start (missing requestId)", startRaw);
            }

            var resolvedPlayer = GetString(startRoot, "player") ?? player;

            while (true)
            {
                if (total.ElapsedMilliseconds >= timeoutMs + McpDeadlineGraceMs)
                {
                    return ClientTimeout(resolvedPlayer, requestId, timeoutMs, mcpDeadline: true);
                }

                var pollRaw = await client.GetClientResponse(requestId, deadline.Token);
                if (IsError(pollRaw))
                {
                    return WithDeploymentHint(pollRaw);
                }

                var poll = TryParsePayload(pollRaw);
                if (poll is not { } pollRoot)
                {
                    return Unexpected("poll", pollRaw);
                }

                var status = GetString(pollRoot, "status");
                switch (status)
                {
                    case "done":
                    {
                        var success = GetBool(pollRoot, "success");
                        if (success)
                        {
                            return CleanClientOutput(GetString(pollRoot, "result") ?? string.Empty);
                        }

                        var error = GetString(pollRoot, "error") ?? "client-side execution failed";
                        return $"Error: client-side Lua failed on '{resolvedPlayer}': {error}";
                    }

                    case "timeout":
                        return ClientTimeout(resolvedPlayer, requestId, timeoutMs, mcpDeadline: false);

                    case "unknown":
                        return
                            $"Error: client request '{requestId}' was not found or expired before an answer arrived. " +
                            "The debugCompanion resource may have been restarted; retry the call.";

                    case "pending":
                        break;

                    default:
                        return Unexpected("poll (unknown status)", pollRaw);
                }

                var remaining = timeoutMs + McpDeadlineGraceMs - (int)total.ElapsedMilliseconds;
                if (remaining <= 0)
                {
                    return ClientTimeout(resolvedPlayer, requestId, timeoutMs, mcpDeadline: true);
                }

                await Task.Delay(Math.Min(PollIntervalMs, remaining), deadline.Token);
            }
        }
        catch (OperationCanceledException)
        {
            return ClientTimeout(player, null, timeoutMs, mcpDeadline: true);
        }
    }

    private static string FormatStartError(string query, JsonElement root, string raw)
    {
        var error = GetString(root, "error") ?? "unknown_error";
        var resolvedPlayer = GetString(root, "player") ?? query;

        return error switch
        {
            "player_not_found" => PlayerNotFound(query, root),
            "player_not_loaded" =>
                $"Error: player '{resolvedPlayer}' is still loading; wait until the player has spawned and try again.",
            "code_required" => "Error: code is required.",
            "request_id_required" => "Error: requestId is required.",
            _ => $"Error: debugCompanion could not start a client request: {error}. {Truncate(raw)}"
        };
    }

    private static string PlayerNotFound(string query, JsonElement root)
    {
        var online = GetStrings(root, "online");
        if (online.Count == 0)
        {
            return $"Error: player '{query}' is not online. No players are currently connected.";
        }

        return $"Error: player '{query}' is not online. Online players: {string.Join(", ", online)}.";
    }

    private static string ClientTimeout(string player, string? requestId, int timeoutMs, bool mcpDeadline)
    {
        var id = string.IsNullOrEmpty(requestId) ? string.Empty : $" (request {requestId})";
        var budget = mcpDeadline
            ? $"{timeoutMs + McpDeadlineGraceMs} ms (MCP deadline; requested client timeout {timeoutMs} ms)"
            : $"{timeoutMs} ms";

        return
            $"Error: client '{player}' did not answer{id} within {budget}. The client may be loading, frozen, or disconnected; " +
            "make sure the updated debugCompanion client script is deployed and the resource is running. No result was fabricated.";
    }

    private static string WithDeploymentHint(string error) =>
        error.Contains("HTTP 404", StringComparison.OrdinalIgnoreCase)
            ? error + " The deployed debugCompanion resource may be outdated; copy Resources/debugCompanion to the server and restart the resource."
            : error;

    private static string Unexpected(string stage, string raw) =>
        $"Error: unexpected response from debugCompanion while handling {stage}: {Truncate(raw)}";

    // ------------------------------------------------------------- key helpers

    private static string? ResolveControl(string key)
    {
        if (KeyAliases.TryGetValue(key, out var alias))
        {
            return alias;
        }

        return Controls.Contains(key) ? key.ToLowerInvariant() : null;
    }

    private static int NormalizeTimeout(int timeoutMs) =>
        Math.Clamp(timeoutMs <= 0 ? DefaultTimeoutMs : timeoutMs, MinTimeoutMs, MaxTimeoutMs);

    private const string SupportedKeysMessage =
        "Use a control name (for example 'forwards', 'jump', 'fire') or a shortcut: w/up, s/down, a, d, space, shift, " +
        "ctrl, mouse1, mouse2, q. Keys are held for downMs (default 120, clamped 1-5000) and then released.";

    // -------------------------------------------------------------- JSON/text

    private static JsonElement? TryParsePayload(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            return Normalize(document.RootElement).Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsError(string text)
    {
        var trimmed = text.TrimStart();
        return trimmed.StartsWith("Error:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Unauthorised", StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool GetBool(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private static List<string> GetStrings(JsonElement element, string property)
    {
        var values = new List<string>();
        if (!element.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return values;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } value)
            {
                values.Add(value);
            }
        }

        return values;
    }

    private static string CleanClientOutput(string raw)
    {
        var payload = ExtractRunPayload(raw) ?? raw;

        var match = SingleResultPattern().Match(payload);
        if (match.Success)
        {
            payload = match.Groups["value"].Value;
        }

        return TryPrettyJson(payload) ?? payload;
    }

    /// <summary>
    /// The client bridge mirrors httpRun's <c>Command results: value [type]</c>
    /// envelope. Strip only that envelope; multiple return values stay intact.
    /// </summary>
    private static string? ExtractRunPayload(string raw)
    {
        if (!raw.StartsWith(ResultPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var payload = raw[ResultPrefix.Length..];
        return payload.EndsWith(StringSuffix, StringComparison.Ordinal)
            ? payload[..^StringSuffix.Length]
            : payload;
    }

    private static string? TryPrettyJson(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length < 2 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            return JsonSerializer.Serialize(Normalize(document.RootElement), PrettyJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>MTA's toJSON wraps its argument in one outer array.</summary>
    private static JsonElement Normalize(JsonElement root) =>
        root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 1 ? root[0] : root;

    private static string Truncate(string value) =>
        value.Length <= 1000 ? value : value[..1000] + "…";

    private static string LuaQuote(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\0':
                    break;
                default:
                    builder.Append(character);
                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    // ------------------------------------------------------------ Lua source

    private static string SendKeyLua(string control, int downMs) =>
        $$"""
        (function(control, downMs)
            local before = nil
            if type(getPedControlState) == "function" then
                local ok, value = pcall(getPedControlState, localPlayer, control)
                if ok then before = value end
            end

            if type(setPedControlState) ~= "function" then
                return toJSON({ ok = false, control = control, error = "setPedControlState is not available on this client" })
            end

            local setOk, setResult = pcall(setPedControlState, localPlayer, control, true)
            if not setOk or setResult == false then
                return toJSON({ ok = false, control = control, error = tostring(setResult or "setPedControlState failed") })
            end

            setTimer(function()
                pcall(setPedControlState, localPlayer, control, false)
            end, downMs, 1)

            return toJSON({
                ok = true,
                control = control,
                wasPressed = before,
                downMs = downMs,
                releaseScheduled = true
            })
        end)({{LuaQuote(control)}}, {{downMs}})
        """;

    private const string ClientStateLua = """
        (function()
            local function call(fn, ...)
                if type(fn) ~= "function" then
                    return nil
                end

                local ok, value = pcall(fn, ...)
                if not ok then
                    return nil
                end

                return value
            end

            local function vec(fn, element)
                if type(fn) ~= "function" then
                    return nil
                end

                local ok, x, y, z = pcall(fn, element)
                if not ok then
                    return nil
                end

                return { x = x, y = y, z = z }
            end

            local player = localPlayer

            local screenWidth, screenHeight = nil, nil
            if type(guiGetScreenSize) == "function" then
                local ok, width, height = pcall(guiGetScreenSize)
                if ok then
                    screenWidth, screenHeight = width, height
                end
            end

            local camera = nil
            if type(getCameraMatrix) == "function" then
                local ok, x, y, z, targetX, targetY, targetZ, roll, fov = pcall(getCameraMatrix)
                if ok then
                    camera = {
                        x = x, y = y, z = z,
                        targetX = targetX, targetY = targetY, targetZ = targetZ,
                        roll = roll, fov = fov
                    }
                end
            end

            local cameraTarget = nil
            if type(getCameraTarget) == "function" then
                local ok, target = pcall(getCameraTarget)
                if ok and isElement(target) then
                    local elementType = getElementType(target)
                    local name = tostring(target)

                    if elementType == "player" then
                        name = call(getPlayerName, target) or name
                    elseif elementType == "vehicle" then
                        name = call(getVehicleName, target) or name
                    end

                    cameraTarget = { element = elementType, name = name }
                end
            end

            local weaponId = call(getPedWeapon, player)
            local weapon = nil
            if weaponId ~= nil then
                weapon = {
                    id = weaponId,
                    name = call(getWeaponNameFromID, weaponId),
                    ammo = call(getPedTotalAmmo, player),
                    clip = call(getPedAmmoInClip, player),
                    slot = call(getPedWeaponSlot, player)
                }
            end

            local vehicle = call(getPedOccupiedVehicle, player)
            local vehicleData = nil
            if vehicle then
                vehicleData = {
                    name = call(getVehicleName, vehicle),
                    model = call(getElementModel, vehicle),
                    seat = call(getPedOccupiedVehicleSeat, player)
                }
            end

            local downed = nil
            for _, key in ipairs({ "downed", "isDowned", "knocked", "isKnocked" }) do
                local ok, value = pcall(getElementData, player, key)
                if ok and value ~= nil then
                    downed = { key = key, value = value }
                    break
                end
            end

            local cursor = { showing = false }
            if type(isCursorShowing) == "function" then
                local ok, showing = pcall(isCursorShowing)
                if ok then
                    cursor.showing = showing == true
                    if showing then
                        local positionOk, x, y = pcall(getCursorPosition)
                        if positionOk then
                            cursor.relativeX = x
                            cursor.relativeY = y
                        end
                    end
                end
            end

            local hud = {}
            for _, component in ipairs({
                "radar", "weapon", "crosshair", "health", "armour", "money",
                "clock", "vehicle_name", "area_name", "ammo", "breath", "wanted"
            }) do
                local visible = call(isPlayerHudComponentVisible, component)
                if visible ~= nil then
                    hud[component] = visible
                end
            end

            local controls = {}
            for _, control in ipairs({
                "fire", "aim_weapon", "next_weapon", "previous_weapon",
                "forwards", "backwards", "left", "right",
                "zoom_in", "zoom_out", "change_camera", "jump", "sprint",
                "look_behind", "crouch", "action", "walk",
                "conversation_yes", "conversation_no",
                "group_control_forwards", "group_control_back",
                "vehicle_fire", "vehicle_secondary_fire", "vehicle_left", "vehicle_right",
                "steer_forward", "steer_back", "accelerate", "brake_reverse",
                "radio_user_track_skip", "horn", "sub_mission", "handbrake",
                "vehicle_look_left", "vehicle_look_right", "vehicle_look_behind", "vehicle_mouse_look",
                "special_control_left", "special_control_right", "special_control_down", "special_control_up"
            }) do
                local state = call(getPedControlState, player, control)
                if state ~= nil then
                    controls[control] = state
                end
            end

            return toJSON({
                player = call(getPlayerName, player),
                clientVersion = call(getVersion),
                model = call(getElementModel, player),
                interior = call(getElementInterior, player),
                dimension = call(getElementDimension, player),
                frozen = call(isElementFrozen, player),
                alpha = call(getElementAlpha, player),
                position = vec(getElementPosition, player),
                rotation = vec(getElementRotation, player),
                velocity = vec(getElementVelocity, player),
                health = call(getElementHealth, player),
                armour = call(getPedArmor, player),
                dead = call(isPedDead, player),
                ducked = call(isPedDucked, player),
                onGround = call(isPedOnGround, player),
                moveState = call(getPedMoveState, player),
                downed = downed,
                screen = { width = screenWidth, height = screenHeight },
                camera = camera,
                cameraTarget = cameraTarget,
                weapon = weapon,
                vehicle = vehicleData,
                hud = hud,
                cursor = cursor,
                controls = controls
            })
        end)()
        """;

    private static string ClickGuiLua(string selector, string button) => $$"""
        (function()
            local selector = {{MtaDebugService.LuaQuote(selector)}}
            local button = {{MtaDebugService.LuaQuote(button)}}
            local function resolve()
                if type(getElementByID) == "function" then
                    local byId = getElementByID(selector)
                    if isElement(byId) then return byId end
                end
                local types = {
                    "gui-window", "gui-button", "gui-label", "gui-edit", "gui-gridlist",
                    "gui-checkbox", "gui-combobox", "gui-tabpanel", "gui-tab", "gui-staticimage",
                    "gui-memo", "gui-progressbar", "gui-radiobutton", "gui-scrollbar",
                    "gui-scrollpane", "gui-texture"
                }
                for _, elementType in ipairs(types) do
                    for _, element in ipairs(getElementsByType(elementType)) do
                        if tostring(element) == selector then
                            return element
                        end
                        local ok, text = pcall(guiGetText, element)
                        if ok and tostring(text or "") == selector then
                            return element
                        end
                    end
                end
                return nil
            end

            local target = resolve()
            if not isElement(target) then
                return toJSON({ ok = false, error = "GUI element not found" })
            end
            if not guiGetVisible(target) then
                return toJSON({ ok = false, error = "GUI element is hidden", id = getElementID(target) })
            end
            if not guiGetEnabled(target) then
                return toJSON({ ok = false, error = "GUI element is disabled", id = getElementID(target) })
            end

            local x, y = guiGetPosition(target, false)
            local width, height = guiGetSize(target, false)
            local screenWidth, screenHeight = guiGetScreenSize()
            local cx, cy = x + width / 2, y + height / 2
            if cx < 0 or cy < 0 or cx > screenWidth or cy > screenHeight then
                return toJSON({ ok = false, error = "GUI element is outside the screen", id = getElementID(target), x = x, y = y, width = width, height = height })
            end

            local moved = false
            if type(simulateMouseMove) == "function" then
                local ok = pcall(simulateMouseMove, cx, cy)
                moved = ok
            end

            local simulated = false
            if type(simulateClick) == "function" then
                local ok, result = pcall(simulateClick, button, "up")
                simulated = ok and result ~= false
            end
            local method = simulated and "simulateClick" or "onClientGUIClick"
            if not simulated then
                triggerEvent("onClientGUIClick", target, button, "up", cx, cy)
            end

            local okText, text = pcall(guiGetText, target)
            return toJSON({
                ok = true,
                id = getElementID(target) or tostring(target),
                type = getElementType(target),
                text = okText and tostring(text or "") or "",
                x = x, y = y, width = width, height = height,
                cursorX = cx, cursorY = cy,
                moved = moved,
                simulated = simulated,
                method = method
            })
        end)()
        """;

    private static string SetGuiTextLua(string selector, string text) => $$"""
        (function()
            local selector = {{MtaDebugService.LuaQuote(selector)}}
            local newText = {{MtaDebugService.LuaQuote(text)}}
            local target = type(getElementByID) == "function" and getElementByID(selector) or nil
            if not isElement(target) then
                local types = { "gui-label", "gui-button", "gui-edit", "gui-memo", "gui-window", "gui-tab" }
                for _, elementType in ipairs(types) do
                    for _, element in ipairs(getElementsByType(elementType)) do
                        if tostring(element) == selector then target = element break end
                        local ok, value = pcall(guiGetText, element)
                        if ok and tostring(value or "") == selector then target = element break end
                    end
                    if isElement(target) then break end
                end
            end
            if not isElement(target) then
                return toJSON({ ok = false, error = "GUI element not found" })
            end
            local ok, oldText = pcall(guiGetText, target)
            local changed, errorMessage = pcall(guiSetText, target, newText)
            if not changed then
                return toJSON({ ok = false, error = tostring(errorMessage) })
            end
            return toJSON({
                ok = true,
                id = getElementID(target) or tostring(target),
                type = getElementType(target),
                oldText = ok and tostring(oldText or "") or "",
                newText = newText
            })
        end)()
        """;

    private static string ScrollGuiLua(string selector, int amount) => $$"""
        (function()
            local selector = {{MtaDebugService.LuaQuote(selector)}}
            local amount = {{amount}}
            local target = type(getElementByID) == "function" and getElementByID(selector) or nil
            if not isElement(target) then
                local types = {
                    "gui-scrollpane", "gui-gridlist", "gui-memo", "gui-tabpanel",
                    "gui-window", "gui-button", "gui-label", "gui-edit",
                    "gui-checkbox", "gui-combobox", "gui-tab", "gui-staticimage",
                    "gui-progressbar", "gui-radiobutton", "gui-scrollbar", "gui-texture"
                }
                for _, elementType in ipairs(types) do
                    for _, element in ipairs(getElementsByType(elementType)) do
                        if tostring(element) == selector then target = element break end
                    end
                    if isElement(target) then break end
                end
            end
            if not isElement(target) then
                return toJSON({ ok = false, error = "GUI element not found" })
            end
            if getElementType(target) ~= "gui-scrollpane" then
                return toJSON({ ok = false, error = "GUI element is not a scroll pane", type = getElementType(target) })
            end
            local before = guiScrollPaneGetVerticalScrollPosition(target)
            local after = math.max(0, math.min(100, before + amount))
            guiScrollPaneSetVerticalScrollPosition(target, after)
            return toJSON({
                ok = true,
                id = getElementID(target) or tostring(target),
                before = before,
                after = after,
                amount = amount
            })
        end)()
        """;

    private static string GuiTreeLua(bool includeHidden) => $$"""
        (function()
            local types = {
                "gui-window", "gui-button", "gui-label", "gui-edit", "gui-gridlist",
                "gui-checkbox", "gui-combobox", "gui-tabpanel", "gui-tab", "gui-staticimage",
                "gui-memo", "gui-progressbar", "gui-radiobutton", "gui-scrollbar",
                "gui-scrollpane", "gui-texture"
            }
            local includeHidden = {{(includeHidden ? "true" : "false")}}
            local elements = {}
            local screenWidth, screenHeight = guiGetScreenSize()

            for _, elementType in ipairs(types) do
                for _, element in ipairs(getElementsByType(elementType)) do
                    local visible = guiGetVisible(element)
                    if includeHidden or visible then
                        local x, y = guiGetPosition(element, false)
                        local width, height = guiGetSize(element, false)
                        local okText, text = pcall(guiGetText, element)
                        local okFont, font = pcall(guiGetFont, element)
                        local parent = getElementParent(element)
                        elements[#elements + 1] = {
                            id = getElementID(element) or tostring(element),
                            type = elementType,
                            text = okText and tostring(text or "") or "",
                            x = x, y = y, width = width, height = height,
                            visible = visible,
                            enabled = guiGetEnabled(element),
                            alpha = guiGetAlpha(element),
                            font = okFont and tostring(font or "") or "",
                            parent = isElement(parent) and (getElementID(parent) or tostring(parent)) or nil,
                            parentType = isElement(parent) and getElementType(parent) or nil
                        }
                    end
                end
            end

            return toJSON({
                screen = { width = screenWidth, height = screenHeight },
                count = #elements,
                elements = elements
            })
        end)()
        """;

    [GeneratedRegex(@"^(?<value>.*) \[(?<type>string|number|boolean|nil|table|userdata|function|thread|element:[a-z]+)\]$", RegexOptions.Singleline)]
    private static partial Regex SingleResultPattern();
}

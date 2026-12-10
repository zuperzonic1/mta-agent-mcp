using System.Text.Json;
using MtaDebugCompanionMcp.Common.Clients;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// A small, generic server-event recorder installed in the debugCompanion
/// resource. It keeps a bounded timeline in Lua so a tool call can inspect
/// ordering and arguments without changing the target resource.
/// </summary>
public sealed class EventTraceService(MtaDebugService debug)
{
    private const int DefaultMaxEvents = 500;
    private const int MaxEventsLimit = 5000;

    private static readonly string[] DefaultEvents =
    [
        "onPlayerJoin", "onPlayerQuit", "onPlayerChat", "onPlayerDamage",
        "onPlayerWasted", "onPlayerSpawn", "onPlayerClick", "onPlayerLogin",
        "onPlayerLogout", "onPlayerCommand", "onElementDataChange",
        "onResourceStart", "onResourceStop", "onMarkerHit", "onColShapeHit",
        "onPickupHit"
    ];

    public async Task<string> StartAsync(int maxEvents = DefaultMaxEvents, CancellationToken cancellationToken = default)
    {
        var cap = Math.Clamp(maxEvents, 10, MaxEventsLimit);
        var eventList = string.Join(", ", DefaultEvents.Select(name => MtaDebugService.LuaQuote(name)));
        var lua = $$"""
            (function()
                local old = _G.__mtaMcpEventTrace
                if type(old) == "table" and type(old.handlers) == "table" then
                    for name, fn in pairs(old.handlers) do
                        pcall(removeEventHandler, name, root, fn)
                    end
                end

                local trace = {
                    active = true,
                    started = getTickCount(),
                    events = {},
                    handlers = {},
                    maxEvents = {{cap}}
                }
                _G.__mtaMcpEventTrace = trace

                local function describe(value)
                    if isElement(value) then
                        local kind = getElementType(value)
                        local name = kind == "player" and getPlayerName(value) or nil
                        return { kind = "element", type = kind, id = getElementID(value) or tostring(value), name = name }
                    elseif type(value) == "table" then
                        return { kind = "table", count = #value }
                    elseif type(value) == "string" then
                        return string.sub(value, 1, 200)
                    elseif type(value) == "number" or type(value) == "boolean" then
                        return value
                    end
                    return tostring(value)
                end

                local function push(name, ...)
                    if not trace.active then return end
                    local args = { ... }
                    local values = {}
                    for index = 1, math.min(#args, 6) do
                        values[index] = describe(args[index])
                    end
                    trace.events[#trace.events + 1] = {
                        t = getTickCount() - trace.started,
                        event = name,
                        source = isElement(args[1]) and describe(args[1]) or nil,
                        args = values
                    }
                    if #trace.events > trace.maxEvents then
                        table.remove(trace.events, 1)
                    end
                end

                for _, name in ipairs({ {{eventList}} }) do
                    local handler = function(...) push(name, ...) end
                    trace.handlers[name] = handler
                    addEventHandler(name, root, handler)
                end

                return toJSON({
                    ok = true,
                    active = true,
                    started = trace.started,
                    maxEvents = trace.maxEvents,
                    events = #trace.events,
                    watched = {{DefaultEvents.Length}}
                })
            end)()
            """;

        return await debug.QueryJsonAsync(lua, cancellationToken);
    }

    public async Task<string> GetAsync(int count = 100, string? eventName = null, CancellationToken cancellationToken = default)
    {
        var limit = Math.Clamp(count, 1, 1000);
        var filter = string.IsNullOrWhiteSpace(eventName) ? "nil" : MtaDebugService.LuaQuote(eventName.Trim());
        var lua = $$"""
            (function()
                local trace = _G.__mtaMcpEventTrace
                if type(trace) ~= "table" then
                    return toJSON({ available = false, active = false, reason = "event trace is not running; call StartEventTrace first" })
                end
                local filter = {{filter}}
                local output = {}
                for index = #trace.events, 1, -1 do
                    local entry = trace.events[index]
                    if not filter or entry.event == filter then
                        table.insert(output, 1, entry)
                    end
                end
                local start = math.max(1, #output - {{limit}} + 1)
                local selected = {}
                for index = start, #output do selected[#selected + 1] = output[index] end
                return toJSON({
                    available = true,
                    active = trace.active,
                    started = trace.started,
                    elapsedMs = getTickCount() - trace.started,
                    total = #trace.events,
                    returned = #selected,
                    filter = filter,
                    events = selected
                })
            end)()
            """;
        return await debug.QueryJsonAsync(lua, cancellationToken);
    }

    public async Task<string> StopAsync(CancellationToken cancellationToken = default)
    {
        var lua = """
            (function()
                local trace = _G.__mtaMcpEventTrace
                if type(trace) ~= "table" then
                    return toJSON({ ok = true, active = false, events = 0, reason = "event trace was not running" })
                end
                if type(trace.handlers) == "table" then
                    for name, fn in pairs(trace.handlers) do
                        pcall(removeEventHandler, name, root, fn)
                    end
                end
                trace.active = false
                local total = #trace.events
                local elapsed = getTickCount() - trace.started
                _G.__mtaMcpEventTrace = nil
                return toJSON({ ok = true, active = false, events = total, elapsedMs = elapsed })
            end)()
            """;
        return await debug.QueryJsonAsync(lua, cancellationToken);
    }
}

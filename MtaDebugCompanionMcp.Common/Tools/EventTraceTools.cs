using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

[McpServerToolType]
public sealed class EventTraceTools(EventTraceService trace)
{
    private const string MtaLogoUrl = "https://multitheftauto.com/images/mta-logo.png";

    [McpServerTool(Name = nameof(StartEventTrace), IconSource = MtaLogoUrl, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("""
        Start a bounded, generic MTA server event trace. Records join/quit/chat/damage/wasted/spawn/click/login/logout/command,
        element data changes, resource start/stop and marker/colshape/pickup hits. The trace is stored in Lua memory and does
        not modify the target resource. Use GetEventTrace to inspect it and StopEventTrace when finished.
        """)]
    public Task<string> StartEventTrace(int maxEvents = 500, CancellationToken cancellationToken = default) =>
        trace.StartAsync(maxEvents, cancellationToken);

    [McpServerTool(Name = nameof(GetEventTrace), IconSource = MtaLogoUrl, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        Read the most recent entries from the generic event trace. Optionally filter by exact event name.
        Returns time offsets, source elements and up to six normalized arguments per event.
        """)]
    public Task<string> GetEventTrace(int count = 100, string? eventName = null, CancellationToken cancellationToken = default) =>
        trace.GetAsync(count, eventName, cancellationToken);

    [McpServerTool(Name = nameof(StopEventTrace), IconSource = MtaLogoUrl, ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Stop the generic event trace and remove its MTA event handlers. Returns the number of captured events and elapsed time.")]
    public Task<string> StopEventTrace(CancellationToken cancellationToken = default) =>
        trace.StopAsync(cancellationToken);
}

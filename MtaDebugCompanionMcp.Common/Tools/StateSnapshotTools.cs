using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

[McpServerToolType]
public sealed class StateSnapshotTools(StateSnapshotService snapshots)
{
    private const string MtaLogoUrl = "https://multitheftauto.com/images/mta-logo.png";

    [McpServerTool(Name = nameof(CaptureState), IconSource = MtaLogoUrl, ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("""
        Capture a generic MTA state snapshot (players, resources and element counts) in memory.
        Use DiffState after a test step to see what actually changed. This does not modify the game world.
        """)]
    public Task<string> CaptureState(CancellationToken cancellationToken = default) =>
        snapshots.CaptureAsync(cancellationToken);

    [McpServerTool(Name = nameof(DiffState), IconSource = MtaLogoUrl, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        Compare current MTA world state with the last CaptureState snapshot. Reports added/removed/changed
        players, added/removed/state-changed resources, and element-count deltas. Generic and resource-agnostic.
        """)]
    public Task<string> DiffState(CancellationToken cancellationToken = default) =>
        snapshots.DiffAsync(cancellationToken);
}

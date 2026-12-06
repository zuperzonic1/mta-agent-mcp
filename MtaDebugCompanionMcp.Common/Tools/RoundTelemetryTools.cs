using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>
/// Generic round/scenario telemetry. Round data comes from element data exposed
/// by jfm_jefferson_pve when that resource is installed; no internal round
/// objects are read and no debug exports are invoked.
/// </summary>
[McpServerToolType]
[Description("Inspect round, dimension and dev_tracker telemetry for a PvE scenario without changing game state.")]
public class RoundTelemetryTools(RoundTelemetryService telemetry)
{
    private const string MtaLogoUrl = "https://wiki.multitheftauto.com/images/thumb/5/58/Mtalogo.png/100px-Mtalogo.png";

    [McpServerTool(
        Name = nameof(GetRoundState),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Get the observable state of a jfm_jefferson_pve round: dimension, online players with jfm_pve:round,
        roles and health, plus the shared root HUD element data (phase, mobs/bosses, loot, stage, difficulty).
        Omit roundId to list all rounds currently represented by online players. Returns available:false with a
        reason when the resource is missing or not running. Round internals remain private to the resource.
        """)]
    public Task<string> GetRoundState(int? roundId = null, CancellationToken cancellationToken = default) =>
        telemetry.GetRoundState(roundId, cancellationToken);

    [McpServerTool(
        Name = nameof(GetRoundPlayers),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        List online players assigned to a round via jfm_pve:round, with account, role, dimension, interior,
        health/armor, ping, downed/bleedout/invuln flags, position and vehicle. Omit roundId for every tagged
        player. Also returns round summaries, the untagged player count, and dimension 1000+roundId as a fallback.
        """)]
    public Task<string> GetRoundPlayers(int? roundId = null, CancellationToken cancellationToken = default) =>
        telemetry.GetRoundPlayers(roundId, cancellationToken);

    [McpServerTool(
        Name = nameof(GetDimensionPlayers),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        List every player in one MTA dimension with the same round/role/health/position data as GetRoundPlayers,
        plus total player, ped and vehicle counts in that dimension. Dimension 0 is the normal world; PvE rounds
        usually use 1000+roundId. This tool does not require jfm_jefferson_pve.
        """)]
    public Task<string> GetDimensionPlayers(int dimension = 0, CancellationToken cancellationToken = default) =>
        telemetry.GetDimensionPlayers(dimension, cancellationToken);

    [McpServerTool(
        Name = nameof(GetTrackerEventsFiltered),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Read dev_tracker events with server-side filters: player (case-insensitive substring of player/attacker/
        killer), dimension, since/until (Unix seconds or milliseconds), eventType (exact event name) and limit
        (1..500, newest events kept). Dimension is taken from event.player.dimension when present, otherwise
        from the live online player's dimension, so historical dimension coverage is best-effort. Returns
        available:false with a reason when dev_tracker is missing or not running.
        """)]
    public Task<string> GetTrackerEventsFiltered(
        string? player = null,
        int? dimension = null,
        long? since = null,
        long? until = null,
        string? eventType = null,
        int limit = 50,
        CancellationToken cancellationToken = default) =>
        telemetry.GetTrackerEventsFiltered(player, dimension, since, until, eventType, limit, cancellationToken);
}

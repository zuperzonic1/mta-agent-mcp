using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Contracts;
using MtaDebugCompanionMcp.Common.Models;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>
/// Read-only workflow tools that reduce round trips: one situational snapshot
/// and reliable wait/poll helpers for players and resources.
/// </summary>
[McpServerToolType]
[Description("Get one agent-oriented context snapshot and wait for players or resources without changing server state.")]
public class AgentWorkflowTools(AgentWorkflowService workflow)
{
    private const string MtaLogoUrl = "https://wiki.multitheftauto.com/images/thumb/5/58/Mtalogo.png/100px-Mtalogo.png";

    [McpServerTool(
        Name = nameof(GetAgentContext),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true,
        OutputSchemaType = typeof(AgentContextResult))]
    [Description("""
        One-call situational snapshot to start a debugging session: server status, online players (compact),
        optional round telemetry, recent error/warning log entries and failed resources, plus an 'attention'
        list of actionable findings. Section failures are reported in 'warnings' rather than failing the
        whole snapshot; 'ok' is false only when the MCP cannot reach the MTA server. Prefer this over separate
        GetServerStatus + ListPlayers + GetLogs + ListResources calls. roundId is optional (1000 + roundId is
        the dimension). errorLimit (1..50) and playerLimit (1..100) bound the payload.
        """)]
    public async Task<CallToolResult> GetAgentContext(
        int? roundId = null,
        int errorLimit = 10,
        int playerLimit = 25,
        bool includeRound = true,
        CancellationToken cancellationToken = default)
    {
        var result = await workflow.GetAgentContextAsync(
            roundId,
            errorLimit,
            playerLimit,
            includeRound,
            cancellationToken);
        return ToolResults.ToCallToolResult(result);
    }

    [McpServerTool(
        Name = nameof(WaitForPlayer),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Wait until a player is online (default) or offline. 'player' accepts an exact name or a unique
        case-insensitive fragment; an ambiguous fragment returns the candidate names immediately. state is
        'online' or 'offline'; dimension (optional, online only) also requires the player to be in that
        dimension. Polls every pollIntervalMs (100..5000) until timeoutMs (0..60000). Returns
        matched/timedOut, waitedMs, polls and the last matching PlayerSummary. A clean timeout is not an
        error, so you can continue with the rest of the snapshot.
        """)]
    public Task<string> WaitForPlayer(
        string player,
        string state = "online",
        int? dimension = null,
        int timeoutMs = 10_000,
        int pollIntervalMs = 500,
        CancellationToken cancellationToken = default) =>
        workflow.WaitForPlayerAsync(
            player, state, dimension, timeoutMs, pollIntervalMs, cancellationToken);

    [McpServerTool(
        Name = nameof(WaitForResourceState),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Wait until a resource reaches a state: running (default), loaded, stopped, failed or missing. Use this
        after StartResource/RestartResource/StopResource or after redeploying scripts instead of guessing a
        delay. Polls every pollIntervalMs (100..5000) until timeoutMs (0..60000). Returns matched/timedOut,
        the observed state, found, waitedMs, polls and loadFailureReason. Read-only; a clean timeout is not an
        error.
        """)]
    public Task<string> WaitForResourceState(
        string name,
        string state = "running",
        int timeoutMs = 10_000,
        int pollIntervalMs = 500,
        CancellationToken cancellationToken = default) =>
        workflow.WaitForResourceStateAsync(
            name, state, timeoutMs, pollIntervalMs, cancellationToken);
}

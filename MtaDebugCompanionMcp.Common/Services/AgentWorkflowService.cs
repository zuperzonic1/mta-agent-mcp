using System.Diagnostics;
using System.Text;
using System.Text.Json;
using MtaDebugCompanionMcp.Common.Contracts;
using MtaDebugCompanionMcp.Common.Models;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Agent-facing workflow helpers that collapse several diagnostic reads into one
/// call and provide reliable wait/poll primitives. Everything here is read-only:
/// it observes server state and never starts, stops or executes game code.
/// </summary>
public sealed class AgentWorkflowService(MtaDebugService debug, RoundTelemetryService roundTelemetry)
{
    private const int MaxWaitMs = 60_000;
    private const int MinPollMs = 100;
    private const int MaxPollMs = 5_000;

    public async Task<AgentContextResult> GetAgentContextAsync(
        int? roundId = null,
        int errorLimit = 10,
        int playerLimit = 25,
        bool includeRound = true,
        CancellationToken cancellationToken = default)
    {
        errorLimit = Math.Clamp(errorLimit, 1, 50);
        playerLimit = Math.Clamp(playerLimit, 1, 100);

        var statusTask = debug.GetServerStatusAsync(cancellationToken);
        var playersTask = debug.ListPlayersAsync(playerLimit, null, cancellationToken);
        var logsTask = debug.GetLogsAsync(MtaDebugService.MaxLogLines, null, cancellationToken);
        var failedTask = debug.ListResourcesAsync("failed", 50, null, cancellationToken);
        var roundTask = includeRound
            ? roundTelemetry.GetRoundState(roundId, cancellationToken)
            : null;

        var pending = new List<Task> { statusTask, playersTask, logsTask, failedTask };
        if (roundTask is not null)
        {
            pending.Add(roundTask);
        }

        await Task.WhenAll(pending);

        var warnings = new List<string>();
        var attention = new List<string>();

        var status = await statusTask;
        AgentContextServer? server = null;
        if (status.Ok)
        {
            server = new AgentContextServer
            {
                ServerName = status.ServerName,
                UptimeSeconds = status.UptimeSeconds,
                Players = status.Players,
                MaxPlayers = status.MaxPlayers,
                Resources = status.Resources,
                Ports = status.Ports,
                Now = status.Now,
            };
        }
        else
        {
            warnings.Add($"server status: {status.Message ?? "unavailable"}");
        }

        var playersResult = await playersTask;
        IReadOnlyList<PlayerSummary> players = [];
        if (playersResult.Ok)
        {
            players = playersResult.Players ?? [];
        }
        else
        {
            warnings.Add($"players: {playersResult.Message ?? "unavailable"}");
        }

        var logs = await logsTask;
        IReadOnlyList<DebugLogEntry> recentErrors = [];
        if (logs.Ok)
        {
            recentErrors = (logs.Entries ?? [])
                .Where(entry => entry.Level is 1 or 2)
                .TakeLast(errorLimit)
                .ToList();
        }
        else
        {
            warnings.Add($"debug log: {logs.Message ?? "unavailable"}");
        }

        var failed = await failedTask;
        IReadOnlyList<ResourceSummary> failedResources = [];
        if (failed.Ok)
        {
            failedResources = failed.Resources ?? [];
        }
        else
        {
            warnings.Add($"failed resources: {failed.Message ?? "unavailable"}");
        }

        JsonElement? round = null;
        if (roundTask is not null)
        {
            var roundJson = await roundTask;
            try
            {
                using var document = JsonDocument.Parse(roundJson);
                round = document.RootElement.Clone();
                if (round.Value.TryGetProperty("available", out var available) &&
                    available.ValueKind == JsonValueKind.False)
                {
                    var reason = round.Value.TryGetProperty("reason", out var reasonElement)
                        ? reasonElement.GetString()
                        : null;
                    warnings.Add($"round: {reason ?? "round telemetry is unavailable"}");
                }
                else if (roundId is { } id &&
                         round.Value.TryGetProperty("playerCount", out var roundPlayers) &&
                         roundPlayers.TryGetInt32(out var count) &&
                         count == 0)
                {
                    attention.Add($"No online player is tagged to round {id}.");
                }
            }
            catch (JsonException)
            {
                warnings.Add($"round: {Truncate(roundJson, 200)}");
            }
        }

        if (failedResources.Count > 0)
        {
            var names = string.Join(", ", failedResources
                .Select(resource => resource.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Take(5));
            attention.Add($"{failedResources.Count} failed resource(s)" +
                          (names.Length > 0 ? $": {names}" : "."));
        }

        if (recentErrors.Count > 0)
        {
            attention.Add($"{recentErrors.Count} recent error/warning log entr" +
                          (recentErrors.Count == 1 ? "y." : "ies."));
        }

        if (players.Count == 0 && playersResult.Ok)
        {
            attention.Add("No players are online.");
        }

        var result = new AgentContextResult
        {
            Summary = BuildSummary(server, failedResources.Count),
            Server = server,
            PlayerCount = playersResult.Ok ? playersResult.TotalCount ?? players.Count : null,
            Players = players,
            Round = round,
            RecentErrors = recentErrors,
            FailedResources = failedResources,
            Attention = attention,
            Warnings = warnings,
        };

        if (!status.Ok)
        {
            result.Ok = false;
            result.ErrorCode = status.ErrorCode ?? "server_error";
            result.Message = status.Message ?? "Could not read server status.";
        }

        return result;
    }

    public async Task<string> WaitForPlayerAsync(
        string player,
        string state = "online",
        int? dimension = null,
        int timeoutMs = 10_000,
        int pollIntervalMs = 500,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(player))
        {
            return Error("player is required.");
        }

        state = (state ?? string.Empty).Trim().ToLowerInvariant();
        if (state is not ("online" or "offline"))
        {
            return Error("state must be 'online' or 'offline'.");
        }

        if (state == "offline" && dimension is not null)
        {
            return Error("dimension can only be used with state 'online'.");
        }

        timeoutMs = Math.Clamp(timeoutMs, 0, MaxWaitMs);
        pollIntervalMs = Math.Clamp(pollIntervalMs, MinPollMs, MaxPollMs);

        var stopwatch = Stopwatch.StartNew();
        var polls = 0;
        string? lastError = null;
        PlayerSummary? lastMatch = null;
        var matched = false;

        while (true)
        {
            polls++;
            var list = await debug.ListPlayersAsync(
                MtaDebugService.MaxPlayerLimit,
                null,
                cancellationToken);

            if (!list.Ok)
            {
                lastError = list.Message;
            }
            else
            {
                var players = list.Players ?? [];
                var exact = players
                    .Where(candidate => string.Equals(
                        candidate.Name, player.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var matches = exact.Count > 0
                    ? exact
                    : players
                        .Where(candidate => candidate.Name?.Contains(
                            player.Trim(), StringComparison.OrdinalIgnoreCase) == true)
                        .ToList();

                if (matches.Count > 1)
                {
                    return JsonToolOutput.Serialize(new
                    {
                        matched = false,
                        timedOut = false,
                        player,
                        error = $"player reference '{player}' is ambiguous.",
                        candidates = matches.Select(candidate => candidate.Name).ToList(),
                    });
                }

                lastMatch = matches.Count == 1 ? matches[0] : null;
                lastError = null;

                var dimensionMatches = dimension is null ||
                                       lastMatch?.Dimension == dimension.Value;
                matched = state == "online"
                    ? lastMatch is not null && dimensionMatches
                    : lastMatch is null;
            }

            if (matched || stopwatch.ElapsedMilliseconds >= timeoutMs)
            {
                break;
            }

            var remaining = timeoutMs - stopwatch.ElapsedMilliseconds;
            await Task.Delay(
                (int)Math.Min(pollIntervalMs, Math.Max(0, remaining)),
                cancellationToken);
        }

        return JsonToolOutput.Serialize(new
        {
            matched,
            timedOut = !matched,
            player,
            state,
            dimension,
            waitedMs = stopwatch.ElapsedMilliseconds,
            polls,
            lastError,
            last = lastMatch,
        });
    }

    public async Task<string> WaitForResourceStateAsync(
        string name,
        string state = "running",
        int timeoutMs = 10_000,
        int pollIntervalMs = 500,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Error("name is required.");
        }

        state = (state ?? string.Empty).Trim().ToLowerInvariant();
        var validStates = new[] { "running", "loaded", "stopped", "failed", "missing" };
        if (!validStates.Contains(state, StringComparer.OrdinalIgnoreCase))
        {
            return Error("state must be running, loaded, stopped, failed or missing.");
        }

        timeoutMs = Math.Clamp(timeoutMs, 0, MaxWaitMs);
        pollIntervalMs = Math.Clamp(pollIntervalMs, MinPollMs, MaxPollMs);

        var stopwatch = Stopwatch.StartNew();
        var polls = 0;
        string? lastState = null;
        string? lastError = null;
        string? loadFailureReason = null;
        var found = false;
        var matched = false;

        while (true)
        {
            polls++;
            var info = await debug.GetResourceInfoAsync(name.Trim(), cancellationToken);
            if (!info.Ok)
            {
                lastError = info.Message;
            }
            else
            {
                lastError = null;
                found = info.Found == true;
                lastState = found ? info.State : "missing";
                loadFailureReason = info.LoadFailureReason;
                matched = string.Equals(lastState, state, StringComparison.OrdinalIgnoreCase);
            }

            if (matched || stopwatch.ElapsedMilliseconds >= timeoutMs)
            {
                break;
            }

            var remaining = timeoutMs - stopwatch.ElapsedMilliseconds;
            await Task.Delay(
                (int)Math.Min(pollIntervalMs, Math.Max(0, remaining)),
                cancellationToken);
        }

        return JsonToolOutput.Serialize(new
        {
            matched,
            timedOut = !matched,
            name,
            desiredState = state,
            state = lastState,
            found,
            waitedMs = stopwatch.ElapsedMilliseconds,
            polls,
            loadFailureReason,
            lastError,
        });
    }

    private static string BuildSummary(AgentContextServer? server, int failedResourceCount)
    {
        if (server is null)
        {
            return "MTA server status is unavailable.";
        }

        var summary = new StringBuilder();
        summary.Append(server.ServerName ?? "MTA server");
        summary.Append(": ");
        summary.Append(server.Players ?? 0);
        summary.Append('/');
        summary.Append(server.MaxPlayers ?? 0);
        summary.Append(" players");

        if (server.Resources is { } resources)
        {
            summary.Append(", ");
            summary.Append(resources.Running ?? 0);
            summary.Append('/');
            summary.Append(resources.Total ?? 0);
            summary.Append(" resources running");
        }

        if (failedResourceCount > 0)
        {
            summary.Append(", ");
            summary.Append(failedResourceCount);
            summary.Append(" failed");
        }

        if (server.UptimeSeconds is { } uptime)
        {
            summary.Append(", uptime ");
            summary.Append(FormatDuration(uptime));
        }

        summary.Append('.');
        return summary.ToString();
    }

    private static string FormatDuration(long seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}h {span.Minutes}m"
            : $"{span.Minutes}m {span.Seconds}s";
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";

    private static string Error(string message) =>
        JsonToolOutput.Serialize(new { matched = false, timedOut = false, error = message });
}

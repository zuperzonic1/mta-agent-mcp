using System.Text.Json;
using MtaDebugCompanionMcp.Common.Services;
using Xunit;

namespace MtaDebugCompanionMcp.Tests;

public class AgentWorkflowTests
{
    private const string StatusJson = """
        {
          "serverName": "JFM Dev Server",
          "uptimeSeconds": 3661,
          "players": 2,
          "maxPlayers": 32,
          "resources": { "total": 10, "running": 8, "loaded": 1, "stopped": 0, "failed": 1 },
          "ports": { "game": 22003, "http": 22005 },
          "now": 1796533566
        }
        """;

    private const string PlayersJson = """
        {
          "count": 2,
          "players": [
            { "name": "Alice", "account": "alice", "dimension": 1003, "health": 90 },
            { "name": "Bob", "account": "bob", "dimension": 0, "health": 100 }
          ]
        }
        """;

    private const string FailedResourcesJson = """
        {
          "count": 1,
          "totalCount": 1,
          "available": 10,
          "resources": [
            { "name": "broken_resource", "state": "failed", "type": "script" }
          ]
        }
        """;

    private const string RoundJson = """
        { "available": 10, "roundId": 3, "dimension": 1003, "playerCount": 1 }
        """;

    private const string LogsJson = """
        [
          { "message": "ERROR: boom", "level": 1, "time": 1796533566 },
          { "message": "WARNING: careful", "level": 2, "time": 1796533567 },
          { "message": "info", "level": 0, "time": 1796533568 }
        ]
        """;

    private static string Body(HttpRequestMessage request) =>
        request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;

    private static AgentWorkflowService Workflow(Func<HttpRequestMessage, string> respond)
    {
        var debug = ServiceTestHarness.Service(respond);
        return new AgentWorkflowService(debug, new RoundTelemetryService(debug));
    }

    private static AgentWorkflowService HappyPathWorkflow()
    {
        return Workflow(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/httpGetDebugLog", StringComparison.Ordinal))
            {
                return ServiceTestHarness.RawPayload(LogsJson);
            }

            var body = Body(request);
            if (body.Contains("getServerName()", StringComparison.Ordinal))
            {
                return ServiceTestHarness.RunPayload(StatusJson);
            }

            if (body.Contains("speedKmh = speedKmh(player)", StringComparison.Ordinal))
            {
                return ServiceTestHarness.RunPayload(PlayersJson);
            }

            if (body.Contains("jfm_jefferson_pve", StringComparison.Ordinal))
            {
                return ServiceTestHarness.RunPayload(RoundJson);
            }

            if (body.Contains("(function(filter)", StringComparison.Ordinal))
            {
                return ServiceTestHarness.RunPayload(FailedResourcesJson);
            }

            throw new InvalidOperationException($"Unexpected query: {body[..Math.Min(body.Length, 120)]}");
        });
    }

    [Fact]
    public async Task GetAgentContext_aggregates_server_players_round_errors_and_resources()
    {
        var result = await HappyPathWorkflow().GetAgentContextAsync(roundId: 3);

        Assert.True(result.Ok);
        Assert.Null(result.ErrorCode);
        Assert.Equal("JFM Dev Server", result.Server!.ServerName);
        Assert.Equal("JFM Dev Server: 2/32 players, 8/10 resources running, 1 failed, uptime 1h 1m.", result.Summary);
        Assert.Equal(2, result.PlayerCount);
        Assert.Equal(["Alice", "Bob"], result.Players!.Select(player => player.Name));
        Assert.Equal(2, result.RecentErrors!.Count);
        Assert.Equal("ERROR: boom", result.RecentErrors[0].Message);
        Assert.Single(result.FailedResources!);
        Assert.Equal("broken_resource", result.FailedResources![0].Name);
        Assert.NotNull(result.Round);
        Assert.Equal(3, result.Round!.Value.GetProperty("roundId").GetInt32());
        Assert.Contains(result.Attention!, item => item.Contains("broken_resource", StringComparison.Ordinal));
        Assert.Contains(result.Attention!, item => item.Contains("recent error", StringComparison.Ordinal));
        Assert.Empty(result.Warnings!);
    }

    [Fact]
    public async Task GetAgentContext_tolerates_a_failed_section()
    {
        var workflow = Workflow(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/httpGetDebugLog", StringComparison.Ordinal))
            {
                return ServiceTestHarness.RawPayload("[]");
            }

            var body = Body(request);
            if (body.Contains("getServerName()", StringComparison.Ordinal))
            {
                return "Error: cannot reach the MTA debugCompanion API.";
            }

            if (body.Contains("speedKmh = speedKmh(player)", StringComparison.Ordinal))
            {
                return ServiceTestHarness.RunPayload(PlayersJson);
            }

            if (body.Contains("(function(filter)", StringComparison.Ordinal))
            {
                return ServiceTestHarness.RunPayload("""{ "count": 0, "totalCount": 0, "available": 10, "resources": [] }""");
            }

            throw new InvalidOperationException("Unexpected round query when includeRound is false.");
        });

        var result = await workflow.GetAgentContextAsync(includeRound: false);

        Assert.False(result.Ok);
        Assert.Equal("server_error", result.ErrorCode);
        Assert.Null(result.Server);
        Assert.Equal(2, result.PlayerCount);
        Assert.Contains(result.Warnings!, warning => warning.StartsWith("server status:", StringComparison.Ordinal));
        Assert.Null(result.Round);
    }

    [Fact]
    public async Task WaitForPlayer_matches_a_unique_fragment_after_polling()
    {
        var calls = 0;
        var workflow = Workflow(request =>
        {
            var players = Interlocked.Increment(ref calls) < 2 ? """{ "count": 0, "players": [] }""" : PlayersJson;
            return ServiceTestHarness.RunPayload(players);
        });

        var json = await workflow.WaitForPlayerAsync("ali", timeoutMs: 3000, pollIntervalMs: 100);

        using var document = JsonDocument.Parse(json);
        Assert.True(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.False(document.RootElement.GetProperty("timedOut").GetBoolean());
        Assert.Equal("Alice", document.RootElement.GetProperty("last").GetProperty("name").GetString());
        Assert.True(document.RootElement.GetProperty("polls").GetInt32() >= 2);
    }

    [Fact]
    public async Task WaitForPlayer_reports_an_ambiguous_fragment_without_waiting()
    {
        var workflow = Workflow(_ => ServiceTestHarness.RunPayload("""
            {
              "count": 2,
              "players": [
                { "name": "Alice", "dimension": 0 },
                { "name": "Alicia", "dimension": 0 }
              ]
            }
            """));

        var json = await workflow.WaitForPlayerAsync("ali", timeoutMs: 5000);

        using var document = JsonDocument.Parse(json);
        Assert.False(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.False(document.RootElement.GetProperty("timedOut").GetBoolean());
        Assert.Equal(2, document.RootElement.GetProperty("candidates").GetArrayLength());
    }

    [Fact]
    public async Task WaitForPlayer_times_out_when_the_dimension_does_not_match()
    {
        var workflow = Workflow(_ => ServiceTestHarness.RunPayload(PlayersJson));

        var json = await workflow.WaitForPlayerAsync(
            "Alice",
            state: "online",
            dimension: 7,
            timeoutMs: 300,
            pollIntervalMs: 100);

        using var document = JsonDocument.Parse(json);
        Assert.False(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.True(document.RootElement.GetProperty("timedOut").GetBoolean());
        Assert.Equal("Alice", document.RootElement.GetProperty("last").GetProperty("name").GetString());
    }

    [Fact]
    public async Task WaitForResourceState_observes_a_transition()
    {
        var calls = 0;
        var workflow = Workflow(request =>
        {
            Assert.Contains("local resource = getResourceFromName(name)", Body(request), StringComparison.Ordinal);
            var state = Interlocked.Increment(ref calls) < 2 ? "loaded" : "running";
            return ServiceTestHarness.RunPayload($$"""
                { "found": true, "name": "jfm_jefferson_pve", "state": "{{state}}" }
                """);
        });

        var json = await workflow.WaitForResourceStateAsync(
            "jfm_jefferson_pve",
            timeoutMs: 3000,
            pollIntervalMs: 100);

        using var document = JsonDocument.Parse(json);
        Assert.True(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.Equal("running", document.RootElement.GetProperty("state").GetString());
        Assert.Equal("running", document.RootElement.GetProperty("desiredState").GetString());
    }

    [Fact]
    public async Task WaitForResourceState_can_wait_for_a_missing_resource()
    {
        var workflow = Workflow(_ => ServiceTestHarness.RunPayload("""
            { "found": false, "name": "gone" }
            """));

        var json = await workflow.WaitForResourceStateAsync("gone", state: "missing", timeoutMs: 0);

        using var document = JsonDocument.Parse(json);
        Assert.True(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.Equal("missing", document.RootElement.GetProperty("state").GetString());
        Assert.False(document.RootElement.GetProperty("found").GetBoolean());
    }

    [Fact]
    public async Task WaitForResourceState_rejects_an_unknown_state()
    {
        var workflow = Workflow(_ => throw new InvalidOperationException("should not query"));

        var json = await workflow.WaitForResourceStateAsync("anything", state: "exploded");

        using var document = JsonDocument.Parse(json);
        Assert.False(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.Contains("running, loaded, stopped, failed or missing",
            document.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
    }
}

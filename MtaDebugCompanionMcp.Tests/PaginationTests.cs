using System.Text.Json;
using MtaDebugCompanionMcp.Common.Contracts;
using Xunit;

namespace MtaDebugCompanionMcp.Tests;

public class PaginationTests
{
    [Fact]
    public async Task List_resources_pages_from_the_start()
    {
        var resources = Enumerable.Range(0, 5)
            .Select(i => new { name = $"r{i}", state = "running", author = "dev" })
            .ToArray();
        var payload = JsonSerializer.Serialize(new
        {
            count = resources.Length,
            available = resources.Length,
            states = new { total = 5, running = 5, loaded = 0, stopped = 0, failed = 0 },
            resources
        });

        var service = ServiceTestHarness.Service(_ => ServiceTestHarness.RunPayload(payload));

        var first = await service.ListResourcesAsync(limit: 2);
        Assert.True(first.Ok);
        Assert.Equal(2, first.Count);
        Assert.Equal(5, first.TotalCount);
        Assert.Equal(new string?[] { "r0", "r1" }, first.Resources!.Select(r => r.Name));
        Assert.Equal(0, first.Page!.Offset);
        Assert.True(first.Page.HasMore);
        Assert.Null(first.Page.PrevCursor);

        var second = await service.ListResourcesAsync(limit: 2, cursor: first.Page.NextCursor);
        Assert.Equal(new string?[] { "r2", "r3" }, second.Resources!.Select(r => r.Name));
        Assert.Equal(2, second.Page!.Offset);

        var third = await service.ListResourcesAsync(limit: 2, cursor: second.Page.NextCursor);
        Assert.Equal(new string?[] { "r4" }, third.Resources!.Select(r => r.Name));
        Assert.False(third.Page!.HasMore);
        Assert.Null(third.Page.NextCursor);

        var back = await service.ListResourcesAsync(limit: 2, cursor: third.Page.PrevCursor);
        Assert.Equal(new string?[] { "r2", "r3" }, back.Resources!.Select(r => r.Name));
    }

    [Fact]
    public async Task List_resources_clamps_limit_and_rejects_bad_cursor()
    {
        var resources = Enumerable.Range(0, 3)
            .Select(i => new { name = $"r{i}", state = "running" })
            .ToArray();
        var payload = JsonSerializer.Serialize(new
        {
            count = resources.Length,
            available = resources.Length,
            resources
        });
        var service = ServiceTestHarness.Service(_ => ServiceTestHarness.RunPayload(payload));

        var clamped = await service.ListResourcesAsync(limit: 9999);
        Assert.Equal(500, clamped.Page!.Limit);

        var invalid = await service.ListResourcesAsync(cursor: "garbage");
        Assert.False(invalid.Ok);
        Assert.Equal("invalid_cursor", invalid.ErrorCode);
        Assert.NotNull(invalid.Details);
        Assert.Equal("garbage", invalid.Details!["cursor"]);
    }

    [Fact]
    public async Task List_players_pages_with_total_count()
    {
        var players = new[]
        {
            new { name = "Alice", account = "alice", ping = 20 },
            new { name = "Bob", account = "bob", ping = 40 },
            new { name = "Carol", account = "carol", ping = 60 }
        };
        var payload = JsonSerializer.Serialize(new { count = players.Length, players });
        var service = ServiceTestHarness.Service(_ => ServiceTestHarness.RunPayload(payload));

        var first = await service.ListPlayersAsync(limit: 2);
        Assert.True(first.Ok);
        Assert.Equal(3, first.TotalCount);
        Assert.Equal(new string?[] { "Alice", "Bob" }, first.Players!.Select(p => p.Name));

        var second = await service.ListPlayersAsync(limit: 2, cursor: first.Page!.NextCursor);
        Assert.Equal(new string?[] { "Carol" }, second.Players!.Select(p => p.Name));
        Assert.False(second.Page!.HasMore);
    }

    [Fact]
    public async Task Tracker_history_defaults_to_the_newest_page()
    {
        var samples = Enumerable.Range(1, 5)
            .Select(i => new { at = i, players = Array.Empty<object>() })
            .ToArray();
        var payload = JsonSerializer.Serialize(new
        {
            available = true,
            now = 5,
            sampleCount = samples.Length,
            samples
        });
        var service = ServiceTestHarness.Service(_ => ServiceTestHarness.RunPayload(payload));

        var newest = await service.GetTrackerHistoryAsync(samples: 2);
        Assert.True(newest.Ok);
        Assert.Equal(5, newest.TotalSamples);
        Assert.Equal(2, newest.SampleCount);
        Assert.Equal(new long?[] { 4, 5 }, newest.Samples!.Select(s => s.At));
        Assert.Equal(3, newest.Page!.Offset);

        var older = await service.GetTrackerHistoryAsync(samples: 2, cursor: newest.Page.PrevCursor);
        Assert.Equal(new long?[] { 2, 3 }, older.Samples!.Select(s => s.At));
        Assert.Equal(1, older.Page!.Offset);

        var oldest = await service.GetTrackerHistoryAsync(samples: 2, cursor: older.Page.PrevCursor);
        Assert.Equal(new long?[] { 1, 2 }, oldest.Samples!.Select(s => s.At));
        Assert.Equal(0, oldest.Page!.Offset);
        Assert.Null(oldest.Page.PrevCursor);
    }

    [Fact]
    public async Task Tracker_events_default_to_the_newest_page_and_keep_dynamic_fields()
    {
        var events = new object[]
        {
            new { @event = "join", at = 1, ms = 10, player = "Alice" },
            new { @event = "chat", at = 2, ms = 20, player = "Alice", message = "hello" },
            new { @event = "quit", at = 3, ms = 30, player = "Bob" }
        };
        var payload = JsonSerializer.Serialize(new
        {
            available = true,
            totalEvents = events.Length,
            matched = events.Length,
            count = events.Length,
            events
        });
        var service = ServiceTestHarness.Service(_ => ServiceTestHarness.RunPayload(payload));

        var newest = await service.GetTrackerEventsAsync(count: 2, eventType: null);
        Assert.True(newest.Ok);
        Assert.Equal(3, newest.Matched);
        Assert.Equal(2, newest.Count);
        Assert.Equal(new string?[] { "chat", "quit" }, newest.Events!.Select(e => e.Event));
        Assert.Equal("hello", newest.Events![0].AdditionalFields!["message"].GetString());

        var oldest = await service.GetTrackerEventsAsync(count: 2, cursor: newest.Page!.PrevCursor);
        Assert.Equal(new string?[] { "join", "chat" }, oldest.Events!.Select(e => e.Event));
        Assert.Equal(0, oldest.Page!.Offset);
    }

    [Fact]
    public async Task Tracker_unavailable_responses_do_not_get_page_metadata()
    {
        var payload = JsonSerializer.Serialize(new
        {
            available = false,
            reason = "dev_tracker is not running",
            state = "stopped"
        });
        var service = ServiceTestHarness.Service(_ => ServiceTestHarness.RunPayload(payload));

        var history = await service.GetTrackerHistoryAsync();
        Assert.True(history.Ok);
        Assert.False(history.Available);
        Assert.Null(history.Page);

        var events = await service.GetTrackerEventsAsync();
        Assert.True(events.Ok);
        Assert.False(events.Available);
        Assert.Null(events.Page);
    }

    [Fact]
    public async Task Debug_logs_default_to_the_newest_page()
    {
        var entries = Enumerable.Range(0, 4)
            .Select(i => new
            {
                message = $"m{i}",
                level = 3,
                file = false,
                line = false,
                color = new[] { 255, 0, 0 },
                time = 1_760_000_000 + i
            })
            .ToArray();
        var payload = JsonSerializer.Serialize(entries);
        var service = ServiceTestHarness.Service(_ => ServiceTestHarness.RawPayload(payload));

        var newest = await service.GetLogsAsync(lines: 2);
        Assert.True(newest.Ok);
        Assert.Equal(4, newest.TotalCount);
        Assert.Equal(new string?[] { "m2", "m3" }, newest.Entries!.Select(e => e.Message));
        Assert.Equal(2, newest.Page!.Offset);

        var older = await service.GetLogsAsync(lines: 2, cursor: newest.Page.PrevCursor);
        Assert.Equal(new string?[] { "m0", "m1" }, older.Entries!.Select(e => e.Message));
        Assert.Null(older.Page!.PrevCursor);
    }

    [Fact]
    public async Task Server_errors_become_a_stable_failure_envelope()
    {
        var service = ServiceTestHarness.Service(
            _ => JsonSerializer.Serialize(new[] { "Error: debugCompanion is not running" }));

        var result = await service.GetServerStatusAsync();

        Assert.False(result.Ok);
        Assert.Equal("server_error", result.ErrorCode);
        Assert.Equal("debugCompanion is not running", result.Message);
    }

    [Fact]
    public async Task Invalid_json_becomes_an_invalid_response_envelope()
    {
        var service = ServiceTestHarness.Service(
            _ => ServiceTestHarness.RunPayload("{ not json"));

        var result = await service.GetServerStatusAsync();

        Assert.False(result.Ok);
        Assert.Equal("invalid_response", result.ErrorCode);
        Assert.Contains("invalid JSON", result.Message);
    }

    [Fact]
    public async Task Missing_required_arguments_fail_before_any_http_call()
    {
        var called = false;
        var service = ServiceTestHarness.Service(_ =>
        {
            called = true;
            return ServiceTestHarness.RunPayload("{}");
        });

        var resource = await service.GetResourceInfoAsync(" ");
        var player = await service.GetPlayerInfoAsync(null);
        var runCode = await service.RunCodeAsync("");

        Assert.Equal("invalid_argument", resource.ErrorCode);
        Assert.Equal("invalid_argument", player.ErrorCode);
        Assert.Equal("invalid_argument", runCode.ErrorCode);
        Assert.False(called);
    }

    [Fact]
    public void Structured_tool_result_can_be_serialized_after_pagination()
    {
        // Guards the MCP output-schema contract: every paged result carries the
        // envelope, the payload and page metadata.
        var page = PageInfo.Tail(50, 20);
        var result = new MtaDebugCompanionMcp.Common.Models.TrackerHistoryResult
        {
            Available = true,
            TotalSamples = 50,
            SampleCount = 20,
            Samples = [],
            Page = page
        };

        var call = ToolResults.ToCallToolResult(result);
        var structured = call.StructuredContent!.Value;

        Assert.True(structured.GetProperty("ok").GetBoolean());
        Assert.Equal(50, structured.GetProperty("totalSamples").GetInt32());
        Assert.Equal(30, structured.GetProperty("page").GetProperty("offset").GetInt32());
    }
}

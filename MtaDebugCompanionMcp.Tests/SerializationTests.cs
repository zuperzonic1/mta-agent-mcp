using System.Text.Json;
using ModelContextProtocol.Protocol;
using MtaDebugCompanionMcp.Common.Contracts;
using MtaDebugCompanionMcp.Common.Models;
using Xunit;

namespace MtaDebugCompanionMcp.Tests;

public class SerializationTests
{
    [Fact]
    public void Server_status_uses_camel_case_and_includes_envelope()
    {
        var result = new ServerStatusResult
        {
            ServerName = "San Andreas",
            UptimeSeconds = 1234,
            Players = 3,
            MaxPlayers = 100,
            Resources = new ResourceStateCounts
            {
                Total = 10,
                Running = 8,
                Loaded = 1,
                Stopped = 1,
                Failed = 0
            },
            Ports = new ServerPorts { Game = 22003, Http = 22005 },
            Now = 1_760_000_000
        };

        var json = ToolResults.Serialize(result);
        var raw = json.GetRawText();

        Assert.Contains("\"serverName\"", raw);
        Assert.Contains("\"uptimeSeconds\"", raw);
        Assert.Contains("\"maxPlayers\"", raw);
        Assert.Contains("\"generatedAtUtc\"", raw);
        Assert.DoesNotContain("\"ServerName\"", raw);

        using var document = JsonDocument.Parse(raw);
        var root = document.RootElement;
        Assert.Equal("San Andreas", root.GetProperty("serverName").GetString());
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("errorCode").ValueKind);
        Assert.Equal(JsonValueKind.String, root.GetProperty("generatedAtUtc").ValueKind);
        Assert.Equal(8, root.GetProperty("resources").GetProperty("running").GetInt32());
        Assert.Equal(22005, root.GetProperty("ports").GetProperty("http").GetInt32());
    }

    [Fact]
    public void Nullable_fields_are_emitted_explicitly()
    {
        var entry = new DebugLogEntry
        {
            Message = "no source",
            Level = 4,
            File = null,
            Line = null,
            Color = [255, 128, 0],
            Time = 1_760_000_000
        };

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(entry, ToolResults.Json));
        var root = document.RootElement;

        Assert.Equal(JsonValueKind.Null, root.GetProperty("file").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("line").ValueKind);
        Assert.Equal(255, root.GetProperty("color")[0].GetInt32());
    }

    [Fact]
    public void Payload_text_keeps_legacy_shape_without_envelope()
    {
        var result = new ServerStatusResult
        {
            ServerName = "Legacy",
            Players = 1,
            MaxPlayers = 32
        };

        var text = ToolResults.PayloadText(result);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;

        Assert.Equal("Legacy", root.GetProperty("serverName").GetString());
        Assert.False(root.TryGetProperty("ok", out _));
        Assert.False(root.TryGetProperty("generatedAtUtc", out _));
        Assert.StartsWith("{", text.TrimStart());
    }

    [Fact]
    public void Error_text_is_prefixed_and_call_result_is_flagged()
    {
        var failure = ToolResult.Failure<ServerLogResult>(
            "config_missing",
            "'serverLogPath' is not configured.",
            new Dictionary<string, string?> { ["setting"] = "serverLogPath" });

        var text = ToolResults.ErrorText(failure);
        Assert.Equal("Error: 'serverLogPath' is not configured.", text);

        var call = ToolResults.ToCallToolResult(failure);
        Assert.True(call.IsError);
        var content = Assert.IsType<TextContentBlock>(Assert.Single(call.Content));
        Assert.Equal(text, content.Text);
        Assert.NotNull(call.StructuredContent);
    }

    [Fact]
    public void Success_call_result_sets_text_and_structured_content()
    {
        var result = new ListPlayersResult
        {
            Count = 0,
            TotalCount = 0,
            Players = [],
            Page = PageInfo.Create(0, 0, 100)
        };

        var call = ToolResults.ToCallToolResult(result);

        Assert.False(call.IsError);
        var content = Assert.IsType<TextContentBlock>(Assert.Single(call.Content));
        using var text = JsonDocument.Parse(content.Text);
        Assert.Empty(text.RootElement.GetProperty("players").EnumerateArray());

        var structured = call.StructuredContent!.Value;
        Assert.True(structured.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Array, structured.GetProperty("players").ValueKind);
        Assert.Equal(100, structured.GetProperty("page").GetProperty("limit").GetInt32());
    }

    [Fact]
    public void Debug_logs_keep_bare_array_text()
    {
        var result = new DebugLogsResult
        {
            Count = 2,
            TotalCount = 2,
            Entries =
            [
                new DebugLogEntry { Message = "a", Level = 3 },
                new DebugLogEntry { Message = "b", Level = 4 }
            ],
            Page = PageInfo.Create(2, 0, 100)
        };

        var text = ToolResults.ArrayText(result.Entries);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;

        Assert.Equal(JsonValueKind.Array, root.ValueKind);
        Assert.Equal(2, root.GetArrayLength());
        Assert.Equal("a", root[0].GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, root[0].GetProperty("file").ValueKind);
    }

    [Fact]
    public void Tracker_events_preserve_dynamic_fields()
    {
        var trackerEvent = new TrackerEvent
        {
            Event = "chat",
            At = 1_760_000_000,
            Ms = 42,
            AdditionalFields = new Dictionary<string, JsonElement>
            {
                ["player"] = JsonDocument.Parse("\"Alice\"").RootElement.Clone(),
                ["message"] = JsonDocument.Parse("\"hello\"").RootElement.Clone()
            }
        };

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(trackerEvent, ToolResults.Json));
        var root = document.RootElement;

        Assert.Equal("chat", root.GetProperty("event").GetString());
        Assert.Equal("Alice", root.GetProperty("player").GetString());
        Assert.Equal("hello", root.GetProperty("message").GetString());
    }

    [Fact]
    public void Page_info_serializes_camel_case_cursors()
    {
        var page = PageInfo.Create(10, 0, 4);

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(page, ToolResults.Json));
        var root = document.RootElement;

        Assert.Equal(10, root.GetProperty("total").GetInt32());
        Assert.True(root.GetProperty("hasMore").GetBoolean());
        Assert.Equal(JsonValueKind.String, root.GetProperty("nextCursor").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("prevCursor").ValueKind);
    }

    [Fact]
    public void Resource_action_legacy_text_is_preserved()
    {
        var started = new ResourceActionResult
        {
            Action = "start",
            Name = "my-resource",
            Found = true,
            BeforeState = "loaded",
            AfterState = "running",
            ActionSucceeded = true
        };
        Assert.Equal("Started resource 'my-resource' (loaded -> running).", started.ToLegacyText());

        var missing = new ResourceActionResult
        {
            Action = "start",
            Name = "missing",
            Found = false
        };
        Assert.Contains("was not found", missing.ToLegacyText());
    }
}

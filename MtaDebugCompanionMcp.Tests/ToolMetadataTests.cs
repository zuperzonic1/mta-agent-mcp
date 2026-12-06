using System.Reflection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Models;
using MtaDebugCompanionMcp.Common.Tools;
using Xunit;
using ListResourcesResult = MtaDebugCompanionMcp.Common.Models.ListResourcesResult;

namespace MtaDebugCompanionMcp.Tests;

public class ToolMetadataTests
{
    private static readonly Dictionary<string, Type> StructuredTools = new()
    {
        ["GetServerStatus"] = typeof(ServerStatusResult),
        ["GetServerLog"] = typeof(ServerLogResult),
        ["GetLogs"] = typeof(DebugLogsResult),
        ["RunCode"] = typeof(RunCodeResult),
        ["ListResources"] = typeof(ListResourcesResult),
        ["GetResourceInfo"] = typeof(GetResourceInfoResult),
        ["StartResource"] = typeof(ResourceActionResult),
        ["RestartResource"] = typeof(ResourceActionResult),
        ["StopResource"] = typeof(ResourceActionResult),
        ["ListPlayers"] = typeof(ListPlayersResult),
        ["GetPlayerInfo"] = typeof(GetPlayerInfoResult),
        ["GetTrackerSnapshot"] = typeof(TrackerSnapshotResult),
        ["GetTrackerHistory"] = typeof(TrackerHistoryResult),
        ["GetTrackerEvents"] = typeof(TrackerEventsResult)
    };

    private static readonly string[] LegacyToolNames =
    [
        "GetServerStatus", "GetServerLog", "GetLogs", "Screenshot", "RunCode",
        "ListResources", "GetResourceInfo", "StartResource", "RestartResource",
        "StopResource", "ListPlayers", "GetPlayerInfo", "GetTrackerSnapshot",
        "GetTrackerHistory", "GetTrackerEvents"
    ];

    private static Dictionary<string, (MethodInfo Method, McpServerToolAttribute Attribute)> Tools() =>
        typeof(MtaDebugCompanionTools)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => (Method: method, Attribute: method.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(pair => pair.Attribute is not null)
            .ToDictionary(pair => pair.Attribute!.Name ?? pair.Method.Name, pair => (pair.Method, pair.Attribute!));

    [Fact]
    public void Tool_names_are_unchanged()
    {
        var actual = Tools().Keys.OrderBy(name => name).ToArray();
        var expected = LegacyToolNames.OrderBy(name => name).ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Structured_tools_advertise_an_output_schema()
    {
        var tools = Tools();

        foreach (var (name, expectedType) in StructuredTools)
        {
            var attribute = tools[name].Attribute;
            Assert.True(attribute.UseStructuredContent, $"{name} should use structured content.");
            Assert.Equal(expectedType, attribute.OutputSchemaType);
            Assert.Equal(typeof(Task<CallToolResult>), tools[name].Method.ReturnType);
        }
    }

    [Fact]
    public void Screenshot_returns_image_content()
    {
        var attribute = Tools()["Screenshot"].Attribute;

        Assert.False(attribute.UseStructuredContent);
        Assert.Null(attribute.OutputSchemaType);
        Assert.Equal(typeof(Task<CallToolResult>), Tools()["Screenshot"].Method.ReturnType);
    }

    [Fact]
    public void Read_only_tools_are_marked_read_only()
    {
        var tools = Tools();

        foreach (var name in StructuredTools.Keys.Except(["RunCode", "StartResource", "RestartResource", "StopResource"]))
        {
            var attribute = tools[name].Attribute;
            Assert.True(attribute.ReadOnly, $"{name} should be read-only.");
            Assert.False(attribute.Destructive, $"{name} should not be destructive.");
        }
    }

    [Fact]
    public void Mutating_tools_declare_their_risk()
    {
        var tools = Tools();

        var runCode = tools["RunCode"].Attribute;
        Assert.False(runCode.ReadOnly);
        Assert.True(runCode.Destructive);
        Assert.False(runCode.Idempotent);
        Assert.True(runCode.OpenWorld);

        foreach (var name in new[] { "RestartResource", "StopResource" })
        {
            var attribute = tools[name].Attribute;
            Assert.False(attribute.ReadOnly);
            Assert.True(attribute.Destructive);
        }

        Assert.False(tools["StartResource"].Attribute.ReadOnly);
        Assert.False(tools["StartResource"].Attribute.Destructive);
    }

    [Fact]
    public void Long_running_tools_accept_cancellation_and_progress()
    {
        var tools = Tools();

        foreach (var name in new[] { "RunCode", "StartResource", "RestartResource", "StopResource" })
        {
            var parameters = tools[name].Method.GetParameters();
            Assert.Contains(parameters, p => p.ParameterType == typeof(CancellationToken));
            Assert.Contains(parameters, p => p.ParameterType == typeof(IProgress<ProgressNotificationValue>));
        }
    }

    [Fact]
    public void All_tools_accept_a_cancellation_token()
    {
        var tools = Tools();

        foreach (var (name, (method, _)) in tools.Where(pair => pair.Key != "Screenshot"))
        {
            Assert.Contains(method.GetParameters(), p => p.ParameterType == typeof(CancellationToken));
        }
    }
}

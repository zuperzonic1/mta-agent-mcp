using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Models;
using MtaDebugCompanionMcp.Common.Tools;
using Xunit;

namespace MtaDebugCompanionMcp.Tests;

public class AgentWorkflowToolMetadataTests
{
    private static Dictionary<string, (MethodInfo Method, McpServerToolAttribute Attribute)> Tools() =>
        typeof(AgentWorkflowTools)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => (Method: method, Attribute: method.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(pair => pair.Attribute is not null)
            .ToDictionary(pair => pair.Attribute!.Name ?? pair.Method.Name, pair => (pair.Method, pair.Attribute!));

    [Fact]
    public void GetAgentContext_is_the_only_structured_workflow_tool()
    {
        var tool = Tools()["GetAgentContext"];

        Assert.True(tool.Attribute.UseStructuredContent);
        Assert.Equal(typeof(AgentContextResult), tool.Attribute.OutputSchemaType);
        Assert.Equal(typeof(Task<CallToolResult>), tool.Method.ReturnType);
    }

    [Fact]
    public void Workflow_tools_are_read_only_and_cancellable()
    {
        foreach (var (name, (method, attribute)) in Tools())
        {
            Assert.True(attribute.ReadOnly, $"{name} should be read-only.");
            Assert.False(attribute.Destructive, $"{name} should not be destructive.");
            Assert.True(attribute.Idempotent, $"{name} should be idempotent.");
            Assert.Contains(method.GetParameters(), parameter => parameter.ParameterType == typeof(CancellationToken));
        }
    }
}

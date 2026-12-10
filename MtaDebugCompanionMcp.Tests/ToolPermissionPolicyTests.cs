using System.Reflection;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Configuration;
using MtaDebugCompanionMcp.Common.Security;
using MtaDebugCompanionMcp.Common.Tools;
using Xunit;

namespace MtaDebugCompanionMcp.Tests;

public class ToolPermissionPolicyTests
{
    [Fact]
    public void Every_mcp_tool_has_an_explicit_built_in_scope()
    {
        var policy = new ToolPermissionPolicy(new MtaDebugCompanionOptions());
        var registered = policy.EffectiveScopes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = typeof(MtaDebugCompanionTools).Assembly
            .GetTypes()
            .Where(type => type.GetCustomAttribute<McpServerToolTypeAttribute>() is not null)
            .SelectMany(type => type.GetMethods(
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>())
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToList();

        Assert.NotEmpty(names);
        var missing = names.Where(name => !registered.Contains(name!)).OrderBy(name => name).ToList();
        Assert.True(missing.Count == 0,
            $"Tools without an explicit scope default to admin: {string.Join(", ", missing)}");
    }

    [Theory]
    [InlineData("GetAgentContext")]
    [InlineData("WaitForPlayer")]
    [InlineData("WaitForResourceState")]
    [InlineData("WaitForLog")]
    [InlineData("GetResourceErrors")]
    [InlineData("GetConnectionDiagnostics")]
    [InlineData("ValidateResource")]
    [InlineData("ListResourceFiles")]
    [InlineData("ReadResourceFile")]
    [InlineData("SearchResourceFiles")]
    [InlineData("GetACLInfo")]
    [InlineData("GetClientState")]
    [InlineData("GetClientConsole")]
    [InlineData("CompareScreenshots")]
    [InlineData("GetGuiTree")]
    [InlineData("LintResource")]
    [InlineData("GetEventTrace")]
    [InlineData("GetCrashReport")]
    [InlineData("GetPerformanceStats")]
    [InlineData("DiffState")]
    public void Read_only_tools_remain_available_in_read_only_mode(string tool)
    {
        var policy = new ToolPermissionPolicy(new MtaDebugCompanionOptions { ReadOnly = true });

        Assert.Equal(ToolScope.Read, policy.GetEffectiveScope(tool));
        Assert.True(policy.IsAllowed(tool));
    }

    [Theory]
    [InlineData("RestartResourceSafe")]
    [InlineData("RunClientCode")]
    [InlineData("SendKey")]
    [InlineData("RunCode")]
    [InlineData("ClickGuiElement")]
    [InlineData("SetGuiText")]
    [InlineData("ScrollGuiElement")]
    [InlineData("StartEventTrace")]
    [InlineData("StopEventTrace")]
    [InlineData("CaptureState")]
    [InlineData("RunScenario")]
    public void Mutating_tools_are_hidden_in_read_only_mode(string tool)
    {
        var policy = new ToolPermissionPolicy(new MtaDebugCompanionOptions { ReadOnly = true });

        Assert.Equal(ToolScope.Disabled, policy.GetEffectiveScope(tool));
        Assert.False(policy.Authorize(tool, confirmed: true).Allowed);
    }

    [Fact]
    public void RestartResourceSafe_requires_confirmation_like_other_destructive_tools()
    {
        var policy = new ToolPermissionPolicy(new MtaDebugCompanionOptions());

        var denied = policy.Authorize("RestartResourceSafe", confirmed: false);

        Assert.False(denied.Allowed);
        Assert.True(denied.RequiresConfirmation);
        Assert.Contains("confirm", denied.DenialReason, StringComparison.OrdinalIgnoreCase);

        var allowed = policy.Authorize("RestartResourceSafe", confirmed: true);
        Assert.True(allowed.Allowed);
        Assert.Equal(ToolScope.Admin, allowed.Scope);
    }

    [Fact]
    public void Client_mutating_tools_are_admin_scoped()
    {
        var policy = new ToolPermissionPolicy(new MtaDebugCompanionOptions());

        Assert.Equal(ToolScope.Admin, policy.GetEffectiveScope("RunClientCode"));
        Assert.Equal(ToolScope.Admin, policy.GetEffectiveScope("SendKey"));
        Assert.Equal(ToolScope.Read, policy.GetEffectiveScope("GetClientState"));
    }
}




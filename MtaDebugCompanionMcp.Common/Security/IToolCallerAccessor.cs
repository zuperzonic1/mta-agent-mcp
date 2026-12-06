namespace MtaDebugCompanionMcp.Common.Security;

/// <summary>Information about the caller for audit purposes. All values are optional.</summary>
public sealed record ToolCallerInfo(string? Caller, string? RemoteAddress, string? UserAgent);

/// <summary>Provides caller information. The HTTP host supplies a richer implementation.</summary>
public interface IToolCallerAccessor
{
    ToolCallerInfo GetCurrent();
}

/// <summary>Fallback for non-HTTP hosts.</summary>
public sealed class EnvironmentToolCallerAccessor : IToolCallerAccessor
{
    public ToolCallerInfo GetCurrent() => new(
        $"{Environment.UserName}@{Environment.MachineName}",
        RemoteAddress: null,
        UserAgent: "in-process");
}

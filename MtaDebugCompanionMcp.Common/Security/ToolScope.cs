namespace MtaDebugCompanionMcp.Common.Security;

/// <summary>Coarse permission level for an MCP tool.</summary>
public enum ToolScope
{
    Disabled = 0,
    Read = 1,
    Write = 2,
    Admin = 3,
}

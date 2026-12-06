using Microsoft.AspNetCore.Http;
using MtaDebugCompanionMcp.Common.Security;

namespace MtaDebugCompanionMcp.Http.Security;

/// <summary>
/// Reads caller identity from the current HTTP request. A reverse proxy or client can
/// set X-MCP-Caller; otherwise an authenticated ASP.NET user is used. Session ID is
/// captured separately from the MCP server context.
/// </summary>
public sealed class HttpToolCallerAccessor(IHttpContextAccessor accessor) : IToolCallerAccessor
{
    public ToolCallerInfo GetCurrent()
    {
        var http = accessor.HttpContext;
        if (http is null)
        {
            return new ToolCallerInfo(null, null, null);
        }

        var caller = FirstHeader(http, "X-MCP-Caller")
                     ?? FirstHeader(http, "X-Forwarded-User")
                     ?? http.User?.Identity?.Name;

        var userAgent = FirstHeader(http, "User-Agent");
        return new ToolCallerInfo(
            caller,
            http.Connection.RemoteIpAddress?.ToString(),
            userAgent);
    }

    private static string? FirstHeader(HttpContext http, string name)
    {
        return http.Request.Headers.TryGetValue(name, out var value) &&
               !string.IsNullOrWhiteSpace(value.ToString())
            ? value.ToString()
            : null;
    }
}

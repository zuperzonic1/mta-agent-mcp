using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace MtaDebugCompanionMcp.Common.Security;

/// <summary>
/// Request filters that enforce permissions and confirmation, audit every call and
/// redact secrets from results. Filters are static so the MCP SDK can install them
/// without constructing services before the DI container is complete.
/// </summary>
public static class ToolSecurityFilters
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> CallTool(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next)
    {
        return async (context, cancellationToken) =>
        {
            var services = context.Services
                ?? throw new InvalidOperationException("MCP request has no service provider.");
            var toolName = context.Params?.Name ?? "(unknown)";
            var policy = services.GetRequiredService<ToolPermissionPolicy>();
            var redactor = services.GetRequiredService<SecretRedactor>();
            var audit = services.GetRequiredService<AuditLogger>();
            var caller = services.GetService<IToolCallerAccessor>()?.GetCurrent();
            var confirmed = HasConfirmation(context.Params?.Arguments);
            var authorization = policy.Authorize(toolName, confirmed);
            var argumentsSummary = SummarizeArguments(context.Params?.Arguments, redactor);
            var sessionId = context.Server?.SessionId;
            var stopwatch = Stopwatch.StartNew();

            if (!authorization.Allowed)
            {
                stopwatch.Stop();
                await audit.WriteAsync(new AuditRecord(
                    Tool: toolName,
                    Scope: ToolPermissionPolicy.ToName(authorization.Scope),
                    Outcome: authorization.RequiresConfirmation ? "confirmation-required" : "denied",
                    Arguments: argumentsSummary,
                    DurationMs: stopwatch.ElapsedMilliseconds,
                    Caller: caller?.Caller,
                    SessionId: sessionId,
                    RemoteAddress: caller?.RemoteAddress,
                    UserAgent: caller?.UserAgent,
                    Detail: authorization.DenialReason));

                return new CallToolResult
                {
                    IsError = true,
                    Content =
                    [
                        new TextContentBlock
                        {
                            Text = redactor.Redact("Error: " + authorization.DenialReason),
                        },
                    ],
                };
            }

            try
            {
                var result = await next(context, cancellationToken).ConfigureAwait(false);
                stopwatch.Stop();

                var isError = result.IsError == true ||
                              (result.Content?.OfType<TextContentBlock>().Any(block =>
                                  block.Text?.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) == true) ?? false);

                var detail = isError ? FirstText(result, 500) : null;
                RedactContent(result, redactor);

                await audit.WriteAsync(new AuditRecord(
                    Tool: toolName,
                    Scope: ToolPermissionPolicy.ToName(authorization.Scope),
                    Outcome: isError ? "error" : "success",
                    Arguments: argumentsSummary,
                    DurationMs: stopwatch.ElapsedMilliseconds,
                    Caller: caller?.Caller,
                    SessionId: sessionId,
                    RemoteAddress: caller?.RemoteAddress,
                    UserAgent: caller?.UserAgent,
                    Detail: detail));

                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                stopwatch.Stop();
                await audit.WriteAsync(new AuditRecord(
                    Tool: toolName,
                    Scope: ToolPermissionPolicy.ToName(authorization.Scope),
                    Outcome: "cancelled",
                    Arguments: argumentsSummary,
                    DurationMs: stopwatch.ElapsedMilliseconds,
                    Caller: caller?.Caller,
                    SessionId: sessionId,
                    RemoteAddress: caller?.RemoteAddress,
                    UserAgent: caller?.UserAgent,
                    Detail: "The MCP request was cancelled by the client."));
                throw;
            }
            catch (Exception exception)
            {
                stopwatch.Stop();
                await audit.WriteAsync(new AuditRecord(
                    Tool: toolName,
                    Scope: ToolPermissionPolicy.ToName(authorization.Scope),
                    Outcome: "exception",
                    Arguments: argumentsSummary,
                    DurationMs: stopwatch.ElapsedMilliseconds,
                    Caller: caller?.Caller,
                    SessionId: sessionId,
                    RemoteAddress: caller?.RemoteAddress,
                    UserAgent: caller?.UserAgent,
                    Detail: exception.Message));
                throw;
            }
        };
    }

    public static McpRequestHandler<ListToolsRequestParams, ListToolsResult> ListTools(
        McpRequestHandler<ListToolsRequestParams, ListToolsResult> next)
    {
        return async (context, cancellationToken) =>
        {
            var result = await next(context, cancellationToken).ConfigureAwait(false);
            var services = context.Services
                ?? throw new InvalidOperationException("MCP request has no service provider.");
            var policy = services.GetRequiredService<ToolPermissionPolicy>();
            if (result.Tools is { } tools)
            {
                for (var i = tools.Count - 1; i >= 0; i--)
                {
                    if (!policy.IsAllowed(tools[i].Name))
                    {
                        tools.RemoveAt(i);
                    }
                }
            }

            return result;
        };
    }

    private static bool HasConfirmation(IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null)
        {
            return false;
        }

        if (arguments.TryGetValue("confirm", out var confirm))
        {
            if (confirm.ValueKind == JsonValueKind.True)
            {
                return true;
            }

            if (confirm.ValueKind == JsonValueKind.String &&
                bool.TryParse(confirm.GetString(), out var parsed))
            {
                return parsed;
            }
        }

        // Also accept a literal token in confirmToken for clients that cannot send booleans.
        return arguments.TryGetValue("confirmToken", out var token) &&
               token.ValueKind == JsonValueKind.String &&
               string.Equals(token.GetString(), "confirm", StringComparison.OrdinalIgnoreCase);
    }

    private static string SummarizeArguments(
        IDictionary<string, JsonElement>? arguments,
        SecretRedactor redactor)
    {
        if (arguments is null || arguments.Count == 0)
        {
            return "{}";
        }

        var parts = new List<string>(arguments.Count);
        foreach (var (name, value) in arguments)
        {
            var raw = value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : value.GetRawText();
            parts.Add($"{name}={redactor.Redact(raw)}");
        }

        return string.Join(", ", parts);
    }

    private static string? FirstText(CallToolResult result, int maxLength)
    {
        var text = result.Content?
            .OfType<TextContentBlock>()
            .Select(block => block.Text)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return text.Length <= maxLength ? text : text[..maxLength] + "…";
    }

    private static void RedactContent(CallToolResult result, SecretRedactor redactor)
    {
        if (result.Content is null)
        {
            return;
        }

        foreach (var block in result.Content.OfType<TextContentBlock>())
        {
            if (block.Text is not null)
            {
                block.Text = redactor.Redact(block.Text);
            }
        }
    }
}

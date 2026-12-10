using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

public sealed class ScenarioStep
{
    [JsonPropertyName("label")]
    [Description("Optional human-readable step name.")]
    public string? Label { get; set; }

    [JsonPropertyName("target")]
    [Description("server or client. Omit for server.")]
    public string? Target { get; set; }

    [JsonPropertyName("code")]
    [Description("Lua to run. Server steps should return JSON via toJSON(...). Client steps are wrapped in 'return' by the bridge.")]
    public string? Code { get; set; }

    [JsonPropertyName("delayMs")]
    [Description("Wait before running this step, 0..10000 ms.")]
    public int DelayMs { get; set; }
}

/// <summary>
/// Runs a short, ordered server/client Lua scenario against any MTA resource.
/// This is intentionally a thin orchestrator: it does not know about JFM or any
/// game mode, and each step uses the same sandbox as RunCode/RunClientCode.
/// </summary>
[McpServerToolType]
[Description("Run an ordered server/client Lua scenario for repeatable multi-step MTA tests.")]
public sealed class ScenarioTools(MtaDebugService server, MtaClientDebugService client)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [McpServerTool(
        Name = nameof(RunScenario),
        ReadOnly = false,
        Destructive = true,
        Idempotent = false)]
    [Description("""
        Run up to 50 ordered Lua steps across the server and one MTA client in a single call.
        Each step has target=server|client (default server), optional delayMs (0..10000) and code.
        Server steps must return JSON with toJSON(...); client steps are normal client Lua.
        Stops at the first failed step unless continueOnError=true. Returns per-step output and timings.
        This is generic MTA orchestration: it does not reference any specific resource or game mode.
        Requires confirm=true because steps can change server/client state.
        """)]
    public async Task<string> RunScenario(
        [Description("Ordered scenario steps.")] List<ScenarioStep> steps,
        [Description("Client player name/account/fragment for client steps.")] string? player = null,
        [Description("Continue after a failed step.")] bool continueOnError = false,
        [Description("Explicitly confirm running arbitrary Lua steps.")] bool confirm = false,
        CancellationToken cancellationToken = default)
    {
        if (!confirm)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "confirm=true is required to run a scenario"
            }, Json);
        }

        if (steps is null || steps.Count == 0)
        {
            return JsonSerializer.Serialize(new { ok = false, error = "steps are required" }, Json);
        }

        if (steps.Count > 50)
        {
            return JsonSerializer.Serialize(new { ok = false, error = "at most 50 steps are allowed" }, Json);
        }

        var started = DateTime.UtcNow;
        var results = new List<object>();
        var failed = false;

        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            var label = string.IsNullOrWhiteSpace(step.Label) ? $"step {index + 1}" : step.Label!;
            var stepStarted = DateTime.UtcNow;
            object result;

            try
            {
                if (step.DelayMs > 0)
                {
                    await Task.Delay(Math.Clamp(step.DelayMs, 0, 10_000), cancellationToken);
                }

                var target = (step.Target ?? "server").Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(step.Code))
                {
                    result = new { ok = false, error = "code is required" };
                    failed = true;
                }
                else
                {
                    // The debug bridge evaluates an expression; accept the common
                    // "return <expression>" form as well so agents can paste either.
                    var code = step.Code.Trim();
                    if (code.StartsWith("return ", StringComparison.OrdinalIgnoreCase))
                    {
                        code = code[7..].TrimStart();
                    }

                    if (target is "server" or "s")
                    {
                        var output = await server.QueryJsonAsync(code, cancellationToken);
                        result = new { ok = true, target = "server", output };
                    }
                    else if (target is "client" or "c")
                    {
                        var output = await client.RunClientCode(player, code, 10_000);
                        result = new { ok = true, target = "client", output };
                    }
                    else
                    {
                        result = new { ok = false, error = "target must be server or client" };
                        failed = true;
                    }
                }
            }
            catch (Exception ex)
            {
                result = new { ok = false, error = ex.Message };
                failed = true;
            }

            results.Add(new
            {
                index,
                label,
                elapsedMs = (int)(DateTime.UtcNow - stepStarted).TotalMilliseconds,
                result
            });

            if (failed && !continueOnError)
            {
                break;
            }
        }

        return JsonSerializer.Serialize(new
        {
            ok = !failed,
            total = steps.Count,
            executed = results.Count,
            elapsedMs = (int)(DateTime.UtcNow - started).TotalMilliseconds,
            steps = results
        }, Json);
    }
}

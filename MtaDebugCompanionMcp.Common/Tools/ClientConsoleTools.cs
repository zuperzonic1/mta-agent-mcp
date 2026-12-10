using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>
/// Reads the client-side debug console ring buffer installed by debugCompanion.
/// This is generic tooling: it reports client Lua/debug messages, not JFM data.
/// </summary>
[McpServerToolType]
[Description("Read recent MTA client debug/console messages captured by debugCompanion.")]
public sealed class ClientConsoleTools(MtaClientDebugService client)
{
    [McpServerTool(
        Name = nameof(GetClientConsole),
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Return the most recent client-side debug/console messages captured by the
        debugCompanion client resource. This includes onClientDebugMessage output
        (Lua errors and debug messages) for the selected player's client.
        The buffer is capped at 200 entries; use lines=1..200.
        """)]
    public Task<string> GetClientConsole(
        [Description("Online player name, account name, or unique name fragment.")] string player,
        [Description("Number of recent lines to return (1..200).")] int lines = 50) =>
        client.GetClientConsole(player, lines);
}

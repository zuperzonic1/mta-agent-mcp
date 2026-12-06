using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>Read-only server-side world inspection and log-derived developer output.</summary>
[McpServerToolType]
[Description("Read-only inspection of the MTA element tree, nearby elements, element data, recent chat and recent command/log output.")]
public class MtaInspectionTools(MtaDebugService debug)
{
    private const string MtaLogoUrl = "https://wiki.multitheftauto.com/images/thumb/5/58/Mtalogo.png/100px-Mtalogo.png";

    [McpServerTool(Name = nameof(GetElementTree), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("""
        Walk the server element tree from 'root' (default), an element ID, a player name or a resource name.
        Returns bounded, paginated rows with id, type, name and depth. depth is 1-10, limit 1-500; use
        offset with nextOffset to continue. Results are capped at 10000 scanned elements.
        """)]
    public Task<string> GetElementTree(
        string? root = null,
        int depth = 3,
        int limit = 100,
        int offset = 0,
        string? type = null,
        CancellationToken cancellationToken = default) =>
        debug.GetElementTree(root, depth, limit, offset, type, cancellationToken);

    [McpServerTool(Name = nameof(GetNearbyElements), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("""
        List elements near a player (by name/fragment) or explicit x/y/z coordinates, sorted by distance.
        radius is 1-500 and limit 1-500. Only the source player's dimension is searched. Useful for
        finding vehicles, peds, objects and pickups around a reported position.
        """)]
    public Task<string> GetNearbyElements(
        string? player = null,
        double? x = null,
        double? y = null,
        double? z = null,
        double radius = 50,
        string? type = null,
        int limit = 50,
        CancellationToken cancellationToken = default) =>
        debug.GetNearbyElements(player, x, y, z, radius, type, limit, cancellationToken);

    [McpServerTool(Name = nameof(GetElementData), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("""
        Read MTA element data (custom element data) for an element ID, player name, resource name or 'root'.
        Omit 'key' to list all keys; provide 'key' for one value. limit 1-500 and offset support pagination.
        Table values are returned as a nested JSON string under value.json.
        """)]
    public Task<string> GetElementData(
        string? element = null,
        string? key = null,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default) =>
        debug.GetElementData(element, key, limit, offset, cancellationToken);

    [McpServerTool(Name = nameof(GetRecentChat), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("Get recent chat events from the dev_tracker resource (newest last), optionally bounded by count (1-200). Requires dev_tracker to be running.")]
    public Task<string> GetRecentChat(int count = 50, CancellationToken cancellationToken = default) =>
        debug.GetRecentChat(count, cancellationToken);

    [McpServerTool(Name = nameof(GetCommandOutput), IconSource = MtaLogoUrl, ReadOnly = true)]
    [Description("""
        Get recent debug output and, when serverLogPath is configured, server.log lines. Filter with a
        command/script name or message fragment; lines is 1-200. Useful for seeing the output of a
        command run through RunCode or the server console.
        """)]
    public Task<string> GetCommandOutput(
        string? command = null,
        int lines = 100,
        CancellationToken cancellationToken = default) =>
        debug.GetCommandOutput(command, lines, cancellationToken);
}

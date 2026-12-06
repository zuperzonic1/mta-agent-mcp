using System.ComponentModel;
using ModelContextProtocol.Server;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common.Tools;

/// <summary>
/// Safer resource workflow: compile-only validation, guarded restart with
/// optional state rollback, and read-only ACL inspection.
/// </summary>
[McpServerToolType]
[Description("Validate Lua before a restart, restart with load-error reporting, and inspect ACL membership read-only.")]
public class ResourceSafetyTools(ResourceSafetyService safety)
{
    private const string MtaLogoUrl = "https://wiki.multitheftauto.com/images/thumb/5/58/Mtalogo.png/100px-Mtalogo.png";

    [McpServerTool(
        Name = nameof(ValidateResource),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Compile-check a resource's Lua files before restarting it. Locates the resource from serverLogPath, reads
        meta.xml, and sends each script to MTA's loadstring() compile-only check (the source is never executed).
        Returns valid, checkedCount, failedCount, skippedCount and per-file syntax errors. Returns available:false
        with a reason when serverLogPath, the resource directory or the MTA parser is unavailable. Limits: 200
        files, 256 KiB per file, 2 MiB total; skipped files make valid=false.
        """)]
    public Task<string> ValidateResource(string name, CancellationToken cancellationToken = default) =>
        safety.ValidateResourceAsync(name, cancellationToken);

    [McpServerTool(
        Name = nameof(RestartResourceSafe),
        IconSource = MtaLogoUrl,
        ReadOnly = false,
        Destructive = true,
        Idempotent = false)]
    [Description("""
        Validate first, then restart a resource only when every Lua file compiles. Reports before/after state,
        restart acceptance, getResourceLoadFailureReason, and errors/warnings logged since the restart. Set
        rollbackOnFailure=true to best-effort restore the previous running/stopped state on failure; rollback does
        not undo file edits. Static validation cannot catch runtime errors, so read the returned load/errors data.
        """)]
    public Task<string> RestartResourceSafe(
        string name,
        bool rollbackOnFailure = false,
        CancellationToken cancellationToken = default) =>
        safety.RestartResourceSafeAsync(name, rollbackOnFailure, cancellationToken);

    [McpServerTool(
        Name = nameof(GetACLInfo),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Read-only ACL diagnostics. With no subject, returns every ACL with its rights and every group with its
        objects and ACLs. With a subject, resolves a group (name or group.<name>) or an object such as
        user.<account> / resource.<name>, and returns its groups and effective rights (union of attached ACLs).
        Returns found:false for an unknown object. No ACL changes are made.
        """)]
    public Task<string> GetACLInfo(string? subject = null, CancellationToken cancellationToken = default) =>
        safety.GetACLInfoAsync(subject, cancellationToken);
}

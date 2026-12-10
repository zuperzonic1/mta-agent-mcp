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
        bool confirm = false,
        bool rollbackOnFailure = false,
        CancellationToken cancellationToken = default) =>
        safety.RestartResourceSafeAsync(name, rollbackOnFailure, cancellationToken);

    [McpServerTool(
        Name = nameof(LintResource),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Static-analysis pass for an MTA resource: compile checks plus meta.xml integrity and high-confidence
        client/server API-side checks. Finds missing meta files, duplicate references, debug exports left in a
        public build, and calls such as a client-only GUI/camera function from a server script. Returns
        errorCount, warningCount, per-check file/line/message and valid. Read-only; no code is executed.
        """)]
    public Task<string> LintResource(string name, CancellationToken cancellationToken = default) =>
        safety.LintResourceAsync(name, cancellationToken);

    [McpServerTool(
        Name = nameof(ListResourceFiles),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        List files inside an MTA resource discovered from serverLogPath. Returns relative paths, byte sizes and
        modification times, sorted by path. Read-only; capped at 500 files. Use ReadResourceFile or
        SearchResourceFiles for contents.
        """)]
    public Task<string> ListResourceFiles(string name, CancellationToken cancellationToken = default) =>
        safety.ListResourceFilesAsync(name, cancellationToken);

    [McpServerTool(
        Name = nameof(ReadResourceFile),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Read a UTF-8 text file inside an MTA resource discovered from serverLogPath. path must be relative to the
        resource root; traversal and unsupported/binary file types are rejected. Returns content, bytes, chars and
        truncated; maxChars is clamped to 1..200000 and files over 1 MiB are refused.
        """)]
    public Task<string> ReadResourceFile(
        string name,
        string path,
        int maxChars = 20000,
        CancellationToken cancellationToken = default) =>
        safety.ReadResourceFileAsync(name, path, maxChars, cancellationToken);

    [McpServerTool(
        Name = nameof(SearchResourceFiles),
        IconSource = MtaLogoUrl,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true)]
    [Description("""
        Search text files inside an MTA resource discovered from serverLogPath. Returns file, line and a short
        preview for each match. Skips binary/large files (256 KiB per file, 2 MiB total), caps results at 200 and
        reports truncated=true when the cap is hit. Set caseSensitive=true for an exact-case search.
        """)]
    public Task<string> SearchResourceFiles(
        string name,
        string query,
        int maxResults = 50,
        bool caseSensitive = false,
        CancellationToken cancellationToken = default) =>
        safety.SearchResourceFilesAsync(name, query, maxResults, caseSensitive, cancellationToken);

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

# MTA Agent MCP

[![CI](https://github.com/zuperzonic1/mta-agent-mcp/actions/workflows/ci.yml/badge.svg)](https://github.com/zuperzonic1/mta-agent-mcp/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)](https://dotnet.microsoft.com/)
[![MCP](https://img.shields.io/badge/Model%20Context%20Protocol-streamable%20HTTP-6f42c1)](https://modelcontextprotocol.io)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A local **Model Context Protocol (MCP)** server for AI-assisted development on a
running **Multi Theft Auto: San Andreas** server.

> **Upstream:** this project is based on
> [multitheftauto/mta-mcp-server](https://github.com/multitheftauto/mta-mcp-server).
> It is an independent derivative; the upstream project and its maintainers are
> not responsible for the changes in this repository. See [NOTICE](NOTICE).

It exposes server status, resources, players, log watching, syntax validation,
safe resource restarts, ACL diagnostics, screenshots, server-side Lua,
client-side debugging, GUI-tree inspection, resource file inspection, and
aggregate agent-context tools over one Streamable HTTP endpoint.

The server talks to a small Lua resource (`debugCompanion`) through MTA's built-in
HTTP interface. No database, game plugin, or second game client is required.

> **Trusted development use only.** The server can execute Lua and restart
> resources. Run it on a workstation you control, never expose port 5277 or the
> MTA HTTP port to the internet, and use the read-only/scope options when you do
> not need mutation.

## Features

- **One-call context.** `GetAgentContext` returns server, players, failed
  resources, and recent errors with an actionable attention list.
- **Reliable waits.** Wait for players, resource states, or log lines instead of
  guessing with sleeps.
- **Real screenshots.** Capture the MTA window as an MCP image content block.
- **Safe resource workflow.** Compile-check Lua, restart with load-error
  reporting, and inspect ACLs without making changes.
- **Resource source access.** List, read, and search files inside a deployed MTA
  resource with path-traversal protection.
- **Client debugging.** Run Lua in one player's client, inspect client state,
  send controls, and inspect any MTA GUI tree (positions, visibility, clipping).
- **Structured results.** Typed output schemas, pagination cursors, and MCP
  annotations for read-only/destructive/idempotent behavior.
- **Security controls.** Read-only mode, per-tool scopes, destructive-call
  confirmation, secret redaction, and a JSONL audit log.

### What this fork adds

This fork keeps the upstream MCP foundation and extends it with general-purpose
MTA development tools:

- **GUI testing:** inspect the full MTA GUI tree, click elements by ID/label,
  change text, and scroll panes deterministically.
- **Client console:** read the client debug ring buffer instead of guessing from
  screenshots.
- **Scenario runner:** execute ordered server/client Lua steps with timings in one
  MCP call.
- **Visual regression:** pixel-diff two PNG screenshots without native imaging
  dependencies.
- **MTA-aware linting:** validate `meta.xml`, script sides, references, and debug
  exports.
- **Agent diagnostics:** event tracing, state snapshots/diffs, crash-log scanning,
  and server performance tables.
- **Hardened tool surface:** read/write/admin scopes, required confirmations,
  audit logging, path-safety checks, and a curated 47-tool catalog.

See [CHANGELOG.md](CHANGELOG.md) for the detailed list.

## Architecture

```text
MCP client (OpenCode / Claude / Cursor / other Streamable HTTP client)
        |
        |  Streamable HTTP (stateless), http://localhost:5277
        v
MtaDebugCompanionMcp.Http
        |
        +--> MtaDebugService ----------> http://127.0.0.1:22005/debugCompanion/call/*
        |                                      |
        |                                      v
        |                               debugCompanion resource (Lua)
        |
        +--> MtaClientDebugService ----> client RPC bridge -> MTA client
        +--> ServerLogReader -----------> mods/deathmatch/logs/server.log
        +--> LogWatcherService ---------> log cursors / WaitForLog
        +--> ResourceSafetyService -----> meta.xml + Lua compile checks + files
        +--> ScreenshotService ---------> Win32 PrintWindow -> PNG
```

## Requirements

- Windows for the screenshot tool. The rest of the server targets .NET 10 and is
  primarily tested on Windows.
- [.NET SDK 10](https://dotnet.microsoft.com/download) or newer.
- A running MTA:SA server with the `debugCompanion` resource started.
- Network access from the MCP host to the MTA HTTP port, default `22005`.
- MTA server log access if you want file-based log watching and validation.

## Quick start

```powershell
git clone https://github.com/zuperzonic1/mta-agent-mcp.git
cd mta-agent-mcp

# Build and test
dotnet build .\MtaMcpServer.slnx -c Release
dotnet test .\MtaDebugCompanionMcp.Tests -c Release

# Configure your local MTA server
Copy-Item .\MtaDebugCompanionMcp.Http\appsettings.local.example.json `
          .\MtaDebugCompanionMcp.Http\appsettings.local.json
# Edit appsettings.local.json: serverHost, apiKey, serverLogPath

dotnet run --project .\MtaDebugCompanionMcp.Http -c Release
```

For a self-contained folder and the Windows launcher:

```powershell
.\scripts\publish.ps1
.\start-mcp.cmd
```

The MCP endpoint is `http://localhost:5277`. Keep the process running while your
MCP client is connected.

## Configuration

`appsettings.json` is read first, then `appsettings.local.json`, then environment
variables with the `MTA_MCP_` prefix.

| Key | Default | Purpose |
| --- | --- | --- |
| `serverHost` | `http://127.0.0.1:22005` | MTA HTTP endpoint. Prefer IPv4 `127.0.0.1`. |
| `apiKey` | required | Sent as the `api-key` header to `debugCompanion`. The resource rejects the placeholder `default`; generate a real 16+ character key first. |
| `serverLogPath` | empty | Absolute path to `mods/deathmatch/logs/server.log`. Enables log tailing, validation, and resource file tools. |
| `requestTimeoutSeconds` | `20` | Per-call timeout, clamped to 1-300. |
| `readOnly` | `false` | Hide and reject every mutating tool. |
| `requireConfirmation` | `true` | Require explicit `confirm: true` for destructive tools. |
| `toolPermissions` | empty | Per-tool overrides: `RunCode=disabled;Screenshot=write`. Scopes: `read`, `write`, `admin`, `disabled`. |
| `auditLogPath` | `logs/mcp-audit.jsonl` | Append-only JSONL audit log. |
| `auditLogDisabled` | `false` | Disable audit logging. |
| `auditMaxArgumentLength` | `500` | Truncate tool arguments in the audit log. |

Example `appsettings.local.json`:

```json
{
  "serverHost": "http://127.0.0.1:22005",
  "apiKey": "<your-debugCompanion-api-key>",
  "serverLogPath": "C:\\mta-server\\mods\\deathmatch\\logs\\server.log",
  "requestTimeoutSeconds": 20,
  "readOnly": false,
  "requireConfirmation": true
}
```

Never commit `appsettings.local.json` or a real API key. Rotate the key if it has
been exposed.

## Deploy `debugCompanion`

The repository copy is in [`Resources/debugCompanion`](Resources/debugCompanion).
Copy it into:

```text
<mta-server>/mods/deathmatch/resources/debugCompanion
```

The repository `meta.xml` ships the placeholder `default`, which disables HTTP
exports. Generate a real key with `/generatekey` as an admin (it is saved to
`settings.xml`) or set `@apiKey` yourself, then copy that key into the MCP
`apiKey`. Do not overwrite a deployed real key. Restart the resource after
copying, then verify it is running.

Client-side tools also require the resource's `client/main.lua`, so redeploy the
whole resource, not only the server exports. A client must finish loading before
client tools can answer.

## Connect an MCP client

Point any Streamable HTTP MCP client at `http://localhost:5277`.

OpenCode example:

```jsonc
{
  "mcp": {
    "servers": {
      "mta-agent": {
        "type": "remote",
        "url": "http://localhost:5277"
      }
    }
  }
}
```

If your client only supports stdio, use a local HTTP-to-stdio bridge or the
client's remote-server support. The endpoint is stateless, so no session setup is
required.

## Tool catalog

<!-- Keep this list in sync with scripts/smoke-test.ps1. -->

### Start here

| Tool | What it does |
| --- | --- |
| `GetAgentContext` | One-call server/player/resource/log/round snapshot with warnings and attention items. |
| `GetMcpHealth` | MCP process, config, and dependency health. |
| `GetConnectionDiagnostics` | Diagnose MTA HTTP, API key, log path, and port problems. |

### Server and logs

| Tool | What it does |
| --- | --- |
| `GetServerStatus` | MTA version, resource counts, player count, uptime. |
| `GetServerLog` | Tail `server.log`. |
| `GetLogs` | Read the in-memory MTA debug log. |
| `WaitForLog` | Wait for a log pattern with a clean timeout result. |
| `GetResourceErrors` | Errors and warnings for one resource. |
| `GetServerMetrics` | Lightweight runtime metrics. |
| `GetPerformanceStats` | MTA's built-in server performance table. |
| `GetCrashReport` | Scan the server log for crash/error signatures and recent matches. |
| `Screenshot` | Capture the MTA window as an image content block. |
| `CompareScreenshots` | Pixel-diff two PNG captures and report changed pixels and bounds. |

### Resources

| Tool | What it does |
| --- | --- |
| `ListResources` | List resources and states. |
| `GetResourceInfo` | Detailed resource metadata. |
| `StartResource` / `StopResource` | Resource control. |
| `RestartResourceSafe` | Validate, restart, report load errors, optional state rollback. |
| `ValidateResource` | Compile-check every Lua script without executing it. |
| `LintResource` | MTA-aware lint: meta references, duplicate/unsafe entries, script sides, debug exports. |
| `ListResourceFiles` | List files inside a deployed resource. |
| `ReadResourceFile` | Read a UTF-8 text file with traversal protection. |
| `SearchResourceFiles` | Search resource text with line previews. |
| `GetACLInfo` | Read-only ACL/group membership and effective rights. |

### Players and world

| Tool | What it does |
| --- | --- |
| `ListPlayers` | Online players and compact state, optionally filtered by dimension. |
| `GetPlayerInfo` | Detailed player/account/serial/position data. |
| `GetElementTree` | Inspect the server element tree. |
| `GetNearbyElements` | Find elements around a position. |
| `GetElementData` | Read element data by key or prefix. |

### Client debugging

| Tool | What it does |
| --- | --- |
| `RunClientCode` | Run Lua in one player's client. |
| `GetClientState` | Read client state and bridge status. |
| `GetClientConsole` | Read the client-side debug console ring buffer. |
| `GetGuiTree` | Inspect visible GUI elements, positions and clipping. |
| `ClickGuiElement` | Click a GUI element by ID or exact label. |
| `SetGuiText` | Set the text of a GUI edit/label/button. |
| `ScrollGuiElement` | Scroll a gui-scrollpane by a percentage delta. |
| `SendKey` | Send a control action to a client. |

### Agent workflow

| Tool | What it does |
| --- | --- |
| `WaitForPlayer` | Wait for a player to come online/offline. |
| `WaitForResourceState` | Wait for `running`, `loaded`, `stopped`, or `failed`. |
| `RunScenario` | Run an ordered server/client Lua scenario with per-step timings and outputs. |
| `CaptureState` / `DiffState` | Snapshot players/resources/counts, then report what changed after a test step. |
| `StartEventTrace` / `GetEventTrace` / `StopEventTrace` | Record and inspect a bounded MTA server event timeline. |

### Operations and security

| Tool | What it does |
| --- | --- |
| `GetAuditLog` | Read the audit log (admin scope). |
| `RunCode` | Execute server-side Lua (admin scope). |

Use `GetAgentContext` first. It usually replaces `GetServerStatus`, `ListPlayers`,
`ListResources`, and several `GetLogs` calls.

## Security model

- The MCP is a **local developer tool**. Do not bind it to a public interface.
- `RunCode` and client code execution are admin-scoped and destructive.
- Destructive tools require `confirm: true` unless you disable confirmation.
- `readOnly: true` is an absolute ceiling: mutating tools are hidden and rejected.
- Use `toolPermissions` to restrict individual tools to `read`, `write`, `admin`,
  or `disabled`.
- The audit log records tool calls, arguments (truncated), caller, and outcome.
- The API key is redacted from diagnostics and errors.
- Resource file tools reject absolute paths, traversal, binary files, and files
  over 1 MiB.

See [`SECURITY.md`](SECURITY.md) for reporting and deployment guidance.

## Agent skill

[`skills/mta-agent-mcp/SKILL.md`](skills/mta-agent-mcp/SKILL.md) is a portable
agent skill that teaches an AI client how to use the server safely and
effectively: first calls, resource/player/GUI workflows, the tool map, Lua
patterns, and common pitfalls. Copy the `skills/mta-agent-mcp` directory into
your client's skill folder, or point the client at it directly.

## Development

```powershell
dotnet build .\MtaMcpServer.slnx -c Release
dotnet test .\MtaDebugCompanionMcp.Tests -c Release
```

Live smoke test against a running MTA server:

```powershell
.\scripts\smoke-test.ps1 -McpUrl http://localhost:5277
```

The smoke test is read-only except for explicit checks that require a test
resource. It expects `serverLogPath` and a deployed `debugCompanion`.

Repository layout:

```text
MtaDebugCompanionMcp.Common/   services, security, tools, DTOs
MtaDebugCompanionMcp.Http/     Streamable HTTP host (port 5277)
MtaDebugCompanionMcp.Tests/    xUnit tests
MtaWikiMcp.*/                  separate MTA Wiki MCP projects
Resources/debugCompanion/      Lua resource and client bridge
scripts/                       smoke, publish, and client tests
skills/mta-agent-mcp/          portable agent skill for this server
```

## Troubleshooting

| Problem | Fix |
| --- | --- |
| MCP not listening on 5277 | Check the process output; stop any old listener first. |
| `debugCompanion` returns 401 | The `api-key` header and resource `@apiKey` setting must match. |
| `debugCompanion` unreachable | Confirm MTA is running and HTTP port `22005` is listening on IPv4. |
| Screenshot says no MTA window | Run the MCP in the same desktop session and keep the MTA window available. |
| Client tools time out | Redeploy the whole `debugCompanion` resource and let the client finish loading. |
| `serverLogPath` tools unavailable | Set `serverLogPath` to the real `mods/deathmatch/logs/server.log`. |

## Disclaimer

This project is not affiliated with or endorsed by the Multi Theft Auto team.
Multi Theft Auto and Grand Theft Auto are trademarks of their respective owners.
Use it only on servers and clients you are authorized to test.

## License and provenance

Original code in this repository is released under the [MIT License](LICENSE).
See [`NOTICE.md`](NOTICE.md) for upstream provenance, MTA Wiki attribution, and
the unresolved upstream license status. The repository is kept private until
those rights are confirmed.

Multi Theft Auto and Grand Theft Auto are trademarks of their respective owners.
MTA Wiki content is used under its own terms; see the NOTICE for details.

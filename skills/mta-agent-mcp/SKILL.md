---
name: mta-agent-mcp
description: Use the MTA Agent MCP server to inspect and operate any Multi Theft Auto: San Andreas server through the debugCompanion resource. Covers server status, resources, players, logs, Lua evaluation, screenshots, client debugging, GUI inspection, and safe restarts.
---

# MTA Agent MCP

Use this skill when an MTA:SA server is running and the `mta-debug-companion`
MCP server is available. The tools are general-purpose: they work with any MTA
resource, not a specific game mode.

## Safety first

- Call `GetMcpHealth` before assuming the bridge is healthy.
- `RunCode`, `RunClientCode`, `SendKey`, `RestartResourceSafe`, and `StopResource` require `confirm: true`.
- Never put API keys, passwords, or private player data into Lua, chat, logs, or
  tool arguments that are written to an audit log.
- Prefer purpose-built read tools over `RunCode`.
- Use `RestartResourceSafe` when you need a restart plus load-error reporting.

## First calls

1. `GetMcpHealth` — MCP process, config, dependencies.
2. `GetServerStatus` — server name, uptime, ports, resource counts.
3. `GetAgentContext` — server, players, failed resources, recent errors.
4. `GetConnectionDiagnostics` if any call fails.

## Common workflows

**Inspect a resource**
`ListResources` → `GetResourceInfo` → `GetResourceErrors` → `ListResourceFiles` →
`ReadResourceFile` / `SearchResourceFiles` → `ValidateResource`.

**Change and verify**
`ValidateResource` → `RestartResourceSafe` → `WaitForLog` / `WaitForResourceState`
→ `GetResourceErrors` → confirm the new state.

**Find a player issue**
`ListPlayers` → `GetPlayerInfo` → `GetClientState` → `RunClientCode` (confirm) →
`GetLogs` / `GetServerLog`.

**Inspect a GUI**
`GetGuiTree` returns windows, buttons, labels, grids, positions, visibility and
clipping for the connected player. Use it instead of guessing screen coordinates.
Then use `ClickGuiElement`, `SetGuiText`, or `ScrollGuiElement` with the element
ID or exact label. These are deterministic UI-test helpers, not raw mouse input.
`GetClientConsole` reads the client debug ring buffer. `RunScenario` runs an
ordered server/client Lua scenario and returns per-step timings and outputs.

**Lint before restart**
`LintResource` checks `meta.xml` references, duplicate/unsafe entries, script-side
API misuse, and leftover debug exports. It is read-only and complements
`ValidateResource`.

**Prove a change**
`CaptureState` -> perform the test action -> `DiffState` shows added/removed
players/resources and changed fields. For ordering bugs, `StartEventTrace`,
`GetEventTrace`, then `StopEventTrace` records a bounded server event timeline.

**Visual check**
`Screenshot` returns an image content block. The MTA window must exist and be
available in the same desktop session.

## Useful tool map

| Need | Tools |
| --- | --- |
| Server health | `GetServerStatus`, `GetServerMetrics`, `GetMcpHealth` |
| Resources | `ListResources`, `GetResourceInfo`, `GetResourceErrors`, `ValidateResource`, `LintResource` |
| Resource source | `ListResourceFiles`, `ReadResourceFile`, `SearchResourceFiles` |
| Players | `ListPlayers`, `GetPlayerInfo` (pass `dimension` to `ListPlayers` for a dimension filter) |
| Logs | `GetLogs`, `GetServerLog`, `GetResourceErrors`, `GetCrashReport`, `WaitForLog` |
| Lua | `RunCode`, `RunClientCode` |
| Client | `GetClientState`, `GetClientConsole`, `SendKey`, `GetGuiTree`, `ClickGuiElement`, `SetGuiText`, `ScrollGuiElement`, `CompareScreenshots`, `RunScenario` |
| World | `GetElementTree`, `GetNearbyElements`, `GetElementData`, `CaptureState`, `DiffState` |
| Events | `StartEventTrace`, `GetEventTrace`, `StopEventTrace` |
| Performance | `GetServerMetrics`, `GetPerformanceStats` |
| ACL | `GetACLInfo` |
| Safety | `RestartResourceSafe`, `WaitForResourceState` |

## Examples

```lua
-- RunCode: use an IIFE for multiple statements
(function()
    local players = getElementsByType("player")
    return toJSON({ players = #players, resources = #getResources() })
end)()
```

```lua
-- GetGuiTree is read-only; use it before synthetic input
-- Then send a control, not a raw letter:
-- SendKey { player = "Name", key = "enter_exit" }
```

## debugCompanion setup

- MCP HTTP endpoint: `http://localhost:5277` by default.
- MTA HTTP endpoint: `http://127.0.0.1:22005` by default.
- The resource needs a real `@apiKey` of at least 16 characters; `default` is
  rejected. An admin can run `/generatekey` once in-game or in the server console.
- `settings.xml` stores the generated key. Keep it out of version control.
- Deploy the whole `debugCompanion` resource, including `client/`, then restart it.
- Client tools require the player to have the resource loaded.

## Pitfalls

- Do not confuse the MCP port (5277) with MTA's HTTP port (22005).
- `RunCode` is server-side; use `RunClientCode` for client-only APIs.
- Client calls time out if the client resource is not loaded or the player is not
  connected.
- Screenshot fails if MTA is minimized or no `gta_sa` window exists.
- Element and file listings are paginated; follow `nextOffset`.
- Read-only mode hides mutating tools; check `GetMcpHealth` for effective scopes.

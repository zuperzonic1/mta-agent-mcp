# Changelog

All notable changes to this project are documented here.

## [Unreleased]

### Added

- `LintResource` for MTA-aware meta, script-side, and debug-export linting.
- `ClickGuiElement`, `SetGuiText`, and `ScrollGuiElement` for deterministic client UI testing.
- `GetClientConsole` for reading the client debug console ring buffer.
- `RunScenario` for ordered, timed server/client Lua scenarios.
- `CompareScreenshots` for dependency-free PNG visual regression checks.
- `StartEventTrace`, `GetEventTrace`, and `StopEventTrace` for bounded server event timelines.
- `CaptureState` and `DiffState` for before/after world-state comparison.
- `GetCrashReport` and `GetPerformanceStats` for crash triage and server performance.
- `ListResourceFiles`, `ReadResourceFile`, and `SearchResourceFiles` for read-only
  resource source inspection.
- Public release documentation, CI, security policy, contribution guide, and
  MIT license.
- `NOTICE` and README attribution documenting the upstream
  [multitheftauto/mta-mcp-server](https://github.com/multitheftauto/mta-mcp-server)
  foundation and this fork's extensions.
- `GetAgentContext`, `WaitForPlayer`, and `WaitForResourceState`.
- General `GetGuiTree` tool and dimension filtering on `ListPlayers`.
- Security scopes, read-only mode, destructive confirmation, audit logging, and
  secret redaction.
- Structured content, pagination, and MCP annotations.
- Diagnostics and resource-safety workflow tools.
- Client debugging tools and screenshot image content.
- Portable `skills/mta-agent-mcp` agent skill and tag-based release workflow.

### Changed

- README rewritten for public use and the full 47-tool general catalog.
- Removed game-mode-specific round/tracker/chat tools so the server is generic.
- `ClickUI` removed; use `GetGuiTree` plus `SendKey` for client UI automation.
- API keys shorter than 16 characters or equal to `default` are rejected.
- Resource-file containment now resolves symlinks before comparison.
- Build/test badges and Windows-first caveat documented.

### Security

- `debugCompanion` fails closed with the placeholder API key.
- `--init-config` reads the generated key from `settings.xml` first.

## [0.1.0] - 2026-12-06

- Initial MTA Debug Companion MCP implementation: status, resources, players,
  logs, telemetry, screenshots, server-side Lua, and client debugging.

# Contributing

Thanks for improving MTA Agent MCP.

## Development setup

Requirements:

- Windows for screenshot testing
- .NET SDK 10 or newer
- A test MTA:SA server with `debugCompanion` deployed, if you are exercising live tools

```powershell
dotnet build .\MtaMcpServer.slnx -c Release
dotnet test .\MtaDebugCompanionMcp.Tests -c Release
```

If the solution build fails with `MSB3030` for `MtaWikiMcp.Stdio`, create an empty
ignored file:

```powershell
New-Item .\MtaWikiMcp.Stdio\appsettings.local.json -ItemType File -Force
```

## Pull requests

- Keep changes focused and describe the user-visible behavior.
- Add or update tests for schema, security, pagination, and error paths.
- Update `README.md` and `scripts/smoke-test.ps1` when adding or renaming a tool.
- Do not commit `appsettings.local.json`, API keys, audit logs, screenshots, or
  server logs.
- Run the unit tests before opening a PR. Run the live smoke test when your change
  touches MTA integration.

## Tool conventions

- Every tool must have an explicit scope in `ToolPermissionPolicy`.
- Read-only tools must set `ReadOnly = true`, `Destructive = false`, and usually
  `Idempotent = true`.
- Return structured JSON through `JsonToolOutput` where practical.
- Bound output: pagination, line limits, byte limits, and clear `truncated` flags.
- Reject path traversal, unsupported file types, and oversized payloads.
- Never log or return the API key.

## Security

See [`SECURITY.md`](SECURITY.md). Report vulnerabilities privately, not in a
public issue.

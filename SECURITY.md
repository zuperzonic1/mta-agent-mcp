# Security policy

## Scope

This project runs code on a development MTA server and can restart resources,
execute server-side Lua, send client controls, and read resource files. Treat it
as a **trusted-workstation tool**, not an internet-facing service.

Do not expose these ports publicly:

- MCP HTTP, default `5277`
- MTA HTTP, default `22005`

## Reporting a vulnerability

Please use GitHub's **Private vulnerability reporting** on the repository
(`Security` -> `Report a vulnerability`). Do not open a public issue for a
vulnerability involving code execution, path traversal, credential exposure, or
authentication bypass.

Include:

- affected version/commit,
- reproduction steps or proof of concept,
- expected and observed behavior,
- impact and any mitigation you have tested.

## Deployment guidance

- Keep `appsettings.local.json` untracked. It contains the `debugCompanion` API
  key and may contain local paths.
- Rotate the API key if it was committed, shared, or written to a shared log.
- Use `readOnly: true` for read-only agents.
- Use `requireConfirmation: true` (default) so destructive calls need
  `confirm: true`.
- Restrict individual tools with `toolPermissions` when an agent should not use
  code execution, screenshots, or resource control.
- Enable and protect the audit log when multiple agents or users share a host.
- Run the MCP as your own user, not as a service account with broad filesystem
  access.
- Resource file tools reject traversal and binary files, but they can read any
  text file inside a deployed resource. Do not put unrelated secrets in resource
  directories.

## Supported versions

Security fixes target the latest commit on `main`. Older commits are not
maintained.

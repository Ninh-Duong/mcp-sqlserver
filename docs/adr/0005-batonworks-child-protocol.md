# 0005: Answer the batonworks child protocol

Status: Accepted

## Context

batonworks used to know each child's tool names and output in its own code. Its child protocol (BCP, major version 1, `batonworks/docs/child-protocol.md`) moves that knowledge into the child. The child returns a manifest of what each tool means, a health report, and a result envelope, so the Hub connects it with no code of its own.

## Decision

`Mcp/BatonTools.cs` adds three tools that only the Hub calls: `baton_describe`, `baton_health` and `baton_fetch`. They are a separate tool type next to `SqlTools`, so the agent surface and its documentation checks are unchanged. `ToolResults` puts the `batonworks.result/v1` envelope in `structuredContent` of every result and leaves the text block as it was. All three tools are `ReadOnly = true` and run no SQL; `baton_health` with `connection` reuses the login test of `check_connection`.

The manifest follows protocol 1.1: every tool declares its `access` group (`data` for the tools that read or query rows and for the two snapshot readers, whose files can hold sampled values; `schema` for the rest) and its `env` argument, and `execute` is listed in `unsupported` because this MCP never writes. A snapshot reader refuses a `server_alias` that is not the one of its `env`, so it cannot get around the switch of that environment.

## Consequences

A new, renamed or re-kinded tool, or one whose access group or `env` argument changes, must update `BatonTools.Manifest` in the same change, and batonworks `scripts/check_child.py mcp-sqlserver` checks it. batonworks reads the `mssql_login` source from `baton_health` (`check: "config"`).

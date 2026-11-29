# CC-19: `connapse setup project`

The command prints the project setup instructions that Connapse's MCP `project_setup` tool serves (CON-363). It asks
the signed-in server's tool first; when the server doesn't have it (older), can't be reached, refuses the sign-in, or
no one is signed in, it prints the copy bundled with the CLI and says so on stderr. The bundled copy is the server's
`src/Connapse.Web/Mcp/Instructions/project-setup.md` at the commit in `spec/project-setup.pin.json`, and CI fails when
the two differ.

1. **Vendor the text.** Goal: bundled copy, pin and a CI check that it matches the pinned commit. Done: file embedded, CI step written.
2. **The command.** Goal: `connapse setup project` with server-first, bundled fallback. Done: builds, prints the text.
3. **Tests and docs.** Goal: tests for each path; README and CHANGELOG. Done: `dotnet test Connapse.Cli.slnx` passes.
4. **PR.** Goal: PR open, CI green, Codex review done and fixed. Done: PM told.

## Progress

- Phase 1: bundled `src/Connapse.Cli/Instructions/project-setup.md` (git blob 54b97534, same as Connapse dabe151), `spec/project-setup.pin.json`, `-text` in `.gitattributes`, CI step comparing the pin to Connapse's repository via `gh api`. Verified the `gh api` call returns the pinned blob.
- Phase 2: `connapse setup project` in `SetupCommand.cs`; calls MCP `project_setup`, falls back on unknown tool, 403, timeout, other errors, or no sign-in. Builds.
- Phase 3: 6 new tests in `SetupCommandTests.cs` (server text, unknown tool, 403, 500, signed out, embedded copy matches pin); `FakeMcpServer.ToolError`, `CommandHost.SignOut`; README and CHANGELOG. Full suite: 370 passed, 2 skipped. Next: open the PR.
- Phase 4: PR #32 open. Codex (gpt-6.1-sol) found that closing the MCP session ignored the timeout; `McpToolClient.CloseAsync` now gives up after 5 s, with a stalled-DELETE test. 371 passed; CI green. Next: wait for review or merge.

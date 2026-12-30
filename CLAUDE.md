# civil3d-mcp

An MCP server (TypeScript, `src/`) and a Civil 3D plugin with a Claude palette (C#, `plugin/`).

## Before feature work

Read `docs/roadmap.md`, then the feature's doc in `docs/features/`. Update both in the same commit as the work.

## Rules

- After every plugin change, build it into its normal bin folder: `dotnet build plugin/Civil3dMcpPlugin -c Release`
  (Civil 3D 2027, .NET 10). Only 2027 is built and tested here. The .NET 8 path (`-p:Civil3DVersion=2025` or `2026`) stays for contributors who can test those versions: don't knowingly break it (2027-only APIs go behind `#if`, like `ACSM_CLOUD`), but don't build or test it. Load `Civil3dMcpLoader.dll`, not the
  plugin, so builds work with Civil 3D open (new code runs after a restart).
- Tests: `npm test` (MCP server) and `dotnet test plugin/Civil3dMcpPlugin.Tests -c Release` (plugin code that needs no
  AutoCAD types). CI runs both.
- The lessons file (`%LOCALAPPDATA%\Civil3dMcp\claude\civil3d-tool-lessons.md`) holds general Civil 3D API facts only:
  never project, client, drawing, file or person details. Project facts go in `claude-notes.md`.
- Connectors stay on across Civil 3D sessions (saved in `palette-settings.json`). While any is on, tool search keeps
  their tools out of the context until Claude looks one up; the civil3d tools always load.

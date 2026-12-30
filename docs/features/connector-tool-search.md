# Connector tool search

**Status:** done. Built on `feat/connector-tool-search` and checked in the palette (2026-12-30): every check passed, see
"Palette results". **Goal:** find out how much context Microsoft 365 costs in a
palette session with Claude Code's tool search on and off, and decide whether the palette should turn it on.

## What the palette has today

- (Before this feature) Connectors started off each Civil 3D session (`ConnectorCatalog`, nothing saved). The Connectors menu turns them on for
  the session. `ClaudeLaunch.BuildArgs` then drops `--strict-mcp-config` and passes `allowedMcpServers` (the civil3d
  server plus the chosen connectors, claude.ai ones by URL) in `--settings`. Each connector's tool prefix goes in
  `permissions.ask`, so every connector call goes to `civil3d_approve`.
- The menu's cost figure is an estimate: `ConnectorCatalog.RecordToolCounts` counts a connector's tools in the init event,
  and `ConnectorInfo.CostText` multiplies by `TokensPerTool = 300`.
- The footer's "context 48.2k (5%)" is `CostFeature`: the input, cache-write and cache-read tokens of the latest model call,
  against `modelUsage.contextWindow` from the result event. It is a measured figure, not an estimate.
- `--tools` is `""` or `"Skill"`. `ToolSearch` is a built-in tool, so it is never offered.

## Findings (tested 2026-12-22 against Claude Code 2.1.333)

- Docs (code.claude.com, MCP page, "Configure tool search"): tool search is on by default. `ENABLE_TOOL_SEARCH` (`true`,
  `false`, `auto`, `auto:N`) controls it, also through the settings `env` field. **Leaving `ToolSearch` out of `--tools`
  loads all MCP tools upfront.** So tool search is off in every palette session today, whatever the variable says.
- A server entry can set `"alwaysLoad": true` to keep its tools upfront while others are deferred.
- `/context` (0 turns, no cost) through the palette's arguments, civil3d server plus Microsoft 365 (47 tools), Haiku:

| Setup | Total | MCP tools |
|---|---|---|
| `--tools ""` (today) | 59.2k | 43k upfront (Microsoft 365 39.8k, civil3d 3.0k) |
| `--tools ToolSearch` | 18.1k | 1.9k system tools; all 43k deferred, civil3d included |
| `--tools ToolSearch`, civil3d `alwaysLoad: true` in the MCP config | 21.1k | 3k upfront (civil3d), 40k deferred |

- The palette's estimate for Microsoft 365 is 47 × 300 = 14.1k; the real figure is about 850 tokens a tool, 39.8k.
- The init event lists all 47 Microsoft 365 tools in both modes, so `RecordToolCounts` keeps working.

Not yet measured: a real turn. `/context` is Claude Code's estimate; the footer figure comes from the API.

## Built (2026-12-30)

Built as it would ship, so the test plan below runs on the real thing:

- `ClaudeLaunch.UsesToolSearch`: true while any connector is on. Then `ToolSearch` goes in `--tools` (after `Skill`
  when skills are on) and in `--allowedTools`: it only loads tool definitions, and the connector call it leads to still
  hits the `permissions.ask` prefix rule, so it still opens the approval dialog. With no connectors nothing changes
  (`--tools ""`, `--strict-mcp-config`).
- `BuildMcpConfig` sets `"alwaysLoad": true` on the civil3d server, always (harmless when tool search is off).
- `ConnectorInfo.TokensPerTool` is 850 (was 300); the Connectors menu shows "≈40k tokens when used", and its tooltip
  says the tools load only when Claude looks one up.
- Tests: `ClaudeLaunchTests` (tool search off and on, with skills, `alwaysLoad`), `ConnectorCatalogTests` (estimate).

- Connectors stay on across Civil 3D sessions (decided 2026-12-30, after the palette results): `ConnectorCatalog`
  saves `enabledConnectors` in `palette-settings.json` on every change and reads it at start. The menu's note says so.

## Palette results (2026-12-30, Civil 3D 2027)

The four checks below, run by the user: the context figure dropped as expected with Microsoft 365 on, Claude found the
Outlook tool through `ToolSearch`, the figure with no connectors was unchanged, and the time to first answer was fine.
The Outlook search ran without the dialog and its step said "auto-approved": the call reached `civil3d_approve`, and
the user's approval setting lets connector reads run ("Let reads run", `ConnectorApproval.ChangesOnly`). So the
`permissions.ask` prefix rule still applies to tools loaded through tool search. With "every connector tool asks",
the dialog would open.

## Test plan (as run)

Run in the palette, Sonnet or Opus, Microsoft 365 on, a fresh conversation each time. Build a test copy with
`ToolSearch` added to `--tools` and `alwaysLoad: true` on the civil3d server (`ClaudeLaunch.BuildMcpConfig`).

1. "How many surfaces are in this drawing?" Read the footer's context figure. Expect about 40k less with tool search.
2. "Find my last email from <a colleague>." Check that Claude finds the Outlook tool with `ToolSearch`, that the call
   still opens the approval dialog (the `permissions.ask` prefix rule), and the context figure after the tool loads.
3. Same as 1 with no connectors (strict config, civil3d only): the figure must not change, since civil3d is `alwaysLoad`.
4. Note the time to first answer in 1 and 2 (a search adds a model step).

## Decision this drives

- If 1 to 3 hold: add `ToolSearch` to `--tools` whenever a connector is on, and `alwaysLoad: true` to the civil3d server.
  Change the menu's cost text to the deferred cost (tool names only, a few hundred tokens a connector) and say tools load
  when used. Reconsider "connectors start off each session".
- If Claude often fails to find the right tool, or the approval dialog is skipped: keep tool search off, and fix
  `TokensPerTool` (300 is about a third of the real cost for Microsoft 365), or count tokens from `/context` instead.

## Open questions

- Should the civil3d tools be deferred too, to save 3k? (Recommendation: no; they are used in almost every turn, and a
  search step each time costs more.)
- Does the `ToolSearch` tool itself need an allow rule, or does it run without approval? Check in step 2.

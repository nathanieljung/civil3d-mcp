# Claude Code plugins

**Status:** scoped. **Goal:** decide which parts of the user's Claude Code plugins (skills, agents, hooks, MCP servers)
palette sessions use, and package the Civil 3D skills (and maybe a company lessons baseline) as one plugin the company
installs, instead of copying files into `%USERPROFILE%\.claude\skills`.

## What the palette has today

`ClaudeLaunch.BuildArgs` starts `claude -p` in the work folder (`%LOCALAPPDATA%\Civil3dMcp\claude`,
`ClaudePaths.WorkDir`) with:

- `--tools ""`, or `--tools Skill` when skills are on: no shell, file, web or Agent tool.
- `--mcp-config mcp-config.json` (written each turn by `ClaudeSession.BuildStartInfo`: node, the repo's
  `build\index.js`, `CIVIL3D_PORT`, `CIVIL3D_APPROVAL_TOOL`, `CIVIL3D_PROJECT_TERMS`), plus `--strict-mcp-config`
  when no connectors are on, or `allowedMcpServers` (`ConnectorCatalog.BuildAllowlistSettings`) for the chosen ones.
- `--settings` JSON with `disableAllHooks: true`, `permissions.ask` for `civil3d_execute` and every connector, and
  `skillOverrides` turning off every known skill except those on in the Skills menu (`SkillCatalog.BuildOverrides`).
- Skills come from `SkillCatalog`: a scan of `%USERPROFILE%\.claude\skills` plus the names in each session's init
  event (so plugin skills such as `toole-design-templates:toole-design-templates` already appear in the menu).
- `DefaultSkills\civil3d-handoff` ships with the plugin build and is copied into the user skills folder once
  (`SkillCatalog.InstallDefaults`). `civil3d-exhibits` lives only in one user's skills folder.
- Lessons are shared by hand: Settings, Lessons, Export and Import (`LessonsFeature.cs`).

## Findings (2026-12-22, Claude Code 2.1.333, palette-like launches from a script; no Civil 3D)

- A launch with the palette's flags loads **every** installed and synced plugin: on this machine 12 (claude-carbon,
  optimaizr, three Toole plugins synced from claude.ai, seven built-in). The init event lists their skills and agents.
  Plugin agents are listed but can't run: there is no Agent tool.
- `--plugin-dir <folder>` loaded a test plugin's skill (`c3d-test:c3d-probe`), agent and `.mcp.json` server.
  With `--strict-mcp-config` the plugin's server is **dropped**; without it, it loads as `plugin:c3d-test:c3dtestsrv`
  next to every user MCP server and claude.ai connector. So today's flags already keep plugin MCP servers out.
- `enabledPlugins: {"claude-carbon@claude-carbon": false}` in a `--settings` file: the plugin was still in the init
  list. So was a skill set `"off"` in `skillOverrides`, which the palette relies on, so the init list doesn't show what
  is active. Not settled.
- With `disableAllHooks` in the settings file, claude-carbon's `SessionEnd` hook still printed
  `SessionEnd hook [...persist-on-exit.sh] failed: Hook cancelled`. Whether it ran at all is not settled.
- Docs (code.claude.com plugin manifest, marketplace and loading pages): a plugin is a folder with
  `.claude-plugin/plugin.json`, `skills/`, `agents/`, `hooks/hooks.json` and `.mcp.json`; servers use
  `${CLAUDE_PLUGIN_ROOT}` (changes with each version) and `${CLAUDE_PLUGIN_DATA}` (kept across updates); `userConfig`
  prompts for values. `--settings` is the "flag" source and outranks user settings for `enabledPlugins`; managed
  settings outrank all. `syncClaudeAiPlugins: false` stops claude.ai sync. Synced plugins load only when signed in
  with a claude.ai account. Org sync refuses a plugin with a top-level `bin/`.
- The company already distributes plugins through claude.ai organization sync (`@synced`); an "Organization
  library" marketplace is offered too. That is the obvious route for a Civil 3D plugin.
- Unknown: whether an org-synced plugin can carry a Node MCP server (it needs `node_modules`, or one bundled file).

## Design

**Which user plugins palette sessions load.** Options: none, chosen in the palette, all. Recommendation: **chosen in
the palette, per part**, which is mostly what happens now:
- Skills: already chosen in the Skills menu (plugin skills included). Keep.
- MCP servers: off unless turned on in the Connectors menu. Add plugin servers to that menu as connectors
  (`plugin:<plugin>:<server>`), each with its token estimate. Needs `allowedMcpServers` to match them (phase 0).
- Hooks: always off. A user's coding hooks (formatters, trackers) have no place in a Civil 3D session.
- Agents: off (no Agent tool). Revisit with the native file tools feature.
- Whole plugins: if phase 0 shows `enabledPlugins: false` in `--settings` works, set it for every plugin that has
  nothing turned on, so nothing loads that isn't used.

**Company plugin.** One plugin, `civil3d` (display name "Civil 3D"), from a company marketplace (claude.ai org library
if it can carry the server, else a private GitHub repo in `extraKnownMarketplaces`):
- `skills/`: `handoff`, `exhibits`, and later Civil 3D skills, written for the palette (no file or shell steps).
  Replaces `DefaultSkills` and `InstallDefaults`; skill names become `civil3d:handoff`. `SkillInfo.BareName` already
  strips the prefix for `skillOverrides`.
- `.mcp.json`: the Civil 3D MCP server, bundled to one JS file so no `node_modules` install is needed, for the user's
  own Claude Code and desktop app sessions outside the palette (they reach the running Civil 3D on the default port).
  The palette keeps its own `--mcp-config` (it sets the port, approval tool and project terms per turn), and drops the
  plugin's copy with `--strict-mcp-config`.
- `lessons/company-lessons.md`: a curated, read-only baseline. Recommendation: the palette reads it as a second tier
  after the user's own file (`LessonsBook` merge at read time, never written back), so updates arrive with the plugin
  instead of by email. The user's own file stays in `%LOCALAPPDATA%`.
- No hooks.

**Versioning.** Recommendation: leave `version` out so users follow commits, until releases settle.

## Phases

| Phase | Scope | Why this order |
|---|---|---|
| 0. Spike | From C# (`ProcessStartInfo.ArgumentList`, as the palette does): does `enabledPlugins: false` in `--settings` stop a plugin's skills and hooks; does `disableAllHooks` stop plugin `SessionEnd` hooks; can `allowedMcpServers` let one plugin server through. Upload a test plugin with a bundled Node server to the org library and check it syncs and starts | Both decisions rest on these |
| 1. Lock down | Turn off unused plugins per launch if phase 0 allows; show loaded plugins in `/status` | Small, and closes surprises |
| 2. Company plugin | `civil3d` plugin with the two skills and the bundled server; marketplace; retire `DefaultSkills` | Needs phase 0's packaging answer |
| 3. Company lessons | Baseline lessons file in the plugin, read as a second tier | Needs a curator and phase 2 |
| 4. Plugin connectors | Plugin MCP servers in the Connectors menu | Only if users ask |

## Open questions

- Who curates the company lessons baseline, and how do user lessons get promoted into it?
- Should the plugin be required for everyone in the org, or opt-in? (Recommendation: opt-in for Civil 3D users.)
- Does the palette need the plugin at all, or only users' own Claude Code sessions? The palette could load the
  skills straight from the plugin folder with `--plugin-dir` if the plugin isn't installed.
- Users signed in with an API key don't get synced plugins: is anyone in that case?

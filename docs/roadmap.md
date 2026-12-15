# Roadmap

One line per feature, with its status and next step. Details live in `docs/features/<name>.md`.
Update this file in the same commit or PR as the work.

Status: **idea** (not scoped) · **scoped** (doc written, nothing built) · **in progress** · **on hold** · **done**

| Feature | Status | Next step | Doc |
|---|---|---|---|
| Subassembly editing (Composer `.pkt` files) | scoped | Phase 0 spike: a .NET Framework helper that loads one `.pkt`, runs it and draws a preview | [subassembly-editing](features/subassembly-editing.md) |
| Sheet Set Manager renumbering | on hold | Confirm what the 2027 Connected SSM offers, then build the sequential renumber with a preview | [sheet-set-renumber](features/sheet-set-renumber.md) |
| Project / client memory | idea | Decide where it is stored (per-project notes vs. a shared location); keep it separate from the company-wide lessons file | none yet |
| Claude Code plugins | idea | Decide how palette sessions use Claude Code plugins (their skills, agents and MCP servers), and whether to package the Civil 3D skills and lessons as a plugin the company can install. Today palette sessions run with hooks off and only the skills and connectors chosen in the palette | none yet |
| Native file read and write | idea | Give palette sessions file tools (read, write, edit) that don't go through Civil 3D scripts. Today palette sessions have no built-in tools, and queries read files only through the `ReadText`/`ReadLines` helpers limited to the drawing's project folders. Decide the folders allowed, an approval step for writes, and how it fits the script guard | none yet |
| Slash commands | in progress | Try the popup and the commands (phases 1 to 3 are built) in a running Civil 3D, and fix what looks or behaves wrong; then phase 4 (argument completion: the popup lists the choices after a command name) | [slash-commands](features/slash-commands.md) |
| Autocompact slider | scoped | `/autocompact` sets it already. Claude Code keeps the window as `modelSettings.<model id>.autoCompactWindow`, and the palette passes it in `--settings` (checked: `/context` reports the new window). Add the Settings slider on the same value, and show the window in the footer's context figure | [slash-commands](features/slash-commands.md) |
| Interactive questions | idea | Let Claude ask the user for missing information in a form instead of a chat reply: when a plan is run (Plan first's Go) or Claude needs more context (alignment, surface, station range, a choice between options). Claude Code has an `AskUserQuestion` tool the palette doesn't show today, so find out how it arrives in `stream-json` and whether `-p` mode can answer it, or whether the palette needs its own MCP tool (like `civil3d_approve`) that opens a form with choices, text and object pickers and returns the answers. Decide where the form appears (in the log or a dialog) and how it behaves while the turn waits | none yet |
| Connector tool-search test | idea | In the palette, compare the context figure for Microsoft 365 with tool search on and off | none yet |

## Done recently

- Slash commands: popup with a preview line, built-in commands, and a command for each saved command, enabled skill and saved prompt (see the feature doc).
- Palette script guard (symbol-level sandbox check), limited file reads for queries, crash marker for scripts that close Civil 3D.
- `civil3d-handoff` skill ships with the plugin: installed into `%USERPROFILE%\.claude\skills` and turned on once, writes a handoff note for a fresh session (`plugin/Civil3dMcpPlugin/DefaultSkills/`).
- Connectors start off each Civil 3D session; the Connectors menu shows an estimated token cost for each.

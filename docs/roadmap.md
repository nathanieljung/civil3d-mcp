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
| Slash commands | in progress | Try the popup and `/context`, `/cost`, `/compact` in a running Civil 3D; then phase 3 (saved prompts, enabled skills) and phase 4 (arguments), and `/skill-name` through the launch path | [slash-commands](features/slash-commands.md) |
| Autocompact slider | idea | Add a Settings slider for how full the context gets before Claude Code compacts the conversation automatically (the palette sets nothing today, so Claude Code's default applies). Check which launch setting or environment variable controls the threshold in the installed Claude Code version, and show the result in the footer's context figure | none yet |
| Connector tool-search test | idea | In the palette, compare the context figure for Microsoft 365 with tool search on and off | none yet |

## Done recently

- Palette script guard (symbol-level sandbox check), limited file reads for queries, crash marker for scripts that close Civil 3D.
- `civil3d-handoff` skill ships with the plugin: installed into `%USERPROFILE%\.claude\skills` and turned on once, writes a handoff note for a fresh session (`plugin/Civil3dMcpPlugin/DefaultSkills/`).
- Connectors start off each Civil 3D session; the Connectors menu shows an estimated token cost for each.

# Roadmap

One line per feature, with its status and next step. Details live in `docs/features/<name>.md`.
Update this file in the same commit or PR as the work.

Status: **idea** (not scoped) · **scoped** (doc written, nothing built) · **in progress** · **on hold** · **done**

| Feature | Status | Next step | Doc |
|---|---|---|---|
| Subassembly editing (Composer `.pkt` files) | scoped | Phase 0 spike: a .NET Framework helper that loads one `.pkt`, runs it and draws a preview | [subassembly-editing](features/subassembly-editing.md) |
| Sheet Set Manager renumbering | in progress | Read, renumber (preview, then apply) and the `sheet_fields` skill are built. Shared cloud sets are refused as read-only: the Connected SSM syncs change sets through a web app, not the `.dst`. The event watcher (`SheetSets.Watch`) ran on a shared cloud set: no event names the edited sheet, and a cloud save raises no event (only the lock and fingerprint change), so the watcher now polls state every 3 s. Next: confirm the poll catches a save, then an API edit on a scratch shared cloud set, and a per-sheet setter. Field updating across drawings after that | [sheet-set-renumber](features/sheet-set-renumber.md) |
| Project / client memory | idea | Decide where it is stored (per-project notes vs. a shared location); keep it separate from the company-wide lessons file | none yet |
| Claude Code plugins | idea | Decide how palette sessions use Claude Code plugins (their skills, agents and MCP servers), and whether to package the Civil 3D skills and lessons as a plugin the company can install. Today palette sessions run with hooks off and only the skills and connectors chosen in the palette | none yet |
| Native file read and write | idea | Give palette sessions file tools (read, write, edit) that don't go through Civil 3D scripts. Today palette sessions have no built-in tools, and queries read files only through the `ReadText`/`ReadLines` helpers limited to the drawing's project folders. Decide the folders allowed, an approval step for writes, and how it fits the script guard | none yet |
| Slash commands | in progress | Try the popup and the commands (phases 1 to 3 are built) in a running Civil 3D, and fix what looks or behaves wrong; then phase 4 (argument completion: the popup lists the choices after a command name) | [slash-commands](features/slash-commands.md) |
| Autocompact slider | scoped | `/autocompact` sets it already. Claude Code keeps the window as `modelSettings.<model id>.autoCompactWindow`, and the palette passes it in `--settings` (checked: `/context` reports the new window). Add the Settings slider on the same value, and show the window in the footer's context figure | [slash-commands](features/slash-commands.md) |
| Interactive questions | idea | Let Claude ask the user for missing information in a form instead of a chat reply: when a plan is run (Plan first's Go) or Claude needs more context (alignment, surface, station range, a choice between options). Claude Code has an `AskUserQuestion` tool the palette doesn't show today, so find out how it arrives in `stream-json` and whether `-p` mode can answer it, or whether the palette needs its own MCP tool (like `civil3d_approve`) that opens a form with choices, text and object pickers and returns the answers. Decide where the form appears (in the log or a dialog) and how it behaves while the turn waits | none yet |
| File uploads | idea | Let the user give Claude files from the palette: an attach button and drag and drop for images, PDFs, spreadsheets and text (for example a sheet index, a survey list or a markup). Today the palette sends only the picture of the current view, as image content over `--input-format stream-json`. Decide which types to accept and the size limit, how each reaches Claude (image or PDF content, or extracted text), a chip above the input like the attached view, whether files are copied into the drawing's project folder, and how it fits the file-read limits and the planned native file read and write | none yet |
| Connector tool-search test | idea | In the palette, compare the context figure for Microsoft 365 with tool search on and off | none yet |

## Done recently

- Slash commands: popup with a preview line, built-in commands, and a command for each saved command, enabled skill and saved prompt (see the feature doc).
- Palette script guard (symbol-level sandbox check), limited file reads for queries, crash marker for scripts that close Civil 3D.
- `civil3d-handoff` skill ships with the plugin: installed into `%USERPROFILE%\.claude\skills` and turned on once, writes a handoff note for a fresh session (`plugin/Civil3dMcpPlugin/DefaultSkills/`).
- Connectors start off each Civil 3D session; the Connectors menu shows an estimated token cost for each.
- `CLAUDE` and `CLAUDENEW` open the palette and focus its message box instead of reading a prompt from the command line (a multi-line paste into that prompt ran every line after the first as AutoCAD commands).
- Palette message box has no length limit (was the TextBox default of 32,767 characters, which silently cut long pastes such as handoff notes).


Plan first (2026-12-14): Go and Adjust plan show only on turns where Claude called `civil3d_propose_plan` (a marker tool, plan-first turns only), so answers, lessons and read-only replies get no Go. The prompt says civil3d_lessons needs no approval. Go on a turn with no pending plan says "Nothing to execute". Go and Adjust plan draw as shaded, padded buttons.

Plan first fix (2026-12-16): a plan proposed after another plan was carried out now gets Go and Adjust plan. The turn Go starts isn't a plan turn, so a follow-up plan proposed in it got no buttons, and `civil3d_propose_plan` went to the approval dialog there. Now the buttons show on any turn that calls it while Plan first is on, the tool is pre-approved on every launch while Plan first is on, and the prompt says to call it for every new plan, even after an earlier one.

Lessons remove (2026-12-14): every lesson has a stable id (first 8 hex digits of a SHA-1 of its normalized text: case, spacing, backticks and a trailing period ignored), shown as `[#id]` in `civil3d_lessons` search and read. `civil3d_lessons_remove` (`id`, optional `replacement`, optional `why`) deletes or replaces exactly that lesson. It is a separate tool, not a `civil3d_lessons` action, because `civil3d_lessons` is on the pre-approved list and an action there would skip the dialog. The approval dialog reads the lesson from the file by id (not from Claude's words) and shows it with the replacement. Unknown ids and general-rule ids return "Not found" and change nothing; no text matching. The file is backed up first (`.bak.md`, as rewrite does), and replacements get the same screening as `add`. The prompt tells Claude to fall back to `add` with "CORRECTION to…" only when remove isn't available. The TypeScript and C# ids must stay in step (`LessonsBookTests` pins a sample value).

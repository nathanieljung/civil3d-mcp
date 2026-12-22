# Roadmap

One line per feature, with its status and next step. Details live in `docs/features/<name>.md`.
Update this file in the same commit or PR as the work.

Status: **idea** (not scoped) · **scoped** (doc written, nothing built) · **in progress** · **on hold** · **done**

Effort: rough size of the work still left, 1 (an hour or two) to 7 (months, with open research questions). A guess until the feature is scoped.

User impact: how much it improves day-to-day work for people using the palette, 1 (barely noticed) to 7 (changes daily work for most users).

| Feature | Status | Effort | User impact | Next step | Doc |
|---|---|---|---|---|---|
| Subassembly editing (Composer `.pkt` files) | scoped | 6 | 5 | Phase 0 spike: a .NET Framework helper that loads one `.pkt`, runs it and draws a preview | [subassembly-editing](features/subassembly-editing.md) |
| Sheet Set Manager renumbering | on hold | 2 | 5 | Confirm what the 2027 Connected SSM offers, then build the sequential renumber with a preview | [sheet-set-renumber](features/sheet-set-renumber.md) |
| Project / client memory | idea | 3 | 5 | Decide where it is stored (per-project notes vs. a shared location); keep it separate from the company-wide lessons file | none yet |
| Claude Code plugins | idea | 4 | 3 | Decide how palette sessions use Claude Code plugins (their skills, agents and MCP servers), and whether to package the Civil 3D skills and lessons as a plugin the company can install. Today palette sessions run with hooks off and only the skills and connectors chosen in the palette | none yet |
| Native file read and write | idea | 3 | 4 | Give palette sessions file tools (read, write, edit) that don't go through Civil 3D scripts. Today palette sessions have no built-in tools, and queries read files only through the `ReadText`/`ReadLines` helpers limited to the drawing's project folders. Decide the folders allowed, an approval step for writes, and how it fits the script guard | none yet |
| Slash commands | scoped | 2 | 3 | Phase 0 spike: run `/context`, `/cost`, `/compact` (resumed session) and `/skill-name` through the palette's real launch path and see where the output arrives | [slash-commands](features/slash-commands.md) |
| Autocompact slider | idea | 1 | 2 | Add a Settings slider for how full the context gets before Claude Code compacts the conversation automatically (the palette sets nothing today, so Claude Code's default applies). Check which launch setting or environment variable controls the threshold in the installed Claude Code version, and show the result in the footer's context figure | none yet |
| Connector tool-search test | idea | 1 | 2 | In the palette, compare the context figure for Microsoft 365 with tool search on and off | none yet |
| Aerial imagery to existing linework | idea | 7 | 6 | Sketch existing conditions (edge of pavement and curb, sidewalk, lane lines, trees and other features) from aerial imagery as linework on the right layers. Decide the image source (a georeferenced image already in the drawing, or a service), whether Claude's vision traces features or a segmentation model does and Claude cleans up the result, and how accuracy is shown (the lines are a sketch, not survey). Spike: one block of a georeferenced image, curb and lane lines only, compared against survey | none yet |
| Faster palette UI | idea | 3 | 5 | The palette is WinForms and the conversation is a `RichTextBox`, which re-lays out the whole log on every append and slows down as a session grows. `PaletteSet` also hosts WPF (`AddVisual`) and WebView2 (HTML). First profile a long session to see where the time goes; if it is the log, replace only the conversation with a WebView2 view and keep the WinForms input row, toolbar and menus (effort 3). A full move to WPF or WebView2 is about a 5 | none yet |

## Done recently

- Palette script guard (symbol-level sandbox check), limited file reads for queries, crash marker for scripts that close Civil 3D.
- Connectors start off each Civil 3D session; the Connectors menu shows an estimated token cost for each.

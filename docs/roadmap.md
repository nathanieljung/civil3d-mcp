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
| Project / client memory | scoped | 3 | 4 | Phase 0 spike: create and edit `claude-notes.md` in project folders on a network share, OneDrive/SharePoint and Autodesk Docs, and check a teammate sees the change. Then a `civil3d_notes` tool so Claude can propose additions through the approval dialog, and client files chosen by a `Client:` line | [project-memory](features/project-memory.md) |
| Claude Code plugins | scoped | 4 | 3 | Phase 0 spike, launched from C# like the palette: confirm `enabledPlugins` and `disableAllHooks` in `--settings` turn off a plugin's skills and hooks, and whether a Node MCP server can ship through the claude.ai organization library | [claude-code-plugins](features/claude-code-plugins.md) |
| Native file read and write | scoped | 3 | 4 | Phase 0 spike: launch with Claude Code's own Read, Write, Edit, Glob and Grep, one `--add-dir` per allowed project folder and `--restricted`; record what `civil3d_approve` receives for writes and out-of-folder reads, and check skills, lessons and resume still work | [native-file-access](features/native-file-access.md) |
| Slash commands | scoped | 2 | 3 | Phase 0 spike: run `/context`, `/cost`, `/compact` (resumed session) and `/skill-name` through the palette's real launch path and see where the output arrives | [slash-commands](features/slash-commands.md) |
| Autocompact slider | idea | 1 | 2 | Add a Settings slider for how full the context gets before Claude Code compacts the conversation automatically (the palette sets nothing today, so Claude Code's default applies). Check which launch setting or environment variable controls the threshold in the installed Claude Code version, and show the result in the footer's context figure | none yet |
| Interactive questions | scoped | 3 | 4 | `AskUserQuestion` works in `-p` mode through the permission prompt tool, so no new MCP tool is needed. Phase 0 spike with the palette's real arguments plus `AskUserQuestion`: deny, free-text answers, multi-select, a 20-minute wait; then answers returned through `civil3d_approve` from a panel above the input | [interactive-questions](features/interactive-questions.md) |
| File uploads | scoped | 3 | 4 | Phase 0 spike in a running Civil 3D: whether a file dropped on the palette reaches the control or AutoCAD takes it, then a 20 MB and a 150-page PDF through the palette's launch path to find the real limits | [file-uploads](features/file-uploads.md) |
| Connector tool-search test | scoped | 1 | 3 | Tool search is off in every palette session (`ToolSearch` isn't in `--tools`); from the command line it cuts Microsoft 365 sessions from 59k to 21k tokens. In the palette, add `ToolSearch` with `alwaysLoad` on civil3d, check the footer figure, an Outlook call and its approval dialog; then turn it on whenever a connector is on and fix the menu's per-tool estimate (300 tokens, really about 850) | [connector-tool-search](features/connector-tool-search.md) |
| Aerial imagery to existing linework | scoped | 7 | 5 | Phase 0 spike on one block with an attached georeferenced ortho and survey: extract curb and lane lines three ways (Claude on gridded tiles, a brightness threshold and line fit for paint, SAM for curbs) and measure each against survey. Needs a plugin helper that returns an image tile with its pixel-to-world transform | [aerial-imagery-linework](features/aerial-imagery-linework.md) |
| Faster palette UI | scoped | 3 | 5 | Phase 0: a harness outside Civil 3D that plays a synthetic 500-task log and a recorded stream through `ConversationLog` to measure where the time goes; then try the WinForms fixes (batched updates, no full-text copy on paint, font reuse) before deciding on WebView2 | [faster-palette-ui](features/faster-palette-ui.md) |

## Done recently

- Palette script guard (symbol-level sandbox check), limited file reads for queries, crash marker for scripts that close Civil 3D.
- Connectors start off each Civil 3D session; the Connectors menu shows an estimated token cost for each.

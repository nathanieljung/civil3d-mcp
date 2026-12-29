# Faster palette UI

**Status:** scoped. **Goal:** the conversation stays quick to stream, scroll and click in a long session (hundreds of
tasks, or a resumed conversation), without rewriting the whole palette.

## What the palette has today

- The conversation is a `ConversationBox` (`ThemedControls.cs`), a `RichTextBox` with `DetectUrls = true`, created in
  the `ClaudePaletteControl` constructor (`ClaudePalette.cs`). `ConversationLog.cs` owns what is drawn in it.
- Turns are kept as data (`ConversationLog.Turn`, with groups, steps, footer and actions) and re-drawn with
  `Render(turn)`: `BuildRuns` makes a list of `Run`s, then `Replace` selects the turn's old text, deletes it and
  inserts each run with `Select`, `SelectionColor`, `SelectionBackColor`, `SelectionFont = new Font(...)` and the
  paragraph indents. Drawing is frozen with `WM_SETREDRAW` and the scroll position is kept with `EM_GETSCROLLPOS`.
- Streamed text has a fast path (`AppendTextDelta`): plain text is inserted at the end. Text with Markdown in it is
  re-drawn by `RenderRecap` at most every 120 ms (`_recapTimer`).
- `ConversationBox.WndProc` paints over every `WM_PAINT`: rounded frames for code blocks and inline `code` spans,
  found through `ConversationLog.CodeBlockSpans` and `InlineCodeSpans`.
- Clicks and hover use character positions (`HitTest`, `PromptAt` with `GetCharIndexFromPosition`). `ViewImageFeature`
  uses `PromptAt` and `palette.ConversationView` for its hover picture.
- Events come from `ClaudeSession.PumpOutputAsync` (a background task reading `claude -p` stdout line by line). Each
  parsed event becomes one `ClaudePalette.Post` → `UiThread.Post` → `BeginInvoke`. Nothing batches them.
- Theme changes (`ConversationLog.ApplyTheme`) rewrite the box's whole RTF through `RtfTheme.Remap`.
- `StepViewer` is a separate window. `StepsChanged` calls `StepViewer.TurnChanged` on every tool call, result and
  approval; it rebuilds its turn list only when the list changed.
- Resuming a conversation (`ClaudeSession.History.cs`) replays at most 50 turns (`MaxReplayedTurns`), through the same
  `BeginTurn` / `AppendToolCall` / `EndTurn` path.

## Findings (2026-12-22)

From reading the code (nothing measured yet). Likely hot spots, roughly in order:

1. **Per-delta work grows with the reply.** Every text delta runs `turn.Text.ToString().Trim()` and `IsPlainAddition`,
   which splits all text before the delta to count code fences. A long reply costs O(n) per delta, O(n²) per reply.
2. **One `BeginInvoke` per event.** A fast stream queues hundreds of UI messages a second; each one also calls
   `RefreshStatus`.
3. **The paint overlay copies the whole log.** `PaintCodeBlocks` and `PaintCodeSpans` each read `Text` (a copy of
   every character in the box) on every `WM_PAINT`, and enumerate the spans of every turn. Every `Render` ends with
   `Invalidate()`, and the overlay also calls `GetPositionFromCharIndex` many times per span.
4. **Re-drawing a turn costs one RichEdit round trip per run property**, and allocates a `Font` per run that is never
   disposed (GDI handles grow over a session). A tool call or result re-draws the whole live turn, including its
   Markdown recap.
5. **`DetectUrls`** makes RichEdit rescan text for links after edits; the log already makes its own links.
6. Deleting and re-inserting text in the middle of a large RichEdit document re-lays out what follows. This only
   matters when an older turn is re-drawn (expanding a group, an Undo link changing, a resize re-drawing tables).

WebView2, checked on this machine:

- The Evergreen WebView2 runtime is installed (159.0.4402.72). It ships with Windows 11 and current Edge, so most
  Toole Design machines will have it; it is not guaranteed on a locked-down Windows 10 image.
- Civil 3D 2027 ships `Microsoft.Web.WebView2.Core`, `.WinForms` and `.Wpf` **1.0.2478.35** (and `WebView2Loader.dll`)
  in `C3D\Dynamo\Core`. Civil 3D 2025 ships **1.0.2045.28** there. AutoCAD itself has `AcWebView.dll` (used for its
  own HTML palettes, `PaletteSet.Add(name, Uri)`).
- Same trap as Roslyn: .NET can load only one version of an assembly per process. Whichever of the plugin
  and Dynamo loads WebView2 first decides the version for both; an older one breaks the other. So match the version
  Civil 3D ships, per Civil 3D version, like `RoslynVersion` in the `.csproj`.
- The loader's shadow copy (`Civil3dMcpLoader/LoaderEntry.cs`) copies the whole bin folder including subfolders, so
  `runtimes\win-x64\native\WebView2Loader.dll` comes along.
- WebView2's default user data folder is next to the exe, which is under Program Files and not writable. The plugin
  must create its environment with a folder under `%LOCALAPPDATA%\Civil3dMcp\webview2`.

Still unknown: where the time actually goes; whether a WebView2 control inside a `PaletteSet` has focus, keyboard or
DPI problems in AutoCAD (forum threads mention focus issues with palettes); how long WebView2 takes to start the first
time in a session.

## Design

### Measure first, without Civil 3D

`ConversationLog` uses no AutoCAD types. A small WinForms test harness (a console app or an `[Explicit]` test) can host
a `ConversationBox` and feed it a recorded stream: a synthetic 500-task log (tool calls, results, Markdown recaps with
tables and code blocks) and a captured real `claude -p` stream played back at real speed and at full speed. Recommendation:
build this harness; it is also the regression check for every change below.

### Cheap wins inside WinForms (try before any rewrite)

- Batch UI updates: the reader thread appends events to a queue, and one `Post` drains it (about every 30 to 50 ms).
- Keep the trimmed text and the fence count incrementally instead of rescanning the reply on every delta.
- Paint overlay: cache the visible range and the span list between renders; read only the visible text
  (`GetFirstCharIndexFromLine`) instead of `Text`.
- Cache fonts per (family, size, style); build a turn's runs as one RTF string and insert it with `SelectedRtf`
  (`CodeView` already does this for code) instead of per-run selection calls.
- Turn off `DetectUrls`.
- Cap the live log: keep the newest N turns drawn and collapse older ones into a "Show earlier tasks" link.

### If the log is still the problem: WebView2 for the conversation only

- Host `Microsoft.Web.WebView2.WinForms.WebView2` in place of `ConversationBox` in `_logHost`. Keep the toolbar, input
  row, chips, slash popup and menus in WinForms. Recommendation: WinForms control, not `PaletteSet.AddVisual` (WPF) or
  AutoCAD's own `PaletteSet.Add(Uri)`, because the rest of the palette is one WinForms `UserControl`.
- C# keeps the model (`Turn`, `Group`, `Step`); the page gets small JSON messages (`turnStarted`, `stepAdded`,
  `textDelta`, `turnEnded`) through `PostWebMessageAsJson`, and sends clicks back (`expand`, `openStep`, `action`).
  The browser lays out only what changed, and scrolling a long log is free.
- Markdown: keep `MarkdownRenderer` and turn its `MdRun`s into HTML in C#, so the look stays the same and nothing new is
  tested twice. Recommendation over a JS Markdown library.
- Theme: send `PaletteTheme` colors as CSS variables; a theme change is one message, no RTF rewrite.
- Features that use character positions (`PromptAt`, `ImageTip` hover in `ViewImageFeature`) need a message-based
  equivalent (the page reports which prompt is hovered and where).
- Fallback: if WebView2 fails to start, use the `RichTextBox` log. Keep `ConversationLog`'s public API so features
  don't care which view is used.

## Phases

| Phase | Scope | Why this order |
|---|---|---|
| 0. Profile and cheap wins | Harness with a synthetic 500-task log and a replayed real stream; measure time per delta, per `Render`, per paint, GDI handle count, and UI thread stalls (`Stopwatch` around `Render`, `RenderRecap`, `WndProc`; PerfView or `dotnet-trace` on the harness). Then try batching, the incremental delta checks, the paint cache, the font cache and `DetectUrls` off, one at a time | Tells whether the RichTextBox is the problem at all; the cheap wins may be enough |
| 1. WebView2 spike | A WebView2 inside the palette in Civil 3D 2027 and 2025, matching the shipped versions, with a user data folder under `%LOCALAPPDATA%`; check focus, typing in the input row, copy, DPI, docking and first start time; open Dynamo afterwards | The risks are all in hosting, not in the HTML |
| 2. Conversation view | Messages, `MdRun` to HTML, click handling, theme, hover for `ViewImageFeature`, fallback to the RichTextBox | Only if phase 0 shows the log is still slow |
| 3. Step viewer | Optional: the same view for `StepViewer`'s result and code panes | Separate window, less used |

## Open questions

- What counts as slow? Proposal: a delta shows within 50 ms, and a click to expand a group responds within 100 ms,
  with 500 tasks in the log.
- Is the WebView2 runtime present on every Toole Design machine with Civil 3D? Ask IT; the Evergreen bootstrapper can
  be part of the installer if not.
- Should the plugin reference the WebView2 assemblies in `C3D\Dynamo\Core` (no copy, always the right version) or ship
  its own copy of the same version? Recommendation: ship the same version, since the Dynamo folder is not on the
  plugin's load path until Dynamo has run.
- Does copying from the WebView2 log keep Markdown, plain text or both?

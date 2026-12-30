# Faster palette UI

**Status:** in progress. Phase 0 done and merged. Phase 1 spike (`CLAUDEWEBTEST`, since removed) run once in Civil 3D 2027 on 2026-12-29; see "Phase 1 results". Phase 2 (the conversation in WebView2) built on `spike/webview2` and tried in Civil 3D 2027 (2026-12-30): every check passed, design checked; merged to main. See "Phase 2: what was built". ProjectWise is always installed on the machines this runs on, so the plugin uses the WebView2 it loads; the code checks the loaded version and falls back to the RichTextBox view if it is older than the package it is built against. **Goal:** the conversation stays quick to stream, scroll and click in a long session (hundreds of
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

## Phase 0 results (2026-12-29)

`plugin/PaletteBench` hosts the real `ConversationBox` and `ConversationLog` (compiled from the plugin's source, like
the tests) and plays a synthetic session at full speed: thinking, 3 to 6 tool calls with results and approvals, a
progress note streamed in 8-character pieces before each call, and a streamed Markdown recap with a table, a code
block and inline code. It times every call, the paint it causes and the message pump, early (tasks 1 to 50) and late
(the last 50), then whole-log operations. `--micro` times single RichEdit calls; `--snapshot` saves a picture of the
box (PrintWindow) and its RTF; `--per-run` forces the old insert path; `--focus-log` puts the focus in the
conversation. Run it from `plugin/PaletteBench`: `dotnet run -c Release -- --tasks 150 --out results.md`.

What it found, in order of size:

1. **The code overlay** (rounded frames for code) ran in full on every `WM_PAINT`, and streaming scrolls (so
   repaints) on every piece. Each frame drawn straight to the window cost about 2 ms, and every visible one was redrawn
   even when only a strip had scrolled into view. A note piece took 96 ms with it, 6 ms without. Fixed: shapes are
   measured once in document coordinates and kept until text before the end changes (`InvalidateOverlay`, called by
   `Replace`, `Clear` and `ApplyTheme`; also on a width or font change or shorter text), only the update region is
   redrawn, and drawing goes to an off-screen buffer copied once. Note pieces: 7 to 18 ms.
2. **Focus in the conversation** makes every RichEdit edit 10 to 35 times slower (`SelectionColor` 1.4 ms against
   0.04 ms; `SelectedText` 3.5 against 0.55). Not a hook DLL (none is loaded) and not drawing or RichEdit
   notifications (freezing and `EM_SETEVENTMASK 0` changed nothing); hiding the window or moving the focus did. A click
   on a work line, step or link left the focus there. Fixed: after such a click the focus goes back to the message box
   (not after a click on plain text, and not when the click opened the step viewer).
3. **Turn re-draws** made about seven RichEdit calls per run, with a new `Font` per run. Now a turn is built as one
   RTF fragment (`RtfFragment`, unit tested) and inserted with one `SelectedRtf`; if the inserted length is ever not
   the runs' length, it is taken out, the per-run path is used from then on and the plugin log says so. The pictures
   and RTF of both paths match (the RTF differs only in font table bookkeeping).
4. **Expand all / collapse all** re-drew turn by turn, each freezing drawing, keeping the view and repainting. Now one
   frozen pass.
5. `DetectUrls` made no measurable difference; left on.

150 tasks (170,000 characters), focus in the message box, ms:

| | main | overlay fix | + one-call insert | + batched expand all |
|---|---:|---:|---:|---:|
| Whole run | 751 s | 197 s | 202 s | 204 s |
| Note piece, late p95 | 283 | 18 | 12 | 26 |
| End of turn, late p50 | 202 | 183 | 15 | 11 |
| Tool call, late p50 | 16 | 15 | 9 | 9 |
| Re-draw first turn | 258 | 154 | 10 | |
| Expand all | 58,239 | 62,928 | 2,589 | 1,720 |
| Theme change | 318 | 195 | 255 | 379 |
| Longest message pump stall | 31,682 | 3 | 2 | |

Run to run, single figures vary by about 2x on this machine; the large changes are well outside that. Late figures no
longer grow with the log. GDI handles stay flat (41 to 73). Not measured by the bench: the focus fix (it doesn't
click) and real stream timing (it plays at full speed).

Left as is: the theme change (about 0.3 s at 150 tasks, rare), and the off-screen copy reading the window back
(about 4 ms per paint that has code in it; avoidable only by painting RichEdit into our own buffer).

Conclusion: the RichTextBox log is fast enough with these fixes; speed alone doesn't call for WebView2. The reason
to move is how it looks: the overlay exists only because RichTextBox can't draw rounded, padded code, and the same
limit applies to tables, images, hover states and animation. No more effects painted over the RichTextBox; phase 1
(the hosting spike) decides whether the conversation moves to WebView2.

## Design

### Measure first, without Civil 3D

`ConversationLog` uses no AutoCAD types. A small WinForms test harness (a console app or an `[Explicit]` test) can host
a `ConversationBox` and feed it a recorded stream: a synthetic 500-task log (tool calls, results, Markdown recaps with
tables and code blocks) and a captured real `claude -p` stream played back at real speed and at full speed. Recommendation:
build this harness; it is also the regression check for every change below.

### Phase 1 spike: `CLAUDEWEBTEST` (built 2026-12-29, Civil 3D 2027 only)

`WebViewSpike.cs` opens a separate "Claude WebView2 test" palette: a WebView2 (package 1.0.2478.35, the version in
`C3D\Dynamo\Core`, user data in `%LOCALAPPDATA%\Civil3dMcp\webview2`) showing a mock conversation styled from the
current theme (CSS variables), a message box and buttons under it, and a diagnostics line (also in the plugin log):
runtime version, environment and control start times, time to the page, and which WebView2 assemblies loaded from
where. "Stream 3,000 deltas" posts small messages from C# the way a real view would get its updates; the page reports
how long it took to draw them. Clicking a step sends a message back, and the cursor returns to the message box.

Checklist (each a pass, a fail or a note):

1. Start-up: `CLAUDEWEBTEST` in a fresh session (first time) and again (second palette open); the times in the line.
2. Assemblies: WebView2.Core and WinForms both 1.0.2478.35; where from (the plugin's folder or Dynamo's).
3. Typing: in the message box, Enter, Shift+Enter, Backspace, arrows, Ctrl+A, Ctrl+V; nothing reaches AutoCAD's
   command line. Then click in the page and type: where do keys go?
4. Copy: select text in the page, Ctrl+C and the right-click menu; paste into Notepad.
5. Clicks: open and close the groups, click a step (its name shows in the line, the cursor goes back to the box).
6. Look: sharp text and borders at your display scaling; rounded code, the table, hover highlight, the pulsing dot.
7. Stream: "Stream 3,000 deltas"; the times in the line; does the palette or AutoCAD stall?
8. Docking: dock left and right, float, auto-hide, resize narrow and wide; the page keeps up and stays sharp.
9. Two screens with different scaling, if available: drag the floating palette across.
10. Dynamo: with the test palette open, start Dynamo and open a graph; then the other order (Dynamo first, then
    `CLAUDEWEBTEST`) in a fresh session.
11. Close the palette and reopen it; close Civil 3D: no error, no hang.

### Phase 1 results (2026-12-29, Civil 3D 2027, one session, from the plugin log)

| Check | Result |
|---|---|
| Runtime | 159.0.4402.78 (Evergreen) |
| Start-up | environment 14 ms, control ready 736 ms, page shown 902 ms (first open in the session) |
| Stream | 3,000 messages posted from C# in 60 ms; the page drew them 18 ms after the last one |
| Clicks | step clicks reached C#, and the cursor went back to the message box |
| Display | DPI 96 (100 %); high-DPI and two-monitor scaling not tried |
| Checklist | the user reported everything looked good except the buttons (light gray on white, fixed with `PaletteButton`) |
| Dynamo | ran fine in the same session as the test palette (order not recorded; both used ProjectWise's 1.0.3296.44) |

**The WebView2 assemblies came from neither the plugin nor Dynamo:** `WebView2.Core` and `.WinForms`
**1.0.3296.44** loaded from `C:\Program Files\Bentley\ProjectWisein`. ProjectWise's Civil 3D integration loads its
own, newer copy before the plugin does, so on machines with it the version is ProjectWise's, for Dynamo too. The
spike ran fine on it (newer WebView2 assemblies keep the older API). Consequences:

- Pinning to Dynamo's version doesn't decide the version; the first add-in to load WebView2 does. The plugin must
  work with whatever is loaded: use only API present in 1.0.2478.35 (or older for 2025), and check the loaded
  version at start (`typeof(CoreWebView2).Assembly.GetName().Version`), falling back to the RichTextBox view when it
  is older than that.
- Dynamo worked with ProjectWise's 1.0.3296.44 alongside the test palette. Not yet known: a machine without
  ProjectWise, where the plugin or Dynamo loads first (checklist item 10 there decides whether pinning to Dynamo's
  version is enough). Load order of other add-ins can't be relied on.

Not needed (ProjectWise is always installed): a machine without ProjectWise. High-DPI and a second monitor: checked
with the phase 2 view (2026-12-30), both look right. Still untried: the time to open the palette a second time in a session.

### Phase 2: what was built (2026-12-30)

- `ConversationLog` keeps the model, events and feature API. `ConversationLog.Web.cs` adds a second view: an
  `IConversationPage` (posts JSON, raises messages back), so the log, the bench and the tests don't need WebView2.
  Each turn is one HTML fragment (`TurnHtml`), sent whole when its structure changes (`{t:"turn"}`); while Claude
  writes, only the recap is sent again, at most every 40 ms (`{t:"recap"}`). Lines outside a turn are `{t:"line"}`;
  a theme change is one `{t:"theme"}` with CSS custom properties, then every turn re-sent (footer colors are classes).
- `MarkdownRenderer.RenderHtml` (`MarkdownRenderer.Html.cs`, unit tested in `MarkdownHtmlTests`) uses the same line
  rules and inline pattern as the RichTextBox renderer, but draws real HTML: tables (with alignment and inline markup),
  `pre` code blocks with syntax classes, a language label and a Copy button, hanging list items, quotes, headings.
  Every piece of text is HTML-encoded; only http and https links become links. Chosen over turning `MdRun`s into HTML:
  the runs carry RichTextBox workarounds (padded code lines, box-drawing tables, cards for wide tables).
- `ConversationPage.html` (embedded resource, loaded with `NavigateToString`, Content-Security-Policy with no
  network): styles and a small script. Clicks on anything with `data-act` (`g:` group, `s:` step order, `a:` action)
  post `{t:"click"}`; links post `{t:"link"}` and C# opens the browser; right-click posts `{t:"menu"}` and the palette
  shows its own menu (Copy uses the page's selection); hovering a prompt posts the character index and line
  (`{t:"hover"}`), which `ConversationLog.PromptHover` raises for both views (`ViewImageFeature` uses it now). The page
  follows the end of the log while the user is there and stays put once they scroll up.
- `WebConversationView` hosts it: user data in `%LOCALAPPDATA%\Civil3dMcp\webview2`; browser accelerator keys
  (F5, Ctrl+P), default menus, autofill, external drops and every navigation after the page are off; DevTools only with
  `CIVIL3D_MCP_WEBVIEW_DEVTOOLS=1`. Messages are queued until the page says it is ready. Start-up times and the loaded
  assembly version go to the plugin log ("Conversation page: ...").
- Fallback: the classic view is used when Settings > Appearance > "Classic conversation view" is ticked (read when the
  palette opens, so after a restart; saved as `conversationView` in `palette-appearance.json`), when the loaded WebView2
  is older than the package (`WebConversationView.Minimum`, keep in step with the csproj), when no runtime is installed
  or the assemblies don't load, and when the page fails after the palette opened (turns are re-drawn in the RichTextBox,
  with an error line; lines before the first turn are not).
- `PaletteBench --html preview.html [--tasks 3] [--light]` plays tasks through the web half with a recording page
  and writes the page with the messages replayed, to check the look in a browser or a headless Edge screenshot.
- `CLAUDEWEBTEST` and `WebViewSpike.cs` are removed.
- Design (2026-12-30): colors and fonts are the palette theme's only, so skins carry over. Each turn hangs on a rail,
  like stations on an alignment: the prompt (in the user's color, semibold, no "You" label or box) is the first
  station, each work line a station after it, and a running group's station pulses (the only motion not caused by a
  click). The recap runs beside the rail at full reading width (76 characters at most), and the first footer line
  ("done in 31.0s") is the end station; a running turn has none, so its rail stays open. Links and buttons sit after
  the end, off the rail. Each piece draws its own stretch of line, so rail pieces are spaced with padding, not margins. The prompt's dot has its
  top on the first line's capitals: the page measures the theme font (canvas `measureText`) at load and on a theme change. The
  first button under a turn is filled (Go), later ones outlined (Adjust plan). Prompts longer than six lines (pasted
  handoff notes) are trimmed, with "Show all". No fade-ins; reduced motion is respected; keyboard focus is visible.

Civil 3D 2027 (2026-12-30): the first try showed the page in a 150-pixel strip (the host wasn't docked to fill);
fixed. Then every check below passed. To try again after changes: restart (new code loads at start), open the palette, and check: the plugin log's "Conversation
page" lines; streaming a long reply with a table and code; clicking work lines, steps (step viewer opens and keeps the
focus), links, Undo turn and Go / Adjust plan; right-click menu (expand all, collapse all, copy); hovering
"[view attached]" in a prompt; switching theme; resuming a conversation; Ctrl+C and Ctrl+A in the page; then the
classic view after ticking the setting and restarting.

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
| 1. WebView2 spike | A WebView2 inside the palette in Civil 3D 2027 (2025 dropped 2026-12-29), matching the shipped version, with a user data folder under `%LOCALAPPDATA%`; check focus, typing in the input row, copy, DPI, docking and first start time; open Dynamo afterwards | The risks are all in hosting, not in the HTML |
| 2. Conversation view | Messages, Markdown to HTML, click handling, theme, hover for `ViewImageFeature`, fallback to the RichTextBox (built 2026-12-30) | For looks (phase 0 made the RichTextBox fast enough) |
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

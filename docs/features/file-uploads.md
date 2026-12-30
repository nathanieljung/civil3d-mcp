# File uploads

**Status:** in progress. Phase 0 spike done; phases 1 and 2 built on `feat/file-uploads` (2026-12-30), not yet tried in
Civil 3D; see "Built". **Goal:** the user can give Claude a file from the palette (an attach button, or drag and drop onto
the palette): images, PDFs, spreadsheets and text such as a sheet index, a survey point list or a markup set.

## What the palette has today

- `ViewImageFeature` is the only attachment. The Attach view button (or `/attach`) captures the view with
  `Document.CapturePreviewImage` (longest side `MaxSide` = 1568), keeps it as base64 PNG and shows an `InputChip`
  ("Current view attached", hover for a preview, click to retake, ✕ to remove) through `AddInputAccessory`.
- In `BeforeLaunch` it adds an `image` block (`source.type` `base64`, `image/png`) to `LaunchContext.Content`, adds a line to
  the system prompt and prefixes the shown prompt with `[view attached]`. The task keeps the picture in
  `turn.Data["viewImage.picture"]` so hovering the marker in the log shows it again. One picture per capture.
- `ClaudeLaunch.BuildArgs` adds `--input-format stream-json` only when `Content` is not empty, and `StdinPayload` writes one
  `user` message: a text block with the prompt, then the content blocks. So any feature can already attach blocks.
- No control sets `AllowDrop`; nothing handles dropped files.
- File reads by Claude go only through `ScriptContext.ReadText`/`ReadLines`/`OpenSideDatabase` in queries, limited by
  `ScriptFileAccess.AllowedRoots` (drawing folder and 3 parents, xref folders, `allowedReadFolders`, the work folder
  `%LOCALAPPDATA%\Civil3dMcp\claude`). The plugin has no PDF or spreadsheet library.

## Findings (tested 2026-12-22 against Claude Code 2.1.333)

- Over `--input-format stream-json`, a `document` block with a base64 PDF (`application/pdf`) and a `document` block with
  `source.type` `text` (`text/plain`, with a `title`) in the same user message both reached the model: it quoted the PDF's
  text and the text document correctly (Haiku, `--tools ""`). No Claude Code change is needed for PDFs or text.
- Resuming that session with plain stdin text, the model still answered from the text document, so attachments stay in
  the conversation. They are stored in the session file under `%USERPROFILE%\.claude\projects` and sent again (from cache)
  with every later turn.
- Claude Code's built-in Read tool reads images and PDFs, so once native file access exists a file can also be given by
  path instead of inline.

Limits (tested 2026-12-30 against Claude Code 2.1.352, Haiku, `--tools ""`, one stream-json user message built like
`ClaudeLaunch.StdinPayload` with a base64 `document` block; test PDFs had a code word on every page, padded to size with
noise images):

| PDF | Encoded size | Result |
|---|---|---|
| 100, 101 and 150 pages, text only | under 0.1 MB | All read: the code words on page 3 and on the last page were right |
| 10, 12, 14, 16, 18 MB | 13 to 24 MB | Read correctly |
| 19, 20, 24 MB | 25.3 to 32 MB | **Dropped without an error**: exit 0, no error event, and the model answered as if no file had come ("which PDF?") |

- Pages aren't the limit; tokens are. A text page cost about 1,600 input tokens (100 pages about 160k, 150 pages about
  240k), so a large plan set fills most of the context and is sent again (cached) with every later message.
- The size cutoff lies between 18 MB (25.2 M base64 characters, read) and 19 MB (26.5 M, dropped): probably a limit of
  about 25 MiB on the encoded block in Claude Code. Since nothing reports it, the palette must refuse above it.

Drops (tested 2026-12-30 in Civil 3D 2027 with a spike build that logged every drop): **every drop reaches the
palette; AutoCAD takes none.** Files dropped on the conversation page (WebView2, with `AllowExternalDrop` and a page
`drop` handler that sends the files with `postMessageWithAdditionalObjects`, so C# gets `CoreWebView2File.Path`), on the
message box and on the toolbar all arrived with their full paths: a `.dwg` (not opened by AutoCAD), an `.xlsx`, PDFs
(one of 20 MB, over the limit), two files at once, and files from the Autodesk Docs drive.

Not yet known:

- How many pages a larger model's context holds at once alongside the palette's own prompt and tools.
- How the palette's history (`ClaudeSession.History.cs`) and Export show a resumed message that carried a document.

## Design

### Types and how each reaches Claude

| Type | Sent as | Notes |
|---|---|---|
| `.png`, `.jpg`, `.gif`, `.webp` | `image` block, base64 | Scale down to 1568 px on the long side like the view |
| `.pdf` | `document` block, base64 PDF | Claude sees text and page images; plans and markups work |
| `.txt`, `.csv`, `.md`, `.json`, `.xml` | `document` block, `source.type` `text`, with the file name as `title` | Read as UTF-8, fall back to the system code page |
| `.xlsx` | Extracted to CSV text, one text `document` per sheet | Read the sheet XML with `ZipArchive` (no new package); values, not formulas |
| `.xls`, `.dwg`, others | Refused with a message | `.dwg`: point the user to `OpenSideDatabase` or opening it |

Recommendation: send inline. Claude sees the file in the same turn with no tool call and no approval, and it works
before native file access is built.

### Size limits

15 MB per message in all (the spike found blocks over about 18 MB dropped with no error; keep a margin, and treat it as
per message until checked), PDFs up to 100 pages with a token estimate in the chip (about 1,600 tokens a page), text and
CSV up to about 200k characters (cut with a note saying so). Refuse with a clear message rather than send and fail. Warn in the chip tooltip
that a large file is sent again (cached) with every later message of the conversation.

### The chip

One `InputChip` per file above the input, next to the view chip: name and size, ✕ to remove, hover shows a thumbnail
for images and the first page for PDFs if cheap (else the file path). Files go with the next message only, like the
view. The shown prompt gets `[file: name.pdf]` markers, and the task keeps the paths in `turn.Data` for hover and History.

Entry points: an Attach file button (or a menu on the existing Attach view button: "Current view", "File..."), drag and
drop onto the palette, and `/attach file [path]`. Paste of an image from the clipboard is a cheap extra.

### Copy into the project folder?

Recommendation: no copy by default. The content goes inline, so Claude doesn't need the file on disk. Record the original
path in the system prompt line ("The user attached C:\...\index.xlsx") so a later `ReadText` or native Read can open it
again when it lies in an allowed folder. When native file access exists, a file outside the allowed folders could be
copied to a `files` folder under the work folder for the conversation; decide then.

### Fit with file-read limits and native file access

Attaching is the user's choice, so it doesn't need the read limits: the user picked the file. It doesn't widen
`AllowedRoots` either. With native file access, a file too big to send inline (a 300-page plan set) could be sent as a
path for Claude to Read page ranges; that is phase 3.

## Built (2026-12-30, not yet tried in Civil 3D)

Phases 1 and 2 together, since drops work:

- `FileAttachments` (unit tested): the types, the limits, text decoding (BOM, UTF-8, else code page 1252), PDF page count
  without a library (the page tree's `/Count`, else page objects), `.xlsx` to CSV with `ZipArchive` and `XDocument` (one
  titled text document per sheet, blank lines keep row numbers, a `context` line saying values not formulas and dates as
  serial numbers), the blocks, the markers and the system prompt line (names, summary and path of each file).
- `FileAttachFeature`: Files… in the toolbar's Attach menu (with Current view; one menu since the design check),
  `/file [path]`, drops anywhere on the palette, and
  Ctrl+V in the message box of files copied in Explorer or of a picture (text on the clipboard wins, so copied Excel cells
  still paste as text). Files are read in the background (cloud drives). One chip per file: name and size, tooltip with
  the path, summary (pages and token estimate) and the note that it is sent again (cached) with later messages; images
  show a thumbnail. Images over 1568 px or 5 MB are scaled down (JPEG for photos, else PNG). Refusals say why, as a
  notice (plain text with a round mark, not a red error): drawings,
  `.xls`, Word, folders, too big (checked before reading), not fitting with the other files. Sending while a file is
  still being read is refused with a message.
- `ClaudePalette.Files.cs`: drops on every control (and controls added later), the page's drops through a `drop` page
  message, and the paste hook (`PromptBox.PasteIntercept` on `WM_PASTE`). The page shows a dashed frame while a file is
  dragged over it.
- History: a resumed message shows `[file: name]` and `[image]` markers for what went with it.
- Claude Code passes titled text documents with a `context` field through (checked from the command line).

Seen in Civil 3D (2026-12-30): after files were pasted into the palette and then Ctrl+V was pressed in the drawing,
the message box's frame was hidden and its window destroyed (`CLAUDELAYOUT` showed `visible False, handle False` for
`FieldFrame` and `PromptBox`; the rest of the row was fine), and it didn't come back until a restart. The palette never
hides it, so something outside our code did. The palette now logs the stack when that frame is hidden or destroyed and
builds it again (`ClaudePalette.Files.cs`, `GuardMessageBox`). Next: the stack from the log, and whether the drawing paste
alone does it.

Not done: hovering a `[file: …]` marker in the conversation shows nothing (the view's marker shows its picture);
`.xlsx` dates stay serial numbers.

### Checklist for Civil 3D

1. Attach > Files…: pick a PDF, an image and an `.xlsx`; three chips, hover each; send "what's in these files?".
2. Drop a file on the conversation (dashed frame while dragging), on the message box and on the toolbar: a chip each time.
3. Drop a `.dwg` and the 20 MB PDF: both refused with a message, nothing attached.
4. Copy two files in Explorer, Ctrl+V in the message box: two chips. Win+Shift+S a snip, Ctrl+V: a pasted image chip.
   Copy cells in Excel, Ctrl+V: pasted as text.
5. ✕ on a chip removes it; the chips are gone after sending; the prompt shows `[file: …]` markers.
6. A follow-up message about the file ("what was on page 2?") is answered without attaching it again.
7. History: reopen that conversation; its first message shows the markers.

The classic view (RichTextBox) gets drops the same way as the other controls, but won't be tested (decided
2026-12-30): if it doesn't take them there, that's accepted.

## Phases

| Phase | Scope | Why this order |
|---|---|---|
| 0. Spike | In a running Civil 3D: whether a drop on the palette reaches the control (and on which child), and send a 20 MB and a 150-page PDF through the palette's launch path to find the real limits and errors | Drop handling decides the main entry point; limits set the refusals |
| 1. Attach button | `FileAttachFeature`: file dialog, images, PDFs and text as content blocks, chips, limits, markers in the log | Useful alone, reuses `LaunchContext.Content` |
| 2. Drag and drop, spreadsheets | Drop target, `.xlsx` to CSV, clipboard image paste, `/attach file` | Builds on phase 1 |
| 3. By path | With native file access: large files given as a path for Read; optional copy to a `files` folder | Needs native file access |

## Open questions

- Should the view and files share one Attach menu and chip row? (Recommendation: yes, one button with a menu.)
- Should attachments be kept when a message is cancelled before it starts, as the view is today? (Recommendation: yes.)
- Should History show attachment names on resumed conversations, and can Export include them? Base64 in the session
  file makes these files large.
- Are there files users must not send (client contracts, personal data)? Attaching is explicit, so probably no block,
  but a note in the button tooltip may help.

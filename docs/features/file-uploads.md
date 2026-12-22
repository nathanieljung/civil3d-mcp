# File uploads

**Status:** scoped. **Goal:** the user can give Claude a file from the palette (an attach button, or drag and drop onto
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

Not yet known:

- Whether dropping a file on the palette reaches the WinForms control, or whether AutoCAD takes the drop first (it opens
  `.dwg` files and inserts others into the drawing).
- The real size limits through Claude Code: the API documents about 32 MB per request and 100 pages per PDF for page
  images; larger PDFs may fall back to text only or fail.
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

10 MB per file and 20 MB per message, PDFs up to 100 pages, text and CSV up to about 200k characters (cut with a
note saying so). Refuse with a clear message rather than send and fail. Tune after the spike. Warn in the chip tooltip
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

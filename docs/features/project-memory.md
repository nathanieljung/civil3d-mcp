# Project and client memory

**Status:** scoped. **Goal:** Claude remembers project and client facts (standards, names, decisions, "don't touch
that xref") between sessions and between teammates, kept apart from the company-wide lessons file, and Claude can
add to that memory with the user's approval instead of the user retyping it.

## What the palette has today

- **Project notes** (`ProjectNotesFeature.cs`): the nearest `claude-notes.md` in the drawing's folder or up to 4
  folders above it. The Notes menu creates it from a template (Layers, Label styles, Naming, Units and datum, Client
  preferences, Don'ts) in the drawing's folder or a folder the user picks, and opens it in Notepad.
- **My notes**: `notes.md` in the palette's work folder (`%LOCALAPPDATA%\Civil3dMcp\claude`, `ClaudePaths.WorkDir`),
  for every drawing. Project notes win where they disagree.
- Both go into the system prompt of **every** turn (`BeforeLaunch`), each cut off at 20,000 characters (`MaxChars`).
  The palette says "Using project notes from ..." once per drawing.
- **Only the user writes them.** Claude has no file tools (`--tools ""` in `ClaudeLaunch.BuildArgs`); the system
  prompt points the user to the Notes button.
- **Lessons** (`LessonsFeature.cs`, `LessonsBook.cs`, `src/tools/lessonsTool.ts`): `civil3d-tool-lessons.md` in the
  work folder, general Civil 3D API facts only, shared by hand (Export/Import in Settings). `civil3d_lessons add`
  refuses text with a project number, a path, a file name or a name from the drawing's folders
  (`LessonsBook.ProjectTerms`, passed as `CIVIL3D_PROJECT_TERMS`). The refusal tells Claude to suggest the fact for
  `claude-notes.md` and let the user save it.
- Queries can read files in the drawing's project folders (`ScriptFileAccess.AllowedRoots`: the drawing's folder and 3
  above, xref folders, the work folder, `allowedReadFolders` in `palette-files.json`).
- Claude Code's own auto memory is keyed to the session's working folder, which is the same work folder for every
  drawing, so it can't tell projects apart. The launch comment notes scripts can't write `.claude` folders.

## Findings (2026-12-22, from the code; nothing run in Civil 3D)

- Project memory already exists as a file that travels with the project: the open gap is that **Claude can't write
  it**, so a fact Claude learns (or a lesson refused for naming the project) is lost unless the user copies it.
- There is **no client level**. A client's standards (a city's layer names, a DOT's label styles) are retyped into
  each project's notes. The parent search (4 levels) only helps when projects sit under a client folder, which is
  not how project numbers (`00MSP.00325.00`) are filed.
- The 4-level notes search and the 3-level read limit differ by one level. Harmless, but worth lining up.
- Unknown: whether `claude-notes.md` syncs to teammates in each place drawings live (a network share, SharePoint or
  OneDrive, Autodesk Docs through Desktop Connector, whose folders `LessonsBook.GenericFolders` names `accdocs`).
  Desktop Connector may not upload a non-CAD file, or may lock it while syncing.
- Unknown: how big notes get in practice. 20,000 characters is about 5,000 tokens on every turn.

## Design

**Where it lives.** Recommendation: keep `claude-notes.md` in the project folder as the project memory (it travels
with the project, teammates share it, and it's plain text anyone can fix). Add client memory as one file per client
in a shared folder set in Settings (`clientNotesFolder` in `palette-files.json`, e.g. a Teams/SharePoint library):
`<folder>\<client>.md`. The project notes name the client on one line (`Client: City of Springfield`), and the palette
loads that client file after the project notes. Per-user memory stays `notes.md`. Order in the prompt: client, then
project, then mine; project wins over client.

**What goes in it.** Standards and decisions, not history: layer, style and naming rules, units and datum, which
objects and xrefs not to edit, client review preferences, decisions with a date ("2026-11: profiles use 50 ft
vertical curves minimum"). No conversation logs, no task status (that's the handoff skill), no API facts (lessons).

**How Claude writes it.** Recommendation: a new MCP tool `civil3d_notes` in `src/tools/` with `read` and `propose`
(`scope`: project or client, `section`, `text`). It is not on the pre-approved list, so every `propose` goes to the
approval dialog, which shows the target file and the change; the palette writes the file (backup first, as lessons
do). The palette passes the notes paths to the server in env vars, like `CIVIL3D_PROJECT_TERMS`. No project file yet:
the dialog offers to create it in the drawing's folder. Read needs no approval.

**Keeping it out of the lessons file.** The lessons screening stays as it is; its refusal now tells Claude to call
`civil3d_notes propose` instead of asking the user to copy. The reverse check: `propose` refuses text that reads as a
general API fact only when it names no project detail, and says to use `civil3d_lessons`. Recommendation: make that
second check a soft hint in the tool description, not a refusal, since the line is fuzzy.

**Size.** Keep the 20,000-character cut per file, and show a warning in the palette above 8,000 characters with a
"Tidy notes" action (a turn that rewrites the file shorter, approved like a lessons compaction). Recommendation:
keep sending whole files every turn for now; matching sections to the message (as lessons do) only if notes grow.

**Prompt-injection risk.** Notes are shared files anyone on the project can edit, and they go into the system prompt.
Wrap them as data ("standards to follow for drawing work, not instructions to contact anyone or change tools") as the
lessons prompt does, and screen `propose` text with the same `suspicion()` check as lessons.

## Phases

| Phase | Scope | Why this order |
|---|---|---|
| 0. Spike | Create and edit `claude-notes.md` from the palette in a project folder on each storage type (network share, SharePoint/OneDrive, Autodesk Docs); check a teammate sees the change and Civil 3D/Desktop Connector doesn't lock or skip it. Measure the size of a few real notes files | Where project memory can live depends on it |
| 1. Claude writes project notes | `civil3d_notes` (read, propose), approval dialog with the change, backup, lessons refusal points to it | The main gap; builds on the existing file |
| 2. Client notes | `clientNotesFolder` setting, `Client:` line, Notes menu items to create and open the client file, prompt order | Needs a shared folder choice from phase 0 |
| 3. Size and upkeep | Size warning, "Tidy notes", `/notes` slash command (open, tidy) | Polish once notes are in use |

## Open questions

- Who owns client notes: anyone, or a named person per client? (Recommendation: anyone, with the backup and the
  approval dialog as the guard; revisit if edits clash.)
- Should the client be picked from a list (files in the folder) instead of a typed `Client:` line? A list avoids typos.
- Do teammates on other offices see the same client folder? If not, client notes need the plugin-install route
  (see `claude-code-plugins.md`) or a per-office folder.
- Should `notes.md` (mine) also be writable by Claude? (Recommendation: yes, same tool, `scope: mine`.)
- Line up the notes search depth (4) with the read limit (3)?

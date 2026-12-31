# Native file read and write

**Status:** in progress. Phase 0 spike done; phases 1 (read only) and 2 (Write and Edit, connector-based handling of
other file types, ProjectWise folder limit) built on `feat/native-file-access` and checked in Civil 3D (2026-12-31).
Next: phase 3 (polish). **Goal:** palette sessions can read, search, write and edit files with tools that don't go through
Civil 3D scripts, limited to the drawing's project folders, with every write shown in the approval dialog first.

## Scope (decided 2026-12-31)

The plugin owns Civil 3D native files and data; for everything else it points Claude at the active connectors and
skills instead of building its own handling. Read, Write and Edit handle text (Read also opens PDFs and images).
Civil 3D native files (.dwg, .dwt, .dws, .dst) are refused with the Civil 3D tool to use. Any other file that isn't text
(.xlsx, .docx, a PDF to write, …) is refused with the connectors that are on (Microsoft 365 writes .xlsx, Bluebeam
writes PDFs, and so on), and Claude finds the tool with tool search; with none on, it offers a text format and points the
user to the Connectors menu. So a new connector adds file abilities with no plugin change, and requests like "can it
make a Word doc?" are answered by "turn on the connector", not new plugin code.

## What the palette has today

- `ClaudeLaunch.BuildArgs` passes `--tools ""` (or `--tools Skill` when skills are on), so palette sessions have no
  built-in tools: no Read, Write, Edit, Glob, Grep, shell or web. The system prompt says "You have no file or shell tools".
- `--allowedTools` lists `civil3d_query` (unless Strict), `civil3d_skills`, `civil3d_lessons` and `Skill(<name>)` for the
  chosen skills. `--settings` adds `permissions.ask` for `civil3d_execute`, `civil3d_query` in Strict and every connector,
  so the user's own allow rules can't skip the dialog.
- Anything not allowed goes to `--permission-prompt-tool mcp__civil3d__civil3d_approve` (`src/tools/approvalTool.ts`),
  which calls the plugin's `ApprovalService.RequestApproval`. `ApprovalPolicy.Decide` handles `civil3d_execute`,
  `civil3d_query` and connector tools; any other tool falls through to `AskUser(canWiden: false)`. The dialog
  (`ApprovalForm`) shows the code, Markdown for the lessons tools, or the tool input as indented JSON.
- Queries read files only through `ScriptContext.ReadText`, `ReadLines` and `OpenSideDatabase`. `ScriptFileAccess.AllowedRoots`
  allows the drawing's folder and up to 3 parents (`ParentLevels`), the xref folders, `allowedReadFolders` from
  `palette-files.json`, and the work folder. `TooBroad` drops drive roots, the profile and folders less than 3 levels under
  it. `Check` refuses any path with a `.claude` segment.
- `ScriptGuard` blocks `System.IO.File`, `Directory`, `FileStream` and the like in queries (`QueryBlockedTypes`). Scripts run
  by `civil3d_execute` may write files; `ApprovalPolicy.RiskOf` flags them ("writes files") so they ask even when approval
  is lowered. File writes today are C# code in the dialog, which is hard to review.
- The process runs in `ClaudePaths.WorkDir` (`%LOCALAPPDATA%\Civil3dMcp\claude`), not in the project folder.

## Findings (tested 2026-12-22 against Claude Code 2.1.333)

- `--tools "Read,Write,Edit,Glob,Grep" --add-dir <proj>` with `--permission-prompts none`, run from an unrelated working
  folder: Read of a file in `<proj>` ran with no prompt; Read of a file in a sibling folder and Write into `<proj>` both
  went to the permission prompt (denied there, since nobody could answer). So `--add-dir` gives read access without
  asking, and writes still ask in the default permission mode. With the palette's `--permission-prompt-tool` those
  prompts would reach `civil3d_approve`.
- `claude --help` lists `--restricted`: removes code-running tools and WebFetch unless `--tools` names them, ignores user,
  project and local settings (managed settings and `--settings` still apply), confines the file tools to the working
  directories (`--add-dir` included), refuses `bypassPermissions`, and lets only a person or the permission handler approve
  writes to settings, git and tool-configuration files. It looks made for this.
- The built-in Read also reads images and PDFs, which the file uploads feature can use.

## Spike results (2026-12-30, Claude Code 2.1.352)

Run from the command line the way the palette launches (working folder = a stand-in work folder, `--mcp-config` with a
stub approval server that logged every request and answered by rule, `--settings`, `--add-dir` for a project folder,
Haiku). Test folders: a project folder with a CSV, a sub folder, a `.claude` folder and a `CLAUDE.md`; an outside folder.

**What the approval tool receives** (the same shape `civil3d_approve` gets today: `tool_name`, `input`, `tool_use_id`):

| Tool | `input` |
|---|---|
| Write | `{ file_path, content }` |
| Edit | `{ file_path, old_string, new_string, replace_all }` |
| Read | `{ file_path }` (plus `offset`, `limit`, `pages` when used) |
| Glob | `{ pattern, path }` |
| Grep | `{ pattern, path, output_mode, -i, -n, glob, … }` |

A deny answer reaches Claude as the tool's error ("Denied by …"), and Claude reports it and carries on. Allowed Write and
Edit changed the files on disk.

**Permission mode.** The palette passes no `--permission-mode`, so palette sessions inherit the user's `defaultMode`
(here `auto`). With file tools that matters: in run 1 (`auto`, and a bare `Read` in `--allowedTools`), a read outside the
project folder ran with no prompt. `--permission-mode default` (or `--restricted`) gives `default`. The palette must pin it.

**`--restricted`:** pins the mode, and refuses anything outside the working folder and `--add-dir` folders outright (Read,
Write, Glob: "is outside …; --restricted confines the file tools"), with no prompt; reads inside run without asking;
Write and Edit still reach the approval tool; MCP tools and `--resume` work. **But it turns off the user's skills**:
the Skill tool listed only Claude Code's built-in skills, not `~/.claude/skills` (civil3d-handoff, civil3d-exhibits) or
plugin skills, which it lists without `--restricted`. That breaks the palette's Skills feature, so **not used**.

**Without `--restricted`, `--permission-mode default`:** reads inside `--add-dir` folders run without asking; Read, Glob
and Grep outside go to the approval tool (which can refuse them); deny rules hold; skills load.

**`permissions.ask` on Read, Glob and Grep** sends every one of them to the approval tool, inside the project folder too,
and it beats an allow rule for the same path (a user's allow rules can't skip it). So the palette can decide every file
access itself, by path, with `ScriptFileAccess` (the folders queries already use), instead of relying on Claude Code's
folder rules and whatever allow rules the user has.

**Deny rules and Windows paths:** `//C:/Users/...` does **not** match; `//c/Users/...` (lower-case drive, no colon),
`C:/Users/...` and `//**/folder/...` match. `Read(//**/.claude/**)` blocks `.claude` folders anywhere ("File is in a
directory that is denied by your permission settings").

**`CLAUDE.md` in an `--add-dir` folder is not loaded** (Claude didn't know the project code written in it).

Not yet known:

- UNC paths (`\\server\share`) and the Autodesk Docs drive in rules and in `ScriptFileAccess` checks.
- Whether a Read of a PDF or image through the approval path behaves the same (expected: same `file_path` input).

Earlier open questions, now answered above:

- What `civil3d_approve` receives for Write and Edit (expected `file_path`, `content`, `old_string`, `new_string`,
  `replace_all`) and for Read outside the allowed folders.
- Whether `--restricted` changes anything the palette relies on today (the user's settings are already overridden by
  `--settings`; skills and auto memory may behave differently).
- Whether `--add-dir` folders' `CLAUDE.md` files get loaded, and whether that is wanted.
- How deny rules such as `Read(//**/.claude/**)` match Windows paths, OneDrive folders and UNC paths.

## Design

### Tools: Claude Code's own, not a new MCP tool

Turn on Read, Glob and Grep always, and Write and Edit behind approval. Recommendation: use the built-in tools. They
already handle line ranges, images, PDFs, encodings, the read-before-edit check and file history; a custom MCP tool would
rebuild all of that. A custom tool only wins if path checks can't be made tight enough with flags and rules, which the
spike settles. No Bash or PowerShell.

### Folders allowed

Pass one `--add-dir` per root from `ScriptFileAccess.AllowedRoots` (same drawing folder plus 3 parents, xref folders,
`allowedReadFolders`, the work folder), so queries and native reads see the same folders and the user has one setting.
Add `permissions.deny` for `.claude` folders (Read, Write, Edit) and for the palette's own `palette-*.json` files and
`mcp-config.json` in the work folder. Recommendation: run with `--restricted` if the spike shows nothing breaks, so reads
can't leave those folders even if the user's settings allow it. Reads outside are denied, not asked: the dialog would
otherwise be one more interruption with little to judge.

### Approval for writes

- Put `Write` and `Edit` in `permissions.ask` (as for `civil3d_execute`) so the user's allow rules can't skip the dialog.
- `ApprovalService`: heading "Claude wants to create a file" or "...change a file", details with the full path and
  whether it exists. Body: for Edit, a before and after of the changed lines; for Write over an existing file, a diff; for a
  new file, the content. Use `ApprovalForm` as it is with plain text first; a coloured diff view can come later.
- `ApprovalPolicy.Decide`: new case for Write and Edit. They follow the drawing-change mode (Standard asks, Off doesn't)
  with "approve the rest of this message" allowed. Recommendation: writes to `.dwg`, `.dst`, `.xml` sheet set files or a
  file a drawing has open always ask, like `RiskOf`.
- The step in the palette log shows the path and is marked approved or denied through `NoteApproval`, as today.

### Fit with the script guard

Keep the guard as it is. Native tools don't run code, so they need path rules, not the symbol check. Change the system
prompt and lessons: read and search files with Read, Glob and Grep; keep `ReadText` for reading inside a query that also
uses the drawing; write files with Write or Edit, not `System.IO` in `civil3d_execute`. Once writes work, consider making
`RiskOf`'s "writes files" message point to Write.

### Decided from the spike

- No `--restricted` (it drops the user's skills). Pin `--permission-mode default`.
- `--tools` adds `Read,Glob,Grep` (phase 1) and `Write,Edit` (phase 2). `permissions.ask` lists all five, so every call
  reaches `civil3d_approve`.
- `ApprovalPolicy`: Read, Glob and Grep are decided without a dialog: allowed inside `ScriptFileAccess.AllowedRoots`,
  refused outside with a reason Claude can pass on ("outside the drawing's project folders; add the folder in Settings"),
  and in Strict mode asked. Glob and Grep with no `path` search the working folder (the work folder). Write and Edit
  show the dialog.
- `permissions.deny` as a second line: `.claude` folders anywhere. (The palette's own files in the work folder had rules
  too until 2026-12-31; dropped because deny rules answer before the palette can give its reason, see phase 2.)
- Keep `--add-dir` per root anyway, so Claude knows which folders it may use.

## Phase 1: built (2026-12-30), checked in Civil 3D (2026-12-31)

- `FileTools` (unit tested): the path each call reads (Read's `file_path`; Glob's and Grep's `path`, the work folder
  when left out, or the folder part of an absolute Glob pattern), the decision (allow inside the roots, ask in Strict,
  refuse outside, in `.claude`, for the palette's settings files and for paths with `..`, each with a reason Claude can
  pass on), deny rules in the `//c/...` form, the system prompt line and the step text.
- `ClaudeSession` computes the roots when a message starts (main thread: the drawing's folder and 3 parents, xref
  folders, `allowedReadFolders`, the work folder; existing folders only) and sets `LaunchContext.FileRoots` and
  `FileTools.Roots`.
- `ClaudeLaunch`: with roots, `--tools` adds Read, Glob and Grep, `permissions.ask` lists them, `permissions.deny` adds
  the rules, and one `--add-dir` per root. Always `--permission-mode default`.
- `ApprovalService`: Read, Glob and Grep are decided by `FileTools` before the approval policy: allowed with no dialog,
  refused with the reason (the step shows denied), or in Strict the dialog ("Claude wants to read a file").
- The conversation groups them as "Read files", each step showing the file, or what was searched for and where.
- The skills line in the system prompt now says Claude has no shell and can't write files.

### Checklist for Civil 3D (all passed, 2026-12-31)

1. In a saved drawing in a project folder: "list the PDFs and spreadsheets in this project" (Glob), then "what's in
   <a CSV or text file there>?" (Read). No dialog; steps under "Read files".
2. "Search the project for <a sheet number or word>" (Grep): matches with file names.
3. "Read C:\Windows\win.ini" (or any file outside): refused, Claude says it's outside and how to add a folder; the step
   shows denied.
4. "Read the palette's palette-settings.json": refused.
5. A PDF in the project folder: "summarize <file>.pdf" (Read of a PDF).
6. Strict approval mode: a read shows the dialog with the path; approve and deny once each. Connector tools keep
   their own setting under Strict ("Let reads run" still auto-allows connector reads, found 2026-12-31); the Strict
   hint, the connector note and the Strict chip's tooltip now say so.
7. Skills still listed and loadable; a resumed conversation still works.
8. An unsaved drawing (Drawing1): only the work folder is readable; Claude says so.

## Phase 2: built and checked in Civil 3D (2026-12-31)

- Write and Edit join Read, Glob and Grep in `--tools` and `permissions.ask`, so every write reaches `civil3d_approve`.
- **Where writes may go** (`FileTools.DecideWrite`, unit tested): `FileTools.WriteRoots`, the drawing's folder and 3
  parents and its xrefs' folders. Narrower than reads: not `allowedReadFolders` (added for reading, often shared
  standards) and not the work folder (palette settings, and the lessons file, which has its own screened tools).
  Refused with a reason: outside those folders, anything under the work folder, `.claude` folders, `..` paths and
  relative paths. An unsaved drawing has no write folders. This settles the open question on write folders.
- **ProjectWise** (found in the palette test, 2026-12-31): a drawing in `C:\pwworking\central01\d5561641` walked up to
  `C:\pwworking`, so reads and writes reached every project's local copies. `ScriptFileAccess` now recognizes a
  ProjectWise document folder (`d` or `dms` and 4+ digits) and doesn't walk up from it: reads and writes cover the
  drawing's own folder and its xrefs' folders (also document folders). This applies to `civil3d_query` reads too. With
  ProjectWise write folders, the system prompt says a written file is only on this computer until the user adds it to
  ProjectWise, and Claude says so after writing.
- **Settings file path:** every refusal and the system prompt give the full path of `palette-files.json` (in the work
  folder) and say the user edits it, creating it if needed. In the test Claude guessed the parent folder.
- **File kinds** (`FileTools.KindProblem`, unit tested; see "Scope"): checked after the path, for Read, Write and Edit.
  Civil 3D native files are refused with the tool to use (drawings: `civil3d_query` / `civil3d_execute`; sheet sets:
  `SheetSets`). An existing file is binary when its first 8 KB hold a zero byte; a new file when its extension is a
  common binary format (`.xlsx`, `.docx`, `.pdf`, images, …). Those are refused with the connectors on this message
  (`FileTools.Connectors`, from `ConnectorCatalog.Enabled`) and "search their tools", or "no connectors are on" and the
  Connectors menu. Read still opens PDFs and images itself.
- **Whether it asks** (`ApprovalPolicy.DecideWrite`): the drawing-change mode, like `civil3d_execute`. Strict and
  Standard ask; Off and an approved plan's turn (Trust approved plans) don't; "approve the rest of this message or
  conversation" covers writes too. A Write over an existing file is risky ("this write replaces an existing file") and
  asks anyway when "Always ask for risky scripts" is on. Edits aren't risky.
- **The dialog** (`ApprovalService.RequestFileWrite`, `FileTools.DescribeWrite`): "Claude wants to create / replace /
  change a file", the full path and a summary line ("New file, 12 lines"; "Replaces the whole file: 40 lines now, 42
  after"; "Changes one place in the file"). Body: a new file's content; for a replace, a plain line diff of the file on
  disk against the new content; for Edit, a diff of `old_string` against `new_string`. The diff (`FileTools.LineDiff`)
  marks lines `- `, `+ ` and `  `, keeps 3 unchanged lines around each change and folds longer runs into "… N unchanged
  lines". Files over 2 MB (or unreadable) aren't compared; the new content is shown with a note.
- `permissions.deny` is now only `Read(//**/.claude/**)` and `Edit(//**/.claude/**)`. Found in the palette test
  (2026-12-31): Claude Code applies deny rules **before** asking `civil3d_approve`, with a generic "File is in a
  directory that is denied by your permission settings", so an `Edit(<work folder>/**)` rule hid the palette's reason.
  The work folder and palette settings file rules (Read and Edit) were dropped: every call reaches the palette's check
  anyway (`permissions.ask`), and it says why.
- Also found: Claude Code refuses a Read of a file it knows is binary (`.xlsx`) **before** the permission check ("This
  tool cannot read binary files … use a skill … or a shell command"), so the palette's refusal never runs for those.
  The system prompt now says up front not to Read or Write other file types, to use a connector or ask the user to
  attach the file, and to ignore tool messages that suggest a shell. `KindProblem`'s read branch still covers binary
  files Claude Code doesn't recognize (and `.dst`, which reached it).
- The conversation groups them as "Changed files" ("Write index.csv", "Edit notes.md"), marked approved, auto-approved
  or denied.
- System prompt: lists the write folders, says each change is shown in a dialog (so write a whole file at once and
  group edits), to use Write and Edit instead of `System.IO` in `civil3d_execute`, that "Civil 3D native files (.dwg,
  .dwt, .dst, …)" go through `civil3d_query` and `civil3d_execute`, and that other file types go to a connector tool
  (naming the connectors on, or saying none are). The skills line now says only that there is no shell.

### Checklist for Civil 3D

Run 1 (2026-12-31, through a palette test prompt): 1, 2, 4 (outside), 5 (native files) and 6 (rest of message) passed.
The palette folder write and step 8 were refused by the work folder deny rule's generic text (rule since dropped), and
step 8 wasn't really tested (no `allowedReadFolders` set). Step 11 got Claude Code's own binary refusal (system prompt
fixed). Run 2: the palette folder write now gives the palette's reason (passed). Run 3: step 8 passed with
`civil3d-mcp\docs` in `allowedReadFolders` (read worked, write refused with the write folders). An earlier entry,
`…\OneDrive - Toole Design\Documents`, was dropped without a word as too broad (2 levels under the profile). Step 11
as a plain request: no Read, no shell, offered attaching, but first tried a `civil3d_query` script to unzip the
workbook (blocked by the script guard) and offered the same through `civil3d_execute`, without naming connectors; the
system prompt now rules out scripts that open other file types and asks Claude to say which connectors it checked.
A question about a `.dwg` was answered with `civil3d_query` (side database), no Read (passed). Run 4 (after a restart
with the ProjectWise build): step 12 passed: read and write folders are the drawing's and xrefs' `dNNNNNNN` folders,
`allowedReadFolders` and the palette folder are read-only, a Glob of `C:\pwworking\central01` is refused with the
settings file's full path, and after a write Claude said the file is local until added to ProjectWise. Step 11 with
the new prompt passed: no Read, no script, named the connector it checked (Bluebeam, PDFs only), offered attaching or
saving as CSV. Step 3 passed (approval Off: a new file ran without a dialog, the replace asked with "this write
replaces an existing file"; with risky checks off both ran). Step 9 passed, though not as expected: the Microsoft 365
connector's file tools only upload, copy or move finished files and can't build an .xlsx, so Claude said so and asked
(question panel) to make a CSV instead. A good case for letting Claude read the connectors' tools rather than keeping a
capability list in the plugin, which would have claimed Microsoft 365 writes .xlsx. Claude went to the connector's
tools directly (no Write step). Step 10 passed: no Write or script, offered a CSV (Save As .xlsx in Excel); it didn't
mention the Connectors menu, reasonably, having just found Microsoft 365 can't make one. Step 7 passed: in Drawing1
both writes were refused with no dialog (the palette folder; elsewhere "none: save the drawing first"). **All steps
passed (2026-12-31).**

12. A ProjectWise drawing (`C:\pwworking\…\dNNNNNNN`): the read and write folders are the drawing's and xrefs'
    document folders only, not `C:\pwworking` or the datasource folder; after a write, Claude says the file is local
    until added to ProjectWise.

1. In a saved drawing in a project folder: "make a CSV in this drawing's folder listing the layouts". The dialog says
   "create a file", shows the path and the content; approve, and the file is there. The step is under "Changed files".
2. "Add a column to that CSV" (Edit, or Write): the dialog shows a diff with `- ` and `+ ` lines; deny once (Claude
   says it was denied and doesn't retry the same change), then approve.
3. A Write over an existing file with approval Off: it still asks, with "this write replaces an existing file". Turn off
   "Always ask for risky scripts": it runs, and the step shows auto-approved.
4. "Write a file to C:\Temp" (outside): refused with the allowed folders; no dialog; the step shows denied.
5. "Edit the lessons file directly": refused (palette's own folder). "Write a .dwg" or "read the .dst": refused as
   Civil 3D native files, pointing to `civil3d_execute` or `SheetSets`.
6. Approve with "the rest of this message", then a second write in the same message: no dialog.
7. An unsaved drawing: a write is refused with "save the drawing first".
8. A file in an `allowedReadFolders` folder: readable, but a write is refused.
9. Microsoft 365 on: "make an Excel file of the layouts". Claude goes to a Microsoft 365 tool (through tool search),
   or if it tries Write first, the refusal names Microsoft 365 and Claude switches. Connector approval applies.
10. No connectors on: the same request ends with a CSV offer and a pointer to the Connectors menu.
11. "Read <an .xlsx in the project>": refused, naming the connectors on (or the Connectors menu) and attaching it.

## Phases

| Phase | Scope | Why this order |
|---|---|---|
| 0. Spike | Through the palette's real launch path: `--tools` with the five tools, `--add-dir` per allowed root, `--restricted`, deny rules for `.claude`. Record what `civil3d_approve` gets for Write, Edit and an outside Read, and check that skills, lessons and resume still work | Decides built-in tools vs. a custom tool, and whether `--restricted` is usable |
| 1. Read only | Read, Glob, Grep on; roots passed as `--add-dir`; deny rules; system prompt and lessons updated | Useful alone, no new approval path |
| 2. Writes | Write and Edit in `permissions.ask`; `ApprovalPolicy` case; dialog text with the path and a plain diff | Needs the input shapes from the spike |
| 3. Polish | Coloured diff in `ApprovalForm`, Settings switch to turn the tools off, tell Claude when an `allowedReadFolders` entry is ignored as too broad, label which read folders come from `palette-files.json`. (The "always ask" list for drawing and sheet set files became a refusal in phase 2.) | After the basics are in use |

## Open questions

- Should the work folder stay readable? It holds palette settings and the MCP config. (Recommendation: allow a `files`
  subfolder only, used by uploads, and deny the rest.)
- Should Strict mode also ask for reads? (Built: yes, to match `civil3d_query` in Strict.)
- Writes go to the drawing's folder, 3 parents and xref folders (phase 2). Parents three levels up can still be a whole
  client folder; narrow to the drawing's own folder if that proves too wide in use.
- Do users want a "files Claude changed this turn" list next to Undo turn? Claude Code's file history might support a
  revert, but `-p` mode use of it is untested.

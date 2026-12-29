# Native file read and write

**Status:** scoped. **Goal:** palette sessions can read, search, write and edit files with tools that don't go through
Civil 3D scripts, limited to the drawing's project folders, with every write shown in the approval dialog first.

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

Not yet known:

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

## Phases

| Phase | Scope | Why this order |
|---|---|---|
| 0. Spike | Through the palette's real launch path: `--tools` with the five tools, `--add-dir` per allowed root, `--restricted`, deny rules for `.claude`. Record what `civil3d_approve` gets for Write, Edit and an outside Read, and check that skills, lessons and resume still work | Decides built-in tools vs. a custom tool, and whether `--restricted` is usable |
| 1. Read only | Read, Glob, Grep on; roots passed as `--add-dir`; deny rules; system prompt and lessons updated | Useful alone, no new approval path |
| 2. Writes | Write and Edit in `permissions.ask`; `ApprovalPolicy` case; dialog text with the path and a plain diff | Needs the input shapes from the spike |
| 3. Polish | Coloured diff in `ApprovalForm`, "always ask" list for drawing and sheet set files, Settings switch to turn the tools off | After the basics are in use |

## Open questions

- Should the work folder stay readable? It holds palette settings and the MCP config. (Recommendation: allow a `files`
  subfolder only, used by uploads, and deny the rest.)
- Should Strict mode also ask for reads? (Recommendation: yes, to match `civil3d_query` in Strict.)
- Should writes be limited to the drawing's own folder rather than all read roots? Parents three levels up can be a whole
  client folder.
- Do users want a "files Claude changed this turn" list next to Undo turn? Claude Code's file history might support a
  revert, but `-p` mode use of it is untested.

# Subassembly editing

**Status:** scoped, nothing built. **Goal:** let Claude modify Subassembly Composer `.pkt` files for Civil 3D 2027,
with results shown in the palette (a preview image and a comparison table) and Composer kept as the final check.

## Key finding: the engine cannot run inside the plugin

Composer 2027 (`SubassemblyComposer.exe`, `Subassembly.WorkflowEngine.dll`, `Subassembly.API.dll`) targets
.NET Framework 4.7.2 and is built on Windows Workflow Foundation (`System.Activities`). The plugin runs on .NET 10, which
has no Workflow Foundation, so it cannot load `WorkflowHost` or `CodeValidator`. The feature needs a small
**.NET Framework helper program** that the MCP server or palette calls. It would:

- unzip and rezip `.pkt` files, keeping every zip entry and each part's BOM state
- run `WorkflowHost` for a set of parameters and return points, links, shapes and codes as JSON
- run `CodeValidator.ScanInvalidChars` / `ParseCodes` on every code string
- draw a cross-section preview as a PNG

Composer has no automation API, so "working directly in Composer" would mean driving a WPF designer through UI
Automation. Not recommended. At most: open the finished file in Composer for the user to review (not yet checked
whether it accepts a file path on the command line).

## Showing results

The palette already handles images from the user to Claude (`ViewImageFeature`, `ImageTip`). New piece: show images
**from Claude to the user** in the conversation log, such as a preview PNG a tool returns. An Artifact is suited to a
shareable original-vs-modified report, not to daily editing.

## Phases

| Phase | Scope | Why this order |
|---|---|---|
| 0. Spike | Helper loads one `.pkt`, runs it with default parameters, outputs JSON and a PNG. Needs the Autodesk sample PKTs (none installed locally). | Proves the helper works before any interface is built |
| 1. Read-only | `subassembly_inspect`: parameters, targets, enums, code list, flowchart summary, preview for a parameter set, shown in the palette | Useful by itself, no risk |
| 2. Compare | Original vs. modified over a set of test cases, compared per ActivityId, with a table and overlay image | Turns the test method below into a tool |
| 3. Edit | Narrow operations: change literal codes, add a parameter or enum (all three parts), add a switch/branch, place nodes. Text edits only, backup first, validator before saving | Uses "only add parameters" and "branch, don't compute" |
| 4. In Civil 3D | Import the `.pkt`, add it to a test assembly or corridor with `civil3d_execute`, take a screenshot | Answers the open `Point.Origin.Offset` question |

Every phase ends by handing the GUI check to the user. A headless run only proves the file runs, not that Composer
accepts it.

## Open questions

- First real use case: changing codes or adding parameters in existing custom `.pkt` files (for example to match a CADD
  standard), or building new subassemblies? This decides whether phase 3 starts with codes or with geometry.
- Target versions: 2027 only, or also 2025 files? Composer 2023, 2025 and 2027 are installed.
- Does `Point.Origin.Offset` equal the attach offset in a real corridor, including nested subassemblies?
- Does a code field accept a variable holding a string? (Composer variables are Double only, so probably not.)
- Is there a supported way to run Composer's GUI validation headlessly beyond `CodeValidator`?
- At what copy count does the "branch, don't compute" approach become unmanageable? (Largest file so far: 8 switches
  with 3 copies each.)

## Lessons learned (from earlier subassembly work)

Items marked **[verified]** were tested directly; **[observed]** came from docs or inference.

### 1. The GUI and the runtime engine validate differently

1. An expression in a code field (for example `"Top" & If(Flag = 2, "_X", "")`) ran correctly in the headless engine
   but showed errors on every coded point in Composer. **[verified]** A runtime test cannot show a file is acceptable
   to the editor.
2. Composer's code-field rule: each field is split on spaces and commas. Every piece must be a literal code, a quoted
   literal, or the name of an input parameter or variable. These characters are rejected:
   `` ` ~ ! @ # $ % ^ & * ( ) = [ ] { } \ | : ; ' , < > / ? `` **[verified via `CodeValidator`]**
3. So computed codes are not possible natively. Vary codes by branching to literal-coded copies of the geometry.
   Decide this at design time.
4. Run the GUI's own checks before delivering: `CodeValidator.ScanInvalidChars` and `ParseCodes` in
   `Subassembly.WorkflowEngine.dll`, called by reflection from PowerShell, on every distinct code string.
5. Say what was not tested. A headless pass means "runs", not "opens, previews and saves in Composer".

### 2. The .pkt format

- A `.pkt` is a zip (System.IO.Packaging): `<guid>.xaml` (a Workflow `Flowchart`, UTF-8 BOM), `.atc` (tool and parameter
  XML), `.emd` (enum groups, `DefinedVariables`), `.cdmd`, `.cfg`, `.pvd`, `[Content_Types].xml`. The `.atc` points at the
  XAML; there is no compiled DLL. **[verified]**
- Keep every zip entry and the BOM state of each part when rewriting.
- **Parameters.** Offset/elevation targets appear only in the XAML (`InArgument(asw:OffsetTarget)` with a preview
  default such as `new PreviewOffsetTarget("X", False, 0)`). Other parameters appear in both XAML and `.atc`. A
  disabled preview target (`EnabledFlag="False"`) is what makes it invalid in preview.
- **Enums.** Three matching pieces: `.emd` `EnumGroup` with `EnumItem`s, the `.atc` parameter with its `<Enum>` block
  (`DataType="long"`), and the XAML `EnumType` default (`new EnumType(key, "Name")`).
- **Variables.** Only `Double`. Declared in `Flowchart.Variables`, created by `InternalVariableDefine`, and listed in
  `.emd` `<DefinedVariables>`.
- **Flowchart nodes** can be inline or top-level children of `Flowchart` with a trailing `<x:Reference>` list. A node
  needs a unique `x:Name`, an entry in that list (if a child), and its own view state. Duplicate or dangling names break
  the file. Activity `ActivityId`s must be unique.
- **Layout is data too.** New nodes with no `ShapeLocation` stack on top of each other. Give every node a position and
  remove stale `ConnectorLocation` points so Composer re-routes connectors. View state sits in different places for
  steps, decisions and switches (a switch's own view state comes after its Default branch).
- **Surgical text edits beat re-serialising.** Round-tripping the XAML through an XML library renames prefixes and drops
  namespace declarations that `mc:Ignorable` depends on. Edit as text, with tests.
- Learn the format by unzipping the project's own files and the Autodesk sample PKTs; copy how Composer writes a
  construct rather than inventing one.

### 3. Engine behaviour

- **Running headless:** `WorkflowHost(xamlText, false).Execute(dictionary)` from `Subassembly.WorkflowEngine.dll` in the
  Composer install folder. Plain `WorkflowInvoker` fails to resolve point-name variables like `P4.x`. Pass typed values
  in the Execute dictionary; extended parameters are read-only after creation. **[verified]**
- Empty codes are dropped by the engine; never rely on that and never write them.
- **Targets.** A target has `IsValid`; an unassigned target is invalid. An offset target's local X equals target offset
  minus `Point.Origin.Offset` (public static). `Point.OriginOffset` is non-public. Left-side offsets are negative, so a
  build-direction distance is `(Side = Left ? -1 : 1) * (Target.Offset - Point.Origin.Offset)`. Whether this equals the
  attach offset in a real corridor is **[open]** until tested in Civil 3D.
- **Expressions.** VB `If()` works; `Choose()` does not. Use nested `If()`.
- **Activities with codes:** Create Point (point and auto-link codes), Create Link, Create Shape, and
  `FilletArcActivity` (easy to forget) all carry codes. A search for codes must cover all four.

### 4. Design patterns that survived

- **Branch, don't compute.** One switch on an integer variable (`OwnerNo.toString`), Default = original geometry, other
  keys = copies with literal codes. Keep the default path byte-identical to the original so "no change" is provable.
- **Merge, then branch.** Group consecutive same-scope steps (including preceding uncoded points) into one named
  Sequence so there is one switch per run, not one per step. A node reached from several paths is a hard boundary.
- **Name for humans.** Label switches and branch Sequences (`<group> [Variant]`); keep display names stable.
- **Only add parameters.** Never rename, remove, reorder or change defaults of existing ones; new ones default to
  reproducing current output.
- **Offset targets over expressions** for position-dependent behaviour, with an explicit override parameter (Auto /
  forced values) and tolerance / max-search parameters.
- When no native route exists for a feature (a stock subassembly's drop-down that would need a branch per option), drop
  it and say so rather than faking it. Document dropped features in the file description.
- **Cloning a stock subassembly.** Stock subassemblies are not available as `.pkt` source. Rebuild from the published
  parameter and code tables and state in the description what was not tested (for example superelevation).

### 5. Testing method that worked

1. Extract the XAML of the original and the new file; run both headless over a case matrix.
2. Cases: defaults, both sides, parameter variants, forced overrides, each target scenario (valid same side, valid
   opposite side, beyond max search, both targets, unassigned).
3. Compare points (offset, elevation), links, shapes and their codes per ActivityId. Baseline cases must match the
   original; list intended differences up front.
4. Static audit: only intended literals remain, all code strings pass the validator, names and ids unique, references
   resolve, no overlapping node rectangles.
5. When a difference appears, check the test harness before the file.
6. Keep the harness and a version of the files for each structural revision.

### 6. Process

- Read the spec's hard requirements against the format before building.
- Make backups before the first edit, outside the production folder; keep each intermediate version.
- Ask the user to confirm GUI behaviour on one file before replicating a structure across many.
- Use a scratch directory for unzipped files and scripts.
- Document as you finish: a README of the structure for people, and a short CLAUDE.md of rules for agents.

## Knowledge for the agent

Once built, most of the lessons above should become a `skills/subassemblies/` skill (format reference, engine calls,
design patterns). General API facts also belong in the lessons file, with no project details.

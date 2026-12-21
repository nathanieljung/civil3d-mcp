# Sheet Set Manager renumbering

**Status:** in progress. **Goal:** the palette works with the Sheet Set Manager, so renumbering sheets and updating
the fields that show the numbers is one approved step.

## Scope

Sheet sets are kept both ways, and both must work:

- **File sets:** a classic `.dst` in a project or network folder. The documented AcSm API reads and saves them.
- **Cloud-connected sets** (Connected SSM, `.dst` on ACC through Desktop Connector). The local `.dst` is a read-only
  cache until Desktop Connector gives this machine the set. While it's read-only, edits stay in memory and the save
  fails **silently**.

First version:

1. **Read:** list the open sheet sets, and one set's subsets and sheets (number, title, layout, drawing, custom
   properties), with read-only, cloud and lock state. *(built)*
2. **Renumber from a rule:** sequential numbers (whole set or per subset, start, step, padding) and pattern-based numbers
   or titles (subset code + index). A preview table first; the change only after the user approves it. *(built)*
3. **Update fields:** after a renumber, open each affected drawing, update its sheet fields, save, and report drawings
   that were locked or missing. *(next)*

## Design

- **Script global, not a new MCP tool.** Scripts get `SheetSets` (`SheetSetTools`), next to `Document`, `CivilDoc`...:
  `List()`, `Read(dst?)`, `PreviewRenumber(rule, dst?)`, `ApplyRenumber(rule, token, dst?)`. Skills in
  `skills/sheetsets/` show Claude the two-step flow. The tool descriptions name the global.
- **Preview, then apply with a token.** `PreviewRenumber` returns every sheet in scope (old → new), warnings
  (duplicate numbers across the whole set, empty values) and a Markdown `Table`, plus a `Token`: a hash of all old
  and new values. `ApplyRenumber` recomputes the plan and refuses, changing nothing, unless the token matches, so the
  user gets exactly the table they approved.
- **Apply only in civil3d_execute.** `ScriptGuard` blocks `SheetSetTools.ApplyRenumber` in queries, so it always goes
  through the approval dialog.
- **Refuse rather than lose edits.** Apply stops before changing anything when the `.dst` is read-only (the silent
  save failure) or locked by someone else. Afterwards it checks the file's time and size changed (`Saved`). The
  file revision isn't a reliable save indicator.
- **Which set:** a `.dst` path (must be in the drawing's project folders, the same check as `ReadText`), else the set
  this drawing's current layout belongs to (`GetParentSheetSet`), else the only set the SSM has open. A set that was
  opened by path is closed again afterwards.
- **Rules** (`SheetNumbering`, no AutoCAD types, unit tested): patterns with `{n}`, `{n:000}`, `{subset}`, `{code}`
  (subset name's first word: "C" from "C - Civil"), `{number}`, `{title}`. Options: `Start`, `Step`,
  `RestartPerSubset` (one counter per subset, so a nested subset between a subset's sheets doesn't reset it),
  `Subsets` (by name or path, nested included), `SkipDoNotPlot`. Sheets are numbered in sheet set order.
- **Interop:** `AcSmComponents.Interop.dll` is referenced with `EmbedInteropTypes`. The interop references
  `AXDBLib`, which AutoCAD doesn't ship as a file, and AutoCAD only loads the interop when the SSM palette needs it.
  The manager comes from ProgID `AcSmComponents.AcSmSheetSetMgr.<AutoCAD major version>` (25 for 2025/2026, 26 for
  2027). The cloud interface (`IAcSmDatabase_Internal3`) is only in the 2027 interop (`ACSM_CLOUD` constant).

## API facts (tested 2026-12-07, Civil 3D 2027)

- AcSm interfaces are IUnknown-only, so `dynamic` and `InvokeMember` fail; use the typed interop. Create the manager
  with `Activator.CreateInstance(Type.GetTypeFromProgID(...))` and cast; `new AcSmSheetSetMgr()` fails.
- A cloud-connected set reports `IsCloudBased=true`. The flag is session state: a copy opened from a temp path
  reports false.
- `SetNumber`/`SetTitle` inside `LockDb`/`UnlockDb(commit=true)` change values in memory even when the save fails.
  Once the file became writable, SSM flushed the pending changes by itself.
- Undocumented `IAcSmDatabase_Internal3` / `IAcSmSheetSetMgr_Internal2` have change-queue methods (`AddChange`,
  `MergeChangesFromWebSSM`, `SaveToFileForced`). Changes seem to flow web → desktop. Not used.
- **Cloud renumber not saved (2026-12-21):** on a cloud-connected set whose `.dst` was writable, `ApplyRenumber`
  returned `Saved = false`. The numbers changed in memory only, and whether they were saved later is unconfirmed. So
  the read-only check alone doesn't catch it. Now the preview warns on cloud sets, the result says NOT SAVED and tells
  the user to save the set from the Sheet Set Manager, and `Read()` returns `FileWritten` to check later.
- The test log is at `%LOCALAPPDATA%\Civil3dMcp\claude\ssm-web-test-results.md` (not in the repo: it names a
  production project).

## Sheet fields (tested 2026-12-21, Civil 3D 2027)

- Use `AcSm` fields: `%<\AcSm Sheet.Number>%` and `%<\AcSm Sheet.Title>%` (add `\f "%tc1"` for uppercase), set with
  `AttributeReference.SetField`, then `AddNewlyCreatedDBObject` and `Evaluate()`. `AcVar CurrentSheetNumber` /
  `CurrentSheetTitle` fields made through the API show `####` (child status OtherError, no message), even with a
  valid `AcSheetSetData` link. The Field dialog makes AcSm fields too.
- AcSm sheet fields store no link to a sheet: each resolves to the sheet for the layout it's on, so one field code
  works on every layout. The drawing must belong to the set (`AcSheetSetData` in its named object dictionary).
- Check the child field (`GetChildren()[0].EvaluationStatus.Status`, `GetStringValue()`) and the attribute's
  `TextString`. The top-level field always reports Success.
- `Field.GetData` takes string keys only, and fields have no way to list or count their data items. Dialog-made fields store no
  data keys, so there's nothing hidden to copy.
- The `sheet_fields` skill puts these fields in a title block's attributes on every layout and reports the ones that
  failed.

## Prior art

[abrman/dst-edit](https://github.com/abrman/dst-edit) is a browser editor that decodes `.dst` files directly (a
character cipher over the XML). It has **no license**, so none of its code may be copied. Ideas only: a grid
editor, number series, find and replace, CSV export/import matched by sheet ID, drawing path checks, and keeping XML
the tool doesn't understand. We use the AcSm API instead, which reads and writes the file for us.

## Next steps

1. Try a renumber on a **copy** of a file set and check that `Saved` is true and SSM shows the new numbers.
2. Cloud sets: confirm whether the earlier `Saved = false` renumber was saved from SSM (`Read().FileWritten`, ACC
   version history). Test a cloud set locked by someone else (should be refused). If cloud saves never reach the disk
   through the API, decide whether to refuse cloud sets in `ApplyRenumber` or look at
   `IAcSmDatabase_Internal3.SaveToFileForced` on a throwaway set.
3. Field updating (phase 3): after a renumber, evaluate the AcSm fields in each affected drawing. Untested: whether
   AcSm fields evaluate in a side database (not open in the editor), or whether drawings must be opened.

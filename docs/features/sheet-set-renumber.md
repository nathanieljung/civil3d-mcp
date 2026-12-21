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
- **Cloud renumber saved late (2026-12-21):** on a cloud-connected set whose `.dst` was writable, `ApplyRenumber`
  returned `Saved = false` (nothing written within 2 s). The renumber was saved and synced later. Unknown whether
  that was only time, or the user opening and closing the set's properties or opening a sheet. It matches
  2026-12-07, when SSM wrote the pending changes by itself minutes later. So on cloud sets the write is delayed, not
  lost. The preview warns about it, the result says NOT SAVED YET with a timestamp, and `Read().FileWritten` shows when
  it's written.
- The test log is at `%LOCALAPPDATA%\Civil3dMcp\claude\ssm-web-test-results.md` (not in the repo: it names a
  production project).

## Shared cloud sets (Connected SSM)

A cloud set that several users have open reports read-only and cloud-based, and `ApplyRenumber` refuses it. The
local `.dst` is only a cache: the 2027 Connected SSM opens sets from Forma Data Management directly (not through
Desktop Connector) and syncs co-edits in real time.

**How it syncs (from the install, 2026-12-21):** the Connected SSM is a web app hosted in AutoCAD
(`Support\ApplicationHome\index.js`). It talks to native AcSm code over AutoCAD's JavaScript bridge
(`AcJsCoreStub.crx`), using JSON messages named `AutoCAD_SheetSetManager.*`:

- Native → web (handlers the web app registers): `ApplySheetSetChanges(fileId, changeSet)`, `SaveSheetSet(fileId)`,
  `GetSheetSetContainer(fileId)`, `CloseSheetSet`, `SetActiveSheetSet`, `CreateSheetSet`.
- Web → native: `SheetSetModifiedByRemoteClient(fileId, changeSet)` and `SheetSetChangedByRemoteClient` (another
  user's edits: where `IAcSmDatabase_Internal3.MergeChangesFromWebSSM` fits), `SheetSetOpenedInWebSSM`,
  `SheetSetOpeningInWebSSM`, `SheetSetActivatedInWebSSM`, `SheetSetClosedInWebSSM`, `ReloadSheetSet`, `getDstFileInfo`,
  `openDwg`, `showRenameSheetDialog`.

So edits to a shared set travel as change sets (AcSm change tracking: `AddChange`, `Suspend/ResumeChangeTracking`)
that the web app pushes to the cloud, not as `.dst` writes. Hypothesis: an API edit on the set the Connected SSM has
open is tracked and pushed like a UI edit, and the read-only refusal blocks a path that would work. No public API
covers this; anything found depends on undocumented behaviour.

**Experiments, least invasive first:**

1. *(built)* Watch: `SheetSets.Watch()` registers an `IAcSmEvents` listener on the set and the manager, and records
   every event, changes in lock/read-only/dirty/revision/file time, and sheet differences after database-level
   events. `SheetSets.State()` reads the cloud file id, revision, fingerprint, lock owner and dirty flag. Skill
   `watch_sheet_set`. Watch while a user renumbers one sheet in the Connected SSM, and while a second user edits.
2. A plain API edit on the shared set (an experimental switch past the read-only refusal): `LockDb`, `SetNumber` on one
   sheet, `UnlockDb(commit)`. Does the second user see it, and when?
3. If it isn't pushed: `NotifyRegisteredEventHandlers` with a change event, which may be what the user's manual
   actions did when a renumber was saved late.
4. Last resort: `AddChange` (arguments guessed from the `.dst` XML).

Fallback: keep an approved renumber and apply it when the set becomes writable (the known working path).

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
2. Cloud sets: run the watch (experiment 1 above) on a throwaway shared cloud set with a second user. Learn which
   events a UI renumber and a remote edit cause, and what triggers the delayed write. Then try experiment 2.
3. Field updating (phase 3): after a renumber, evaluate the AcSm fields in each affected drawing. Untested: whether
   AcSm fields evaluate in a side database (not open in the editor), or whether drawings must be opened.

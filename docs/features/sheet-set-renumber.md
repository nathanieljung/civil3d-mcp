# Sheet Set Manager renumbering

**Status:** in progress. **Goal:** the palette works with the Sheet Set Manager, so renumbering sheets and updating
the fields that show the numbers is one approved step.

## Scope

Sheet sets are kept both ways, and both must work:

- **File sets:** a classic `.dst` in a project or network folder. The documented AcSm API reads and saves them.
- **Cloud-connected sets** (Connected SSM, `.dst` on ACC through Desktop Connector). A shared set's local `.dst` is a
  read-only cache: the SSM saves edits to the cloud, not to that file. An API edit on a read-only `.dst` stays in
  memory and its save fails **silently**.

First version:

1. **Read:** list the open sheet sets, and one set's subsets and sheets (number, title, layout, drawing, custom
   properties), with read-only, cloud and lock state. *(built)*
2. **Renumber from a rule:** sequential numbers (whole set or per subset, start, step, padding) and pattern-based numbers
   or titles (subset code + index). A preview table first; the change only after the user approves it. *(built)*
3. **Update fields:** *(decided: not needed)* AcSm sheet fields update when each drawing is opened, saved or plotted;
   the palette doesn't write drawings for this (see "Field updating in closed drawings").

## Design

- **Script global, not a new MCP tool.** Scripts get `SheetSets` (`SheetSetTools`), next to `Document`, `CivilDoc`...:
  `List()`, `Read(dst?, details)`, `PreviewRenumber(rule, dst?)`, `ApplyRenumber(rule, token, dst?)`,
  `PreviewSheetEdits(edits, dst?)`, `ApplySheetEdits(edits, token, dst?)`, plus the diagnostics `State`, `Watch`,
  `WatchEvents` (a typed `WatchReport`), `StopWatching` and `RefreshPalette`. Skills in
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
  (subset name's first word: "C" from "C - Civil"), `{number}`, `{title}`, and the shifts `{number+k}` /
  `{title-k}`. Options: `Start`, `Step`, `RestartPerSubset` (one counter per subset, so a nested subset between a
  subset's sheets doesn't reset it), `Subsets` (by name or path, nested included), `FromSheet`, `ExcludeSheets`,
  `SkipUnnumbered`, `SkipDoNotPlot`. Sheets are numbered in sheet set order.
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

## Watch results on a shared cloud set (2026-12-21, Civil 3D 2027, about 280 sheets)

- **No event names the edited sheet**, for local or remote edits: only `ACSM_DATABASE_MODIFIED_BY_USER` (on the
  database) fires. The watcher's `diff` is the only way to tell which sheets changed.
- **A local edit in the SSM has three steps** (confirmed with the 3 s poll over several edits):
  1. *Lock, no event:* opening the Rename and Renumber dialog takes the lock ("locked here") and the **fingerprint
     changes** at once.
  2. *Edit:* closing the dialog fires `MODIFIED_BY_USER`, and the diff shows the changed sheets (about 20 s after the
     lock in the test: the time the dialog was open).
  3. *Save, no event:* a few seconds to minutes later (for example when the user clicks off the set) the lock goes
     back to unlocked. The fingerprint doesn't change. Revision, dirty, file time and size don't change either: the save
     goes to the cloud, not the local `.dst`.
  The first watcher only rechecked state on events and missed steps 1 and 3; it now polls every 3 s. An earlier
  reading that the fingerprint changes on save was wrong (the lock and the save happened between two reads).
- **Cloud refreshes:** `LOAD_BEGIN`/`LOAD_COMPLETE` with the lock "opening from the cloud" for about 2 s, with or
  without an edit (once a few seconds after a save, once about 4 minutes after).
- **Remote edit (a coworker's save):** `MODIFIED_BY_USER`, the lock "syncing remote changes" with the sheet changes,
  `RELOAD_COMPLETE` about 2.5 s later, then unlocked. Each remote save arrived as its own batch, within a minute of the
  save (maybe seconds; not timed).
- **Revision, read-only, dirty and the local file time and size are useless on cloud sets.** The lock shows an edit
  in progress and its release the save; the fingerprint marks the lock being taken. So the API has no direct sign
  that a cloud save finished, and `ApplyRenumber`'s `Saved` only means the local `.dst` was rewritten.
- **Read-only is always true on a shared cloud set**, yet the SSM on the same machine edits and saves it, taking the
  lock first. So the read-only refusal is the wrong test for cloud sets; whether the API can take the cloud lock the
  way the UI does is untested (experiment 2).
- Rule-based renumbering can't set arbitrary values on named sheets. A restore worked out with two rules on one subset
  (each previewed as changing exactly the intended sheets), but a per-sheet setter would be safer.
- One rule has one scope for number and title, so "numbers across the whole set, titles within one subset" takes two
  rules (two previews and tokens; the second goes stale once the first is applied).
- **A second scan (about 280 sheets):** a copied sheet with the same number and title shifted every later sheet's
  number by one, and `Read` with every field went over the MCP result limit (about 50 KB). Added: `Read(dst,
  details: false)` (no drawing paths, descriptions or custom properties) and `Read().Duplicates` (each number on more
  than one sheet, flagged "same title" when the titles match). Preview warnings now say when a duplicate is already
  in the set ("already on N sheets; the rule leaves them") rather than caused by the rule. `WatchEvents` returns
  `unread` and `recordedSinceStart` instead of the unclear `total`.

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

1. *(built, run 2026-12-21: results above)* Watch: `SheetSets.Watch()` registers an `IAcSmEvents` listener on the
   set and the manager, and records every event, changes in lock/fingerprint/read-only/dirty/revision/file time, and
   sheet differences after database-level events. It also polls the state every 3 s (a UI timer, on the main thread),
   because a cloud save raises no event. `SheetSets.State()` reads the cloud file id, revision, fingerprint, lock
   owner and dirty flag. Skill `watch_sheet_set`.
2. *(built, works on 2027)* A plain API edit on the shared set: `ApplyRenumber` no longer refuses a read-only `.dst` when
   the set is cloud-connected and open in the SSM. It edits the SSM's copy (`LockDb`, `SetNumber`/`SetTitle`,
   `UnlockDb(commit)`) and leaves the cloud save to the SSM. Guards:
   - Only from rest: the lock must be unlocked (not an unsaved local edit, remote changes arriving or a reload).
   - Not on a set opened by path (it would be a plain local copy, not the SSM's cloud set).
   - Read-only or not: the local `.dst` of a shared set was seen writable (2026-12-21, after a "Session Timed Out" and
     a reload, with no other user in the set), so a cloud-connected set open in the SSM always takes this path; before,
     a writable one fell to the file-set path. The SSM's timeout can't be seen through the API (state looked normal),
     so the preview tells Claude to have the user reload first if the SSM shows "Session Timed Out".
   - Civil 3D 2027 only. Earlier versions refuse. Later versions refuse unless `allowUntestedVersion: true` (a soft
     block: the user agrees to try it).
   - No waiting afterwards: the call runs on AutoCAD's main thread, where the SSM saves, so the 2 s file check of the
     file-set path could hold the save up. (That wait may explain the earlier late saves.)
   - The result carries the state before and after, and warns about sheets whose values didn't take in the SSM's copy.
   **Result (2026-12-21, Civil 3D 2027, it works):** two applies (13 titles each, a change and its revert) on a shared
   set of about 280 sheets. Each fired `MODIFIED_BY_USER`, then the lock went to "locked here" with a new fingerprint,
   the diff listed all 13 changes, and the lock came back to unlocked (the cloud save) 0.4 to 0.65 s after the edit,
   with no event. A coworker's SSM showed the edit, the AcSm title fields in the drawings updated, and two later cloud
   refreshes kept the values. Revision, read-only, dirty and the local `.dst` never changed.
   **Palette (solved):** the SSM palette on this machine kept showing the old values, even after cloud refreshes,
   while the database, the cloud and the fields had the new ones. `NotifyRegisteredEventHandlers` with
   `ACSM_DATABASE_CHANGED` (21) on the database redraws it, and changes no data, lock, fingerprint or revision.
   `SHEETS_RENUMBERED` (14) on the sheet set didn't; `RELOAD_COMPLETE` (28) wasn't tried. The cloud apply now raises
   21 itself ("palette refreshed" in its notes); `SheetSets.RefreshPalette()` (default 21, execute only) remains for
   a manual redraw.
   **Per-sheet edits (2026-12-21):** `ApplySheetEdits` saved one title edit and its revert (lock released 0.8 and
   1.8 s later), and a 252-edit batch matched by sheet id in one lock cycle of about 1 s (one diff of 252 changes;
   reading the set back confirmed every value). The token matched when the execute script rebuilt the edit list the
   same way as the preview.
Experiments 3 (`NotifyRegisteredEventHandlers` to push a change) and 4 (`AddChange`) weren't needed: the plain edit
is saved and pushed by the SSM itself.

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

## Field updating in closed drawings (tested 2026-12-21, Civil 3D 2027, shared cloud set)

- `FIELDEVAL` is 31 by default (open, save, plot, eTransmit, regen), so a drawing's sheet fields catch up whenever
  it's opened, saved or plotted. A closed drawing keeps the **old** values in the file meanwhile: that's what the ACC
  viewer, file previews and anything reading the DWG without AutoCAD show.
- **A side database evaluates AcSm fields.** In a closed drawing read with `ReadDwgFile` (not opened in the editor)
  while the SSM had the set open, `Database.EvaluateFields(FieldEvaluationContext.Demand)` updated all 24 stale sheet
  number and title fields (9 layouts) to the set's values, child status `Success`. In memory only: nothing was saved.
- Blank sheet numbers show the field's placeholder `----` in the drawing; not stale.
- Seen once: a `%<\AcSm SheetSet.Total Sheets>%` field read 281 in a set of 284 sheets, unchanged after evaluating.
  Not investigated (it may count only some sheets).
- **Decision (2026-12-21): the palette doesn't write drawings to update fields.** They update when opened, saved or
  plotted, and writing closed project drawings (each uploaded by Desktop Connector on ACC) isn't worth the risk. The
  apply result says so. Phase 3 is closed.

## Prior art

[abrman/dst-edit](https://github.com/abrman/dst-edit) is a browser editor that decodes `.dst` files directly (a
character cipher over the XML). It has **no license**, so none of its code may be copied. Ideas only: a grid
editor, number series, find and replace, CSV export/import matched by sheet ID, drawing path checks, and keeping XML
the tool doesn't understand. We use the AcSm API instead, which reads and writes the file for us.

## Next steps

1. Try a renumber on a **copy** of a file set and check that `Saved` is true and SSM shows the new numbers.
2. *(done)* Cloud sets on 2027: saving, the palette refresh and per-sheet edits work.
3. *(built)* A per-sheet setter: `PreviewSheetEdits(edits)` / `ApplySheetEdits(edits, token)` with
   `SheetEdit(Sheet, Number, Title)`, the sheet found by id, layout name or current number (exactly one match).
   Same warnings, token, guards and cloud path as the renumber (shared apply code). Skill `set_sheets`. Tested.
4. *(built, untested in Civil 3D)* From the per-sheet test, where inserting one sheet took a hand-built list of 252
   edits: rule options `FromSheet` (start at a sheet, in set order), `ExcludeSheets` and `SkipUnnumbered`, and the
   shift tokens `{number+1}` / `{title-1}` (the value's last whole number, padding kept). An insert is two rules
   (numbers from the next sheet, titles within the discipline's subset) plus a `set_sheets` edit for the new sheet;
   the `renumber_sheets` skill shows it. **Numbers shift by default; titles only when the user asks** (one project
   numbers its titles by discipline, most keep titles as names). Since `{title±k}` shifts the last number, the
   preview warns about shifted values shaped unlike the rest (`OddShapes`: "PLAN STA 10+00" among "C1.04"s).
   Possible later: shifting a sheet's custom property the same way.
5. *(decided: not built)* Field updating (phase 3): drawings update their sheet fields when opened, saved or plotted.
6. *(built, works on a shared cloud set, 2026-12-21)* Custom property edits: `PreviewPropertyEdits` / `ApplyPropertyEdits` with
   `PropertyEdit(Scope, Name, Value, Create)`, Scope "set", a subset path, or a sheet. Same token, guards, cloud path,
   version limit and palette refresh as the sheet edits (one shared apply core, `Run`). AcSm:
   `GetCustomPropertyBag().GetProperty(name).SetValue(value)` (the value keeps its flags); a new property is an
   `AcSmComponents.AcSmCustomPropertyValue.<major>` object with `InitNew(owner)`, `SetFlags`, `SetValue` and
   `bag.SetProperty`. Flags (interop `PropertyFlags`): 1 set property, 2 sheet property (in the set's bag: the
   definition every sheet gets), 4 subset, 8 child. Refused: values that aren't text (`TransmittalSetups` is a COM
   object; now left out of `Read` too), sheet property definitions with Scope "set", unknown names without `Create`,
   and new sheet properties the set doesn't define. Skill `sheet_properties`, which also covers keeping a
   "Total Sheets" set property up to date (the SSM doesn't; one project's read 281 for 284 sheets). Kept separate
   from the renumber (no `syncTotalSheets` option): the property name and what counts differ by project.
7. `SheetSets.Help()`: method signatures and type members, since reflection is blocked in queries.
8. Per-sheet edits on the shared set, run 2026-12-21 (by sheet id, each one lock cycle of about 1 s, every value
   confirmed): inserting an unnumbered sheet into a discipline (252 sheets), fixing a duplicate number (137) and
   numbering an unnumbered sheet (282).
9. **Insert/remove round trip on the shared set (2026-12-22, Civil 3D 2027, 284 sheets).** Copied a layout
   (`LayoutManager.CopyLayout`, then QSAVE), imported it into a nested subset after a given sheet (raw interop),
   `{number+1}` with `FromSheet` and `SkipUnnumbered` (156 sheets, cloud save confirmed by the lock going back to
   unlocked), numbered and titled the new sheet with `ApplySheetEdits`, checked 1 to N with no gaps or duplicates,
   removed the sheet (raw interop), `{number-1}`, checked against the original 1 to 284, deleted the layout (other
   layouts kept their order). `CreateDatabase` made a new `.dst` (raw interop); deleting it failed (`File.Delete` is
   blocked in scripts). Raw interop facts:
   - `IAcSmSubset.InsertComponent(sheet, x)` inserts **before** x; `InsertComponentAfter(sheet, x)` after it, null
     at the end of the subset. `ImportSheet` takes an `AcSmAcDbLayoutReference` (`InitNew(db)`, `SetFileName`,
     `SetName`), the layout saved to disk, inside `LockDb`/`UnlockDb`.
   - `RemoveSheet` and `AcSmSheetSetMgr.Close` take the coclass types (cast to `AcSmSheet` / `AcSmDatabase`).
   - A database made with `CreateDatabase(path, "", true)` drops out of the manager's list when the script ends.
   - Raw `LockDb`/`UnlockDb` edits on the cloud set saved to the cloud the same way as `ApplyRenumber`.
   - A script's own interop can bind to another add-in's copy of the AcSm interop (types in a `...26Lib.interop`
     namespace). The plugin embeds its own, so the helpers below don't depend on it.
   - A read-only query of `Read()` (details) plus `WatchEvents(false)` right after `ApplySheetEdits` froze Civil 3D
     ("stopped responding" after about 2 s; the next call timed out at 120 s), then recovered by itself. Cause
     unknown. `WatchEvents` only copies a list under a lock, and the watcher runs on the main thread, so the likelier
     suspect is `Read` with details resolving 284 drawing paths through Desktop Connector during the cloud save. The
     skills now say: confirm the save with a small `State()` query, and `Read(details: false)`.
   - `PreviewRenumber` gave the same token before and after a sheet moved: the token hashed only the changed sheets.
10. *(built, untested in Civil 3D)* Structure changes: `PreviewChanges(change)` / `ApplyChanges(change, token)` with
   `SheetSetChange` (ops `SheetSetOp.Import`, `Remove`, `Move`, `AddSubset`, `RemoveSubset`, `RenameSubset`, applied
   in order, then an optional number shift or `RenumberRule`). `SheetSetChange.InsertSheet` (import, the new sheet
   takes the next sheet's number, the later numbers +1) and `RemoveSheet` (remove, the later numbers -1) do an insert
   or removal in one apply, so the shared set never sits half-renumbered. The plan runs on a copy of the set's tree
   (`SheetStructure`, unit tested); new sheets are "new1", "new2"... The apply does the steps and the values in one
   `LockDb`, compares the set with the preview (order, subsets, numbers, titles) and commits only if they match.
   Imports are refused when the drawing is open with unsaved changes (DBMOD, or `Saved` for other open drawings) or
   the saved file has no such layout (read in a side database). Moves are done by remove-then-insert (see 13). Skill `sheet_structure`. Whether `UnlockDb` without commit really drops
   the edits on a cloud set isn't known.
11. *(built)* All tokens now cover the whole set's order and membership (each sheet's id and subset, in order), so a
   moved, added or removed sheet anywhere makes an apply refuse.
12. *(built, untested)* `CreateSheetSet(path, name, description, templateDst)` (project folders only, a new file) and
   `DeleteSheetSet(path)`: a Yes/No dialog (default No) before deleting, closes the set in the SSM first, refuses
   cloud-connected sets and `ACCDocs` folders. Both civil3d_execute only.
13. **Helper test run (2026-12-22, Civil 3D 2027, shared cloud set of 284 sheets, plus a file-based test set).**
   Passed: import checks, insert (unlocked in 0.7 s), token refusal after a drag in the SSM, remove (0.9 s),
   subsets and create/delete on a file set (the dialog's No kept the file), and the refusals (the cloud `.dst` delete
   refused at once, with no dialog). Cloud applies took 3 to 5 s, file applies about 0.1 s, with no freezes. The set
   ended back at its baseline.
   - **Moves fail at apply** on the cloud set, and nothing was committed (the set reloaded from the cloud in about
     0.5 s). Within a subset, `InsertComponent` of a sheet already in the subset adds a second entry rather than
     moving it (the check found the sheet in two places). Between subsets, `InsertComponent` throws
     `ArgumentException` "Value does not fall within the expected range".
   - **Move experiment (2026-12-22, scratch file sets, 7 ways, each on its own new set):** `RemoveSheet` from its
     subset, then `InsertComponent` (or `InsertComponentAfter`) in the target, works within a subset and between
     subsets: same sheet id, owner updated, and the order holds after closing and reopening the file. A
     `SetOwner(target)` before the insert changes nothing. Inserting before removing fails: between subsets it throws
     the `ArgumentException` above (with or without `SetOwner`); within a subset the insert adds a second entry, and
     removing it then takes both out in memory while the file still has the old order. `ApplyChanges` now moves by
     remove-then-insert. Not yet tried on a cloud set, where the remove and insert may sync as two changes, or with
     a sheet's custom properties (they stay on the same object, but this wasn't checked). The interop also has
     `IAcSmDatabase_Internal3.AddChange(changeType, id, name, value, vt, targetId, index)`, which may be how the
     Connected SSM records a move.
   - Fixed from the findings: the token now covers the shift settings and the `Renumber` rule (it covered only their
     results). A preview warns when numbers would be out of set order afterwards, and `Read` lists `OutOfOrder` pairs
     (neighbouring numbered sheets whose numbers go down, compared only between numbers of the same shape, so
     discipline order isn't flagged), which catches a drag in the SSM. Imports warn when the layout is already a
     sheet in another set the SSM has open. Every refusal of the change itself now throws at the preview (an
     unsaved drawing, a missing layout or "Model" used to come back as a "will refuse" warning with a token); the
     save checks shared with the other previews (a read-only file, the Civil 3D version) stay warnings. An AcSm error inside a step now
     names the step.
   - Not changed: the helpers reach only the drawing's project folders and the palette's own folder, so with every
     project folder under `ACCDocs`, file-set tests have to use the palette's folder.
14. **Moves through `ApplyChanges` on a file set (2026-12-29, Civil 3D 2027).** A scratch drawing with six layouts
   was made in a side database and saved to the palette's folder. A new set had subsets A and B with three sheets
   each, all added in one apply. Within a subset (`Move("3", before: "1")`, no renumber): the preview warned that
   numbers would be out of order, the apply matched the preview, the sheet ID was unchanged, no sheet appeared twice
   and `Read().OutOfOrder` flagged the new order. Between subsets with a renumber in the same apply
   (`Move("2", subset: "B")`, `Renumber = { Number = "{n}" }`): 7 changes, matched the preview, 1 to 6 with no
   duplicates or out-of-order pairs, IDs kept. The set wasn't open in the SSM, so the check read the saved file. Not
   yet checked: the moved sheet's custom properties.
15. **Move on the shared cloud set (2026-12-29, Civil 3D 2027, 286 sheets).** Within a four-sheet subset, the last
   sheet moved before the one ahead of it (no renumber), then back after it, each with a preview and
   `SheetSets.Watch` running. Each apply matched its preview and saved in one cycle: one
   `ACSM_DATABASE_MODIFIED_BY_USER`, lock taken, one `ACSM_DATABASE_CHANGED`, unlocked 0.75 to 0.9 s later. So the
   remove-then-insert synced as one change, not two. The sheet kept its ID, nothing was duplicated, the user saw the
   new order in their SSM, and the set ended exactly where it started (286 sheets, its own duplicates and out-of-order
   pair unchanged). Not checked: another user's view of the move.
16. **Renumber on a file set (2026-12-29, Civil 3D 2027, the scratch set from 14).** `{code}-{n:00}` with
   `RestartPerSubset` gave A-01, A-02, B-01 to B-04 (6 changed, saved). Then `{number+1}` with `FromSheet = "B-02"`
   moved B-02 to B-04 up to B-03 to B-05 and left the sheets before alone (3 changed). The earlier preview's token was
   refused with this rule (nothing changed); the right token applied. Read back from the file each time: no
   duplicates or out-of-order pairs.

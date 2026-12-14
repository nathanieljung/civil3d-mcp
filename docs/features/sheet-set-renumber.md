# Sheet Set Manager renumbering

**Status:** on hold. **Goal:** the palette works with the Sheet Set Manager so renumbering sheets and updating fields
is seamless.

## Background

- The team used Web SSM in Civil 3D 2025, which has no public API. Autodesk retired Web SSM in AutoCAD 2026.1.1 in favour
  of the Connected SSM (`.dst` files and the AcSm API).
- The plugin was built against the 2025 references (`C_References`); 2027 runs on .NET 10, so expect some rework.
- First version: a **sequential renumber with a preview** (old → new table) that the user approves before anything
  changes.

## What is known (test log from 2026-12-07, Civil 3D 2027)

- The documented COM API has no web/cloud types. AcSm interfaces are IUnknown-only, so `dynamic` and `InvokeMember` fail;
  use the typed interop (`AcSmComponents.Interop.dll`). Create the manager with
  `Activator.CreateInstance(Type.GetTypeFromProgID("AcSmComponents.AcSmSheetSetMgr.26"))` and cast to
  `IAcSmSheetSetMgr`; `new AcSmSheetSetMgr()` fails with a cast error.
- A cloud-connected set reports `IsCloudBased=true`, and its local `.dst` is a read-only Desktop Connector cache.
- Classic edits (`SetNumber`/`SetTitle` inside `LockDb`/`UnlockDb(commit=true)`) change values in memory, but the save
  fails **silently** while the file is read-only: no error, `.dst` bytes unchanged.
- Once the file became writable (the user was the last one in), SSM flushed the pending in-memory changes by itself. All
  280 sheets then matched the numbering rule.
- `GetFileRevision()` did not change after the flush, so don't use it as a save indicator. Use file timestamp and bytes.
- A copy opened from a temp path reports `IsCloudBased()=false`: the cloud flag is session state, not stored in the file.
- Undocumented interfaces exist (`IAcSmDatabase_Internal3`, `IAcSmSheetSetMgr_Internal2`) with change-queue methods
  (`AddChange`, `MergeChangesFromWebSSM`, `SaveToFileForced`). Changes seem to flow web → desktop; whether desktop → web
  works through them is untested.
- Still unconfirmed: whether Desktop Connector uploaded the flush as a new ACC version, and whether Web SSM shows the
  new numbers.

The full test log is at `%LOCALAPPDATA%\Civil3dMcp\claude\ssm-web-test-results.md` (not in the repo; it names a
production project, so summarise before copying anything into the repo).

## Next step

Confirm what the 2027 Connected SSM offers (cloud `.dst`? file-based?), then check the 2027 API references and .NET
version before creating a feature branch.

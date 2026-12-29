---
name: sheet_structure
category: sheetsets
description: Add a layout to a sheet set as a sheet (and shift the later numbers), remove or move sheets, add, remove or rename subsets, or create or delete a .dst, with a preview the user approves first
requires_write: true
parameters:
  - name: change
    type: string
    required: true
    description: What to change - e.g. insert layout X of drawing Y after sheet C1.04, remove sheet 12, move a sheet, add a subset
---

## Step 1: preview (civil3d_query)

```csharp
// Insert a layout after a sheet; the new sheet takes the next sheet's number and the later numbers go up by one.
// Sheets are found by id, layout name or current number. Pass number:/title: to set them yourself.
var change = SheetSetChange.InsertSheet(@"C:\...\Plans\C-PLAN.dwg", "C1.05", after: "C1.04");

// Other changes (any mix, applied in order; a sheet imported earlier in the change is "new1", "new2"...):
// SheetSetChange.RemoveSheet("C1.07")                      // and the later numbers go down by one
// new SheetSetChange { Ops = {
//     SheetSetOp.Move("C1.09", before: "C1.03"),              // or subset: "..." to move to the end of a subset
//     SheetSetOp.AddSubset("C - Civil/Erosion Control"),     // at the end of its parent
//     SheetSetOp.RenameSubset("C - Civil/Details", "Civil Details"),
//     SheetSetOp.RemoveSubset("Spare"),                     // must be empty
//     SheetSetOp.Import(@"C:\...\EC.dwg", "EC-1", subset: "C - Civil/Erosion Control", number: "C5.01", title: "EROSION CONTROL"),
// } };
// Shift options: shiftFollowing: false (no renumber), shiftSubsets: new[] { "C - Civil" } (only there),
// change.ShiftTitles = true (only if the user asked: titles' last number shifts too),
// or change.Renumber = new RenumberRule { ... } to renumber after the ops instead of a shift.

var plan = SheetSets.PreviewChanges(change, null);
return new { plan.Steps, plan.Changed, plan.Warnings, plan.Token, plan.Table };
```

Show the user `Table` (the steps, then the number and title changes; new sheets marked "(new)") and every warning,
and ask them to approve. Go through warnings about oddly shaped numbers and duplicates with them.

## Step 2: apply (civil3d_execute, after the user approves)

```csharp
var change = /* exactly the change from the preview, built the same way */;
return SheetSets.ApplyChanges(change, "TOKEN_FROM_PREVIEW", null);
```

## Usage Notes
- Anything the apply would refuse makes the preview throw, with the reason (a missing sheet or subset, a subset that
  isn't empty, "Model", a drawing with unsaved changes, a layout the saved file doesn't have). Tell the user why. Save problems (a read-only file, the Civil 3D version for
  cloud sets) come back as warnings saying the apply will refuse, as in the other previews.
- Imports need the layout **saved** in the drawing (the sheet set reads the file). A layout made with
  `LayoutManager.CopyLayout` needs a QSAVE first, then preview again.
- An import of a layout that's already a sheet (in this set, or in another set the Sheet Set Manager has open) warns;
  ask the user before going on.
- A warning "Numbers would be out of set order afterwards" means the change leaves numbers out of sequence. Offer a
  `Renumber` rule in the same change, limited with `Subsets` or `FromSheet`; leave them only if the user wants that.
- Moves (within a subset or between subsets) keep the sheet's id. They work on file-based sets; on a shared cloud set
  they're untested, so say so before the first one, and after it ask the user to check the Sheet Set Manager (and
  someone else's view, if possible). A move usually needs a `Renumber` too (see the warning above).
- The apply does every step and the new numbers in one edit, then compares the set with the preview. If they differ,
  nothing is committed and it says where they differ: tell the user, and ask them to check (and reload) the set.
- Removing a sheet takes it out of the set only: the drawing and layout stay. To delete the layout too, do that
  separately in the drawing (the user's call).
- The token covers the order and membership of the whole set: any change in the set since the preview (by anyone)
  makes the apply refuse; preview again.
- Shared cloud sets: as in `renumber_sheets` (Civil 3D 2027, the palette refresh, the version limit). Others see the
  change within seconds, so preview every change and get the user's approval. Confirm the save afterwards with
  `SheetSets.State().Lock == "unlocked"` in its own small query.

## Sheet set files (civil3d_execute)

```csharp
// A new empty file-based set in the drawing's project folders (optionally from a template .dst)
return SheetSets.CreateSheetSet(@"C:\...\Sheets\Test.dst", "Test set", description: null, templateDst: null);

// Delete a file-based .dst: the user confirms in a dialog (default No). Refuses cloud-connected sets and
// Desktop Connector (ACCDocs) folders. Closes it in the Sheet Set Manager first; the drawings are kept.
return SheetSets.DeleteSheetSet(@"C:\...\Sheets\Test.dst");
```

Scripts can't delete files themselves (`System.IO` is blocked): use `DeleteSheetSet`.

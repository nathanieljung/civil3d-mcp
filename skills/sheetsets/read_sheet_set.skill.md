---
name: read_sheet_set
category: sheetsets
description: List the open sheet sets, or read one sheet set's subsets and sheets (number, title, layout, drawing, custom properties) through the Sheet Set Manager
requires_write: false
parameters:
  - name: dstPath
    type: string
    required: false
    description: Path to the .dst; leave out for the set this drawing belongs to (or the only open set)
---

## Code Template

```csharp
// Sheet sets the Sheet Set Manager has open (name, file, sheet count, read-only, cloud, lock)
var open = SheetSets.List();

// One set: null = the set this drawing belongs to, or the only open set; or pass the .dst path.
// details: false leaves out drawing paths, descriptions and custom properties (use it for large sets)
var set = SheetSets.Read(null, details: false);

return new
{
    open,
    set.Name, set.File, set.ReadOnly, set.CloudBased, set.Lock,
    set.Duplicates,   // sheet numbers on more than one sheet
    set.OutOfOrder,   // numbered sheets whose number is lower than the one before (e.g. after a drag)
    set.Subsets,
    sheets = set.Sheets.Select(s => new { s.Subset, s.Number, s.Title, s.DoNotPlot, s.Layout }),
};
```

## Usage Notes
- Works in civil3d_query. `SheetSets` is a script global; it uses the Sheet Set Manager (AcSm) API, so the
  sheet set's `.dst` doesn't need to be open in the SSM palette (a path is opened and closed again).
- A `.dst` path must be in the drawing's project folders (the same folders `ReadText` can read).
- Sheets come in sheet set order. `Subset` is the subset path (`"C - Civil/Details"`), empty for sheets directly in the set.
- With `details: true` (the default), `Read` resolves every sheet's drawing path, which on a cloud set may go through
  Desktop Connector. Use `details: false` unless the paths are needed, and not right after an apply (one such query
  froze Civil 3D for a while; the cause isn't known yet).
- Results over about 50 KB are cut off: a set of a few hundred sheets with every field is too big. Use
  `details: false`, return only the columns needed, or page through `set.Sheets` (`Skip`/`Take`).
- `s.Properties` holds the sheet's custom properties (only with `details: true`) and `set.Properties` the set's
  (with the sheet property definitions). Only text values are listed. To change them, see `sheet_properties`.
- `SheetSets.Help()` lists every SheetSets method and the members of its types (reflection is blocked in queries).
- `Duplicates` lists each number used by more than one sheet, with the sheets' ids, titles, layouts and subsets, and
  "(same title)" when the titles match too (often a copied sheet, which shifts every later sheet's position by one).
  Report them to the user.
- `OutOfOrder` lists neighbouring numbered sheets whose numbers go down in set order (only numbers of the same shape
  are compared, so "C1.10" then "L1.01" isn't listed). Usually a sheet dragged in the Sheet Set Manager; offer a
  renumber (`renumber_sheets`).
- `ReadOnly` true on a file-based set means the API can't save it. On a shared cloud-connected set (`CloudBased`
  true) the local `.dst` is read-only only sometimes (seen writable when no one else had the set open) and doesn't
  matter: edits go through the Sheet Set Manager's copy, which saves to the cloud (see `renumber_sheets`). If the
  Sheet Set Manager shows "Session Timed Out", the user reloads the set before any edit.

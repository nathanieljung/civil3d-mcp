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

// One set: null = the set this drawing belongs to, or the only open set; or pass the .dst path
var set = SheetSets.Read(null);

return new
{
    open,
    set.Name, set.File, set.ReadOnly, set.CloudBased, set.Lock,
    set.Subsets,
    sheets = set.Sheets.Select(s => new { s.Subset, s.Number, s.Title, s.DoNotPlot, s.Layout, s.Drawing }),
};
```

## Usage Notes
- Works in civil3d_query. `SheetSets` is a script global; it uses the Sheet Set Manager (AcSm) API, so the
  sheet set's `.dst` doesn't need to be open in the SSM palette (a path is opened and closed again).
- A `.dst` path must be in the drawing's project folders (the same folders `ReadText` can read).
- Sheets come in sheet set order. `Subset` is the subset path (`"C - Civil/Details"`), empty for sheets directly in the set.
- `s.Properties` holds the sheet's custom properties and `set.Properties` the set's; leave them out of the result unless needed (large sets).
- `ReadOnly` true means the Sheet Set Manager can't save the set: on a cloud-connected set (`CloudBased` true)
  Desktop Connector keeps the file read-only until it gives this machine the set. Renumbering is refused then.

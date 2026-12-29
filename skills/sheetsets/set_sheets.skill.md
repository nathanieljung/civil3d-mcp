---
name: set_sheets
category: sheetsets
description: Set the number and/or title of specific sheets (by sheet id, layout name or current number) in a sheet set, with a preview table the user approves first
requires_write: true
parameters:
  - name: edits
    type: string
    required: true
    description: Each sheet to change (id, layout name or current number) with its new number and/or title
---

## Step 1: preview (civil3d_query)

```csharp
var edits = new[]
{
    new SheetEdit("C-101", Number: "12", Title: "C1.01"),  // by layout name
    new SheetEdit("g1A2B", Title: "Site Plan"),            // by sheet id (from SheetSets.Read)
    new SheetEdit("7A", Number: "8"),                      // by current number
};
var plan = SheetSets.PreviewSheetEdits(edits, null);   // null = this drawing's set; or the .dst path
return new { plan.InScope, plan.Changed, plan.Warnings, plan.Token, plan.Table };
```

Show the user `Table` (old → new) and every warning, and ask them to approve.

## Step 2: apply (civil3d_execute, after the user approves)

```csharp
var edits = new[] { /* exactly the edits from the preview */ };
return SheetSets.ApplySheetEdits(edits, "TOKEN_FROM_PREVIEW", null);
```

## Usage Notes
- For one or a few named sheets. For a sequence over many sheets use `renumber_sheets` (a rule).
- `SheetEdit(Sheet, Number, Title)`: `Sheet` is matched by sheet id, then layout name, then current number (case
  ignored) and must match exactly one sheet; a number used by two sheets throws, listing their ids: use the id.
  `null` keeps a value. Values are literal (no `{n}` tokens).
- `ApplySheetEdits` is blocked in civil3d_query and refuses (changing nothing) unless the token matches the preview.
- Large batches work: 252 edits (matched by sheet id) saved to a shared cloud set in one apply. Build the edit list
  the same way in the preview and the apply script, so the token matches.
- Shared cloud sets, version limits, refusals and `Saved`: as in `renumber_sheets` (the same apply code, which also
  refreshes the Sheet Set Manager palette). Start `SheetSets.Watch(null)` before applying to a cloud set.
- To shift numbers to make room for an inserted sheet, use `renumber_sheets` (`{number+1}` with `FromSheet`), not
  a hand-built list.

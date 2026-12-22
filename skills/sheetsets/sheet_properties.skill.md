---
name: sheet_properties
category: sheetsets
description: Change custom property values of a sheet set, a subset or sheets (e.g. the set's Total Sheets, a sheet's discipline), with a preview table the user approves first
requires_write: true
parameters:
  - name: edits
    type: string
    required: true
    description: Each property to change - where (set, subset path or sheet), its name and the new value
---

## Step 1: preview (civil3d_query)

```csharp
var set = SheetSets.Read(null, details: false);
var edits = new[]
{
    // Scope: "set", a subset path ("C - Civil/Details"), or a sheet by id, layout name or current number
    new PropertyEdit("set", "Total Sheets", set.Sheets.Count(s => s.Number.Trim().Length > 0).ToString()),
    new PropertyEdit("C-101", "Discipline", "Civil"),
};
var plan = SheetSets.PreviewPropertyEdits(edits, null);
return new { plan.Changed, plan.Warnings, plan.Token, plan.Table };
```

Show the user `Table` and every warning, and ask them to approve.

## Step 2: apply (civil3d_execute, after the user approves)

```csharp
var edits = new[] { /* exactly the edits from the preview, built the same way */ };
return SheetSets.ApplyPropertyEdits(edits, "TOKEN_FROM_PREVIEW", null);
```

## Usage Notes
- Only existing properties change unless an edit has `Create: true`; a misspelled name is refused with the owner's
  property list. Each property keeps its flags (set, sheet or subset property).
- Values are text. Properties that aren't (e.g. `TransmittalSetups`, a COM object) are left out of `Read` and
  refused here.
- In the set's own properties, sheet property **definitions** (the defaults every sheet gets) sit next to the set's
  properties; editing a definition with Scope "set" is refused. Edit the sheets' values instead.
- A sheet can only get a new property the set defines as a sheet property (flags are copied from a sheet that has it).
- "Total Sheets" is a set property the Sheet Set Manager doesn't keep up to date by itself (title blocks show it
  through `%<\AcSm SheetSet.Total Sheets>%`). After adding or removing sheets, offer to update it. Count what the
  project counts (here: numbered sheets); ask if unsure. The property name differs between projects: check
  `set.Properties` first.
- Shared cloud sets, the 2027 version limit, refusals and the palette refresh: as in `renumber_sheets` (the same
  apply code). Property edits on cloud sets were built after the sheet edit tests and are untested: start
  `SheetSets.Watch(null)` first and check the lock is released after the apply.
- `SheetSets.Help()` lists every SheetSets method and the members of its types.

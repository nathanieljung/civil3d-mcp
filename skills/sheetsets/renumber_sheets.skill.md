---
name: renumber_sheets
category: sheetsets
description: Renumber sheets (or rebuild titles) in a sheet set from a rule, with a preview table the user approves first
requires_write: true
parameters:
  - name: number
    type: string
    required: false
    description: New number pattern, e.g. "{n}", "C-{n:00}", "{code}{n:000}"; null keeps numbers
  - name: title
    type: string
    required: false
    description: New title pattern, e.g. "{code}-{n} {title}"; null keeps titles
  - name: subsets
    type: string[]
    required: false
    description: Only these subsets (name or path, nested subsets included); leave out for all sheets
---

## Step 1: preview (civil3d_query)

```csharp
var rule = new RenumberRule
{
    Number = "{n}",            // tokens: {n} {n:000} {subset} {code} {number} {title}; null = keep numbers
    Title = null,              // null = keep titles
    Start = 1, Step = 1,
    RestartPerSubset = false,  // true: {n} starts again in each subset
    Subsets = null,            // e.g. new[] { "C - Civil" }
    SkipDoNotPlot = false,
};
var plan = SheetSets.PreviewRenumber(rule, null);   // null = this drawing's set; or the .dst path
return new { plan.InScope, plan.Changed, plan.Warnings, plan.Token, plan.Table };
```

Show the user `Table` (old → new, changed sheets only) and every warning, and ask them to approve.

## Step 2: apply (civil3d_execute, after the user approves)

```csharp
var rule = new RenumberRule { /* exactly the rule from the preview */ };
return SheetSets.ApplyRenumber(rule, "TOKEN_FROM_PREVIEW", null);
```

## Usage Notes
- `ApplyRenumber` is blocked in civil3d_query. It recomputes the plan and refuses (changing nothing) unless the
  token matches the preview, so the user gets exactly what they saw. If it refuses, preview again.
- Tokens: `{n}` the sequence number (`{n:00}` pads to 2 digits), `{subset}` the sheet's subset name, `{code}` the
  subset name's first word ("C" from "C - Civil"), `{number}` / `{title}` the sheet's current values. `{{` and `}}`
  are literal braces.
- Sheets are numbered in sheet set order. To change the order, the user reorders sheets in the Sheet Set Manager.
- It refuses when the `.dst` is read-only (a cloud-connected set Desktop Connector hasn't given this machine) or
  locked by someone else. Tell the user why; don't try to work around it.
- Result `Saved` false: the edits may only be in memory. Tell the user to check the Sheet Set Manager before closing it.
- Sheet number and title fields in drawings update when each drawing's fields are updated (UPDATEFIELD or REGEN).

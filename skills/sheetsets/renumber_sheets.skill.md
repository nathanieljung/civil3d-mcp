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
- It refuses when the `.dst` is read-only or locked by someone else. Tell the user why; don't try to work around it.
- Result `Saved` false: the edits may only be in memory. Tell the user to check the Sheet Set Manager before closing it.

- To change one or a few named sheets, use `set_sheets` (`PreviewSheetEdits`/`ApplySheetEdits`), not a rule over
  a whole subset.

## Shared cloud sets (experimental, Civil 3D 2027)

A shared cloud-connected set (`CloudBased` true, `ReadOnly` true) open in the Sheet Set Manager is edited in the
Sheet Set Manager's copy, which saves to the cloud by itself, as after its Rename and Renumber dialog. The preview
warning says so. Before applying:

1. Tell the user it's experimental and that the API can't confirm the cloud save; suggest a small change first.
2. Start a watch in a query: `SheetSets.Watch(null)`.
3. Apply in civil3d_execute as above. It refuses while the set is locked (an unsaved edit in the Sheet Set Manager on
   this machine, remote changes arriving, a reload); ask the user to close its dialogs and click off the set, wait a
   few seconds and try again (preview again if the token no longer matches).
4. Read `SheetSets.WatchEvents()` after a few seconds and again later. Report `MODIFIED_BY_USER`, the lock going
   back to unlocked (`state changed, no event`) and any `diff`. Then ask the user to check the Sheet Set Manager,
   and a second user if possible. Report what happened faithfully, including no save.

Tested 2026-12-21 on Civil 3D 2027: the lock was released (the cloud save) within a second, a second user saw the
change, title fields updated, and later cloud refreshes kept it. But the Sheet Set Manager palette on this machine
kept showing the old values: tell the user. Closing and reopening the set should show the new ones (not confirmed).
`SheetSets.RefreshPalette()` (civil3d_execute; event 14 by default, or 21 or 28) is an experiment to redraw it:
ask the user whether the palette changed after each try.

Later than Civil 3D 2027, `ApplyRenumber` refuses: tell the user it was tested on 2027 only, and pass
`allowUntestedVersion: true` (the 4th argument) only after they agree to try it.
- Sheet number and title fields in drawings update when each drawing's fields are updated (UPDATEFIELD or REGEN).

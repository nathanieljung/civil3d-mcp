---
name: renumber_sheets
category: sheetsets
description: Renumber sheets (or rebuild titles) in a sheet set from a rule, including shifting numbers to make room for an inserted sheet, with a preview table the user approves first
requires_write: true
parameters:
  - name: number
    type: string
    required: false
    description: New number pattern, e.g. "{n}", "C-{n:00}", "{code}{n:000}", "{number+1}"; null keeps numbers
  - name: title
    type: string
    required: false
    description: New title pattern, e.g. "{code}-{n} {title}", "{title+1}"; null keeps titles
  - name: subsets
    type: string[]
    required: false
    description: Only these subsets (name or path, nested subsets included); leave out for all sheets
---

## Step 1: preview (civil3d_query)

```csharp
var rule = new RenumberRule
{
    Number = "{n}",            // tokens: {n} {n:000} {subset} {code} {number} {title} {number+1} {title-1}; null = keep numbers
    Title = null,              // null = keep titles
    Start = 1, Step = 1,
    RestartPerSubset = false,  // true: {n} starts again in each subset
    Subsets = null,            // e.g. new[] { "C - Civil" }
    FromSheet = null,          // start at this sheet (id, layout or number); sheets before it are left alone
    ExcludeSheets = null,      // e.g. new[] { "G-002" }: sheets left alone (id, layout or number)
    SkipUnnumbered = false,    // true: sheets with no number are left alone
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

## Inserting a sheet (make room, then number it)

To import the layout and shift the numbers in one step, use `sheet_structure` (`SheetSetChange.InsertSheet`): the set
never sits half-renumbered. The steps below are for a sheet the user already added in the Sheet Set Manager.

Each previewed and applied in turn (preview the next one only after the previous apply, since its token depends on
the set, including its order):

1. **Numbers (the usual step):** `Number = "{number+1}", FromSheet = "<the sheet after the new one>"` (add
   `SkipUnnumbered = true` if some sheets have no number).
2. **The new sheet itself:** `set_sheets` with its number (and title).
3. **Titles: only if the user wants it.** Don't shift titles by default. Look at the titles after the new sheet: if
   they carry a sequence too (e.g. "C1.04", "C1.05" in a discipline), offer to shift them, and do it only if the user
   agrees: `Number = null, Title = "{title+1}", FromSheet = "<same>", Subsets = new[] { "<the discipline's subset>" }`.
   Most sets keep titles as names ("GRADING PLAN"), which must not change.

Removing a sheet is the same with `-1`.

`{title±k}` shifts the **last** number in each title, which may not be the sequence ("PLAN STA 10+00" would become
"10+01"). The preview warns about titles shaped differently from the rest; go through the table with the user and
leave such sheets out (`ExcludeSheets`, or a narrower `Subsets`). On a shared cloud set an apply reaches everyone
within seconds, so check before approving.

## Usage Notes
- `ApplyRenumber` is blocked in civil3d_query. It recomputes the plan and refuses (changing nothing) unless the
  token matches the preview, so the user gets exactly what they saw. If it refuses, preview again.
- Tokens: `{n}` the sequence number (`{n:00}` pads to 2 digits), `{subset}` the sheet's subset name, `{code}` the
  subset name's first word ("C" from "C - Civil"), `{number}` / `{title}` the sheet's current values.
  `{number+1}` / `{title-1}` shift the value's **last** whole number, keeping its padding ("C1.04" → "C1.05",
  "C-099" → "C-100"); a value with no number is left as it was and the preview warns. `{{` and `}}` are literal braces.
- One rule has one scope for both number and title; for different scopes use two rules, one after the other.
- Sheets are numbered in sheet set order. To change the order, see `sheet_structure` (`SheetSetOp.Move`), or the
  user reorders sheets in the Sheet Set Manager. The token covers the order: after a move, preview again.
- Duplicate warnings say whether the rule causes the duplicate ("would be on") or the set already has it ("already on").
- It refuses when the `.dst` is read-only or locked by someone else. Tell the user why; don't try to work around it.
- Result `Saved` false: the edits may only be in memory. Tell the user to check the Sheet Set Manager before closing it.
- To change one or a few named sheets, use `set_sheets` (`PreviewSheetEdits`/`ApplySheetEdits`).
- Sheet number and title fields in drawings update when each drawing's fields are updated (UPDATEFIELD or REGEN).

## Shared cloud sets (Civil 3D 2027)

A shared cloud-connected set (`CloudBased` true, `ReadOnly` true) open in the Sheet Set Manager is edited in the
Sheet Set Manager's copy, which saves to the cloud by itself, as after its Rename and Renumber dialog. Tested
2026-12-21 on Civil 3D 2027: saved within about 2 s (252 edits in one apply too), other users saw the changes,
fields updated, and cloud refreshes kept them. The apply then refreshes the Sheet Set Manager palette itself (its
notes say "palette refreshed").

1. Start a watch in a query: `SheetSets.Watch(null)`.
2. Apply in civil3d_execute as above. It refuses while the set is locked (an unsaved edit in the Sheet Set Manager on
   this machine, remote changes arriving, a reload); ask the user to close its dialogs and click off the set, wait a
   few seconds and try again (preview again if the token no longer matches).
3. Confirm the save with `SheetSets.State().Lock == "unlocked"` a few seconds later, in its own small query (not
   with `Read()` with details right after an apply: one such query froze Civil 3D for a while). `WatchEvents()`
   shows the same as "state changed, no event". If it isn't unlocked within a minute, tell the user the cloud save may
   not have worked.

If the palette still shows old values, `SheetSets.RefreshPalette()` (civil3d_execute) redraws it.

Later than Civil 3D 2027, the apply refuses: tell the user it was tested on 2027 only, and pass
`allowUntestedVersion: true` (the 4th argument) only after they agree to try it.

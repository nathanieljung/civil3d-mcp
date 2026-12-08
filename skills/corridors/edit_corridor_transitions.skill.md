---
name: edit_corridor_transitions
category: corridors
description: Add, modify, clip-to-region, or delete corridor transitions (single transition or whole set) on a corridor baseline
requires_write: true
parameters:
  - name: corridorName
    type: string
    required: true
    description: Corridor name
  - name: alignmentName
    type: string
    required: true
    description: Alignment of the baseline that owns the transitions
  - name: setName
    type: string
    required: true
    description: Transition set name (from list_corridor_transitions)
  - name: operation
    type: string
    required: true
    description: add | modify | clip-to-region | delete-transition | delete-set
  - name: index
    type: number
    required: false
    description: Transition index within the set (modify, clip-to-region, delete-transition)
  - name: parameterName
    type: string
    required: false
    description: Subassembly parameter for 'add' (e.g. OutsideSlope)
  - name: stations
    type: string
    required: false
    description: Start/end station and value for add/modify
---

## Code Template

```csharp
// ---- CONFIG ----
string CORRIDOR  = "CORRIDOR_NAME";
string ALIGNMENT = "BASELINE_ALIGNMENT_NAME";
string SET_NAME  = "TRANSITION_SET_NAME";
string OPERATION = "add";        // add | modify | clip-to-region | delete-transition | delete-set
int    INDEX     = -1;           // modify / clip-to-region / delete-transition
string PARAMETER = "OutsideSlope";              // add only
double START_STA = 0, END_STA = 0;              // add / modify (use exact stations, see notes)
double START_VAL = 0, END_VAL = 0;              // add / modify
var    TYPE      = CorridorTransitionType.Linear;
bool   REBUILD   = false;        // true = corridor.Rebuild() after the edit (can take minutes)

Corridor corr = null; Baseline bl = null;
foreach (ObjectId cid in CivilDoc.CorridorCollection)
{ var c = (Corridor)Transaction.GetObject(cid, OpenMode.ForRead); if (c.Name == CORRIDOR) corr = c; }
if (corr == null) return new { error = "Corridor not found: " + CORRIDOR };
corr.UpgradeOpen();   // open the corridor for write BEFORE taking the baseline
foreach (Baseline b in corr.Baselines)
    if (((Alignment)Transaction.GetObject(b.AlignmentId, OpenMode.ForRead)).Name == ALIGNMENT) bl = b;
if (bl == null) return new { error = "Baseline not found for alignment " + ALIGNMENT };

var sets = bl.getTransitions();
var set = sets.FirstOrDefault(s => s.Name == SET_NAME);
if (set == null) return new { error = "Set not found", available = sets.Select(s => s.Name).ToList() };

string Dump(CorridorTransitionSet s)
{
    var l = new List<string>();
    for (int i = 0; i < s.TransitionCount; i++)
    {
        var t = s.GetTransitionAt(i);
        l.Add(i + ": " + t.StartStation.ToString("0.000") + "-" + t.EndStation.ToString("0.000") + " (" + t.StartValue + " -> " + t.EndValue + ") " + t.TransitionType);
    }
    return string.Join(" | ", l);
}
string before = Dump(set);
var regions = bl.BaselineRegions.Cast<BaselineRegion>().ToList();

switch (OPERATION)
{
    case "add":
    {
        var t = set.AddTransition(PARAMETER);       // appended at the end of the set
        t.StartStation = START_STA; t.EndStation = END_STA;
        t.StartValue = START_VAL; t.EndValue = END_VAL; t.TransitionType = TYPE;
        break;
    }
    case "modify":
    {
        var t = set.GetTransitionAt(INDEX);
        t.StartStation = START_STA; t.EndStation = END_STA;
        t.StartValue = START_VAL; t.EndValue = END_VAL; t.TransitionType = TYPE;
        break;
    }
    case "clip-to-region":
    {
        // Clip to the region the transition starts in, using the EXACT region stations.
        // The value at the new boundary is interpolated so built geometry inside the region is unchanged.
        var t = set.GetTransitionAt(INDEX);
        double s0 = t.StartStation, e0 = t.EndStation;
        double sv = Convert.ToDouble(t.StartValue), ev = Convert.ToDouble(t.EndValue);
        var reg = regions.FirstOrDefault(r => s0 >= r.StartStation - 1e-6 && s0 < r.EndStation)
               ?? regions.FirstOrDefault(r => e0 > r.StartStation && e0 <= r.EndStation + 1e-6);
        if (reg == null) return new { error = "Transition does not overlap any region - delete it instead" };
        double ns = Math.Max(s0, reg.StartStation), ne = Math.Min(e0, reg.EndStation);
        double V(double st) => Math.Round(sv + (ev - sv) * (st - s0) / (e0 - s0), 4);
        if (ne < e0) { t.EndStation = ne; t.EndValue = V(ne); }
        if (ns > s0) { t.StartStation = ns; t.StartValue = V(ns); }
        break;
    }
    case "delete-transition":
    {
        // No Remove API: rebuild the set without the transition and swap it into the list.
        if (set.TransitionCount == 1) { sets = sets.Where(s => s.Name != SET_NAME).ToList(); break; }
        var keep = Enumerable.Range(0, set.TransitionCount).Where(i => i != INDEX).Select(i => set.GetTransitionAt(i)).ToList();
        var t0 = keep[0];
        var reg = regions.FirstOrDefault(r => t0.StartStation >= r.StartStation - 0.01 && t0.StartStation <= r.EndStation) ?? regions[0];
        var ns = t0.HasSide
            ? new CorridorTransitionSet(set.Name, reg, set.SubassemblyName, set.NameType, t0.Side)
            : new CorridorTransitionSet(set.Name, reg, set.SubassemblyName, set.NameType);
        ns.Comment = set.Comment; ns.StationLocked = set.StationLocked;
        foreach (var src in keep)
        {
            var nt = ns.AddTransition(src.ParameterName);
            nt.StartStation = src.StartStation; nt.EndStation = src.EndStation;
            nt.StartValue = src.StartValue; nt.EndValue = src.EndValue; nt.TransitionType = src.TransitionType;
        }
        sets = sets.Select(s => s.Name == SET_NAME ? ns : s).ToList();
        break;
    }
    case "delete-set":
        sets = sets.Where(s => s.Name != SET_NAME).ToList();
        break;
    default:
        return new { error = "Unknown operation " + OPERATION };
}

bl.SetTransitions(sets);   // writes ALL sets for the baseline back; pass the complete list
if (REBUILD) corr.Rebuild();
var after = bl.getTransitions().FirstOrDefault(s => s.Name == SET_NAME);
return new { Operation = OPERATION, Before = before, After = after == null ? "(set removed)" : Dump(after), CorridorOutOfDate = corr.IsOutOfDate };
```

## Usage Notes
- **Write pattern:** open the Corridor `ForWrite` (`UpgradeOpen`), take the Baseline from it, `getTransitions()`, edit the wrapper objects, then `SetTransitions(fullList)`. Edits to the wrappers don't persist until `SetTransitions` is called. Always pass every set: a set left out of the list is deleted.
- **No delete method exists.** A whole set is deleted by leaving it out of the list passed to `SetTransitions`. A single transition is deleted by building a new `CorridorTransitionSet(name, region, subassemblyName, nameType[, side])`, re-adding the transitions you keep, and swapping it into the list. Both methods were verified in a rolled-back test on 1st Ave NW.
- **"Station is out of range of the transition set"** comes from a station past the region limit, often because of rounding (10098.14 vs. the true 10098.135474). Read `BaselineRegion.StartStation`/`EndStation` and use them as-is.
- **Gaps revert to the assembly default.** If a parameter should hold a value between two transitions, add a constant transition (start value = end value) across the gap. This was the 6th Ave 517+73.88 – 518+60.83 broken-back fix.
- **Rebuild time:** `SetTransitions` and `Rebuild()` on a large corridor can take several minutes, and Civil 3D may spend several more updating the drawing after the script returns. That's fine: there's no fixed time limit while Civil 3D is working, and the result reports how long the script and the update took. Only if a call fails as "still running" (past `CIVIL3D_RUN_TIMEOUT`, 30 min by default) or "stopped responding" is the outcome unknown: **re-query before retrying**, since the edit usually committed anyway.
- `TransitionType` values: Linear, BayTaper, CubicIn, CubicOut, ParabolicIn, ParabolicOut, ReverseParabolic. The `clip-to-region` interpolation is exact for Linear only.
- Test against a local copy. A data-shortcut reference corridor can't be edited.

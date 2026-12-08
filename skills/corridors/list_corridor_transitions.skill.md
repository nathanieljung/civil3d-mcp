---
name: list_corridor_transitions
category: corridors
description: List corridor transition sets and transitions (parameter, side, stations, values, type) for every corridor baseline, with region limits
requires_write: false
parameters:
  - name: corridorName
    type: string
    required: false
    description: Corridor to report ("" = all corridors)
  - name: onlyChanging
    type: boolean
    required: false
    description: true = omit transitions whose start and end values are equal
---

## Code Template

```csharp
// ---- CONFIG ----
string CORRIDOR = "";        // "" = all corridors
bool ONLY_CHANGING = false;  // true = omit transitions with equal start/end values

double D(object o) { try { return Convert.ToDouble(o); } catch { return double.NaN; } }
var outp = new List<object>();
int total = 0, omitted = 0;
foreach (ObjectId cid in CivilDoc.CorridorCollection)
{
    var c = (Corridor)Transaction.GetObject(cid, OpenMode.ForRead);
    if (CORRIDOR != "" && c.Name != CORRIDOR) continue;
    foreach (Baseline b in c.Baselines)
    {
        string align = ((Alignment)Transaction.GetObject(b.AlignmentId, OpenMode.ForRead)).Name;
        var regions = b.BaselineRegions.Cast<BaselineRegion>().Select(r => new {
            r.Name, Start = Math.Round(r.StartStation, 3), End = Math.Round(r.EndStation, 3),
            Assembly = ((Assembly)Transaction.GetObject(r.AssemblyId, OpenMode.ForRead)).Name }).ToList();
        var sets = new List<object>();
        foreach (var s in b.getTransitions())
        {
            var tr = new List<object>();
            for (int i = 0; i < s.TransitionCount; i++)
            {
                var t = s.GetTransitionAt(i); total++;
                if (ONLY_CHANGING && Math.Abs(D(t.StartValue) - D(t.EndValue)) < 1e-9) { omitted++; continue; }
                tr.Add(new {
                    Index = i, t.ParameterName, Side = t.HasSide ? t.Side.ToString() : "-",
                    Start = Math.Round(t.StartStation, 3), End = Math.Round(t.EndStation, 3),
                    StartValue = D(t.StartValue), EndValue = D(t.EndValue), Type = t.TransitionType.ToString() });
            }
            if (tr.Count > 0)
                sets.Add(new { s.Name, s.SubassemblyName, NameType = s.NameType.ToString(), s.StationLocked, s.Comment, Transitions = tr });
        }
        outp.Add(new { Corridor = c.Name, Baseline = b.Name, Alignment = align, Regions = regions, TransitionSets = sets });
    }
}
return new { TotalTransitions = total, Omitted = omitted, Baselines = outp };
```

## Usage Notes
- Read-only. Transitions live on the **Baseline**, not the Corridor: `Baseline.getTransitions()` (lower-case g) returns `List<CorridorTransitionSet>`.
- A set targets one subassembly by **name** (`NameType = SubassemblyName`, e.g. `Lane_LT`) or every subassembly of a **class** (`NameType = ClassName`, e.g. `Subassembly.Dynamic_B_CnG`). Class sets hit every matching instance on that side, including duplicates in the same assembly.
- `Index` is the position within the set and is what the edit skill uses. Transitions are not guaranteed to be sorted by station (an added transition is appended at the end).
- `StartValue`/`EndValue` are `object`; convert with `Convert.ToDouble`. Integer-like parameters (BlvdType, DriveCurbCut) are flags/enumerations, not dimensions.
- Output on a large drawing can exceed 50 KB; set `CORRIDOR` or `ONLY_CHANGING` to narrow it.
- For a flat file, `Baseline.ExportTransitions(csvPath)` writes the Civil 3D CSV format, but it **rounds values to 3 decimals** (0.0625 becomes 0.062). Don't use it for an exact round-trip.

---
name: audit_corridor_transitions
category: corridors
description: Audit corridor transitions for station-range errors - overshooting region limits, orphans (subassembly not built), real overlaps on the same subassembly/parameter/side, and gaps where a held value falls back to the assembly default
requires_write: false
parameters:
  - name: corridorName
    type: string
    required: false
    description: Corridor to audit ("" = all corridors)
---

## Code Template

```csharp
// ---- CONFIG ----
string CORRIDOR = "";   // "" = all corridors
double TOL = 0.01;      // station tolerance (ft)

double D(object o) { try { return Convert.ToDouble(o); } catch { return double.NaN; } }
var issues = new List<object>();
foreach (ObjectId cid in CivilDoc.CorridorCollection)
{
    var c = (Corridor)Transaction.GetObject(cid, OpenMode.ForRead);
    if (CORRIDOR != "" && c.Name != CORRIDOR) continue;
    foreach (Baseline b in c.Baselines)
    {
        // regions with the subassemblies their assembly contains (name, class, side, parameter defaults)
        var regs = new List<(string name, double s, double e, List<(string name, string cls, string side, Dictionary<string, double> defs)> subs)>();
        foreach (BaselineRegion r in b.BaselineRegions)
        {
            var subs = new List<(string, string, string, Dictionary<string, double>)>();
            var asm = (Assembly)Transaction.GetObject(r.AssemblyId, OpenMode.ForRead);
            foreach (AssemblyGroup g in asm.Groups)
                foreach (ObjectId sid in g.GetSubassemblyIds())
                {
                    var sa = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(sid, OpenMode.ForRead);
                    string cls = ""; try { cls = sa.GeometryGenerator.MacroOrClassName; } catch {}
                    var defs = new Dictionary<string, double>();
                    try { foreach (var p in sa.ParamsDouble) defs[p.Key] = p.Value; } catch {}   // some subassemblies throw here
                    string side = "-"; try { side = sa.Side.ToString(); } catch {}
                    subs.Add((sa.Name, cls, side, defs));
                }
            regs.Add((r.Name, r.StartStation, r.EndStation, subs));
        }
        var items = new List<(string set, int idx, string sub, bool byClass, string param, string side, double s, double e, double sv, double ev)>();
        foreach (var set in b.getTransitions())
            for (int i = 0; i < set.TransitionCount; i++)
            {
                var t = set.GetTransitionAt(i);
                items.Add((set.Name, i, set.SubassemblyName, set.NameType == CorridorTransitionNameType.ClassName, t.ParameterName,
                           t.HasSide ? t.Side.ToString() : "-", t.StartStation, t.EndStation, D(t.StartValue), D(t.EndValue)));
            }
        bool Hits((string set, int idx, string sub, bool byClass, string param, string side, double s, double e, double sv, double ev) it,
                  (string name, string cls, string side, Dictionary<string, double> defs) sub)
            => (it.byClass ? sub.cls == it.sub : sub.name == it.sub) && (it.side == "-" || sub.side == it.side);
        string Label((string set, int idx, string sub, bool byClass, string param, string side, double s, double e, double sv, double ev) it)
            => it.set + "[" + it.idx + "] " + it.s.ToString("0.00") + "-" + it.e.ToString("0.00") + " (" + it.sv + "->" + it.ev + ")";

        foreach (var it in items)
        {
            // 1. region coverage: merge adjacent applicable regions; the transition must sit inside one merged block
            var app = regs.Where(r => r.subs.Any(sb => Hits(it, sb))).OrderBy(r => r.s).ToList();
            var blocks = new List<(double s, double e, List<string> names)>();
            foreach (var r in app)
                if (blocks.Count > 0 && r.s - blocks[blocks.Count - 1].e <= TOL) { var bk = blocks[blocks.Count - 1]; bk.e = Math.Max(bk.e, r.e); bk.names.Add(r.name); blocks[blocks.Count - 1] = bk; }
                else blocks.Add((r.s, r.e, new List<string> { r.name }));
            var touching = blocks.Where(bk => it.e > bk.s + TOL && it.s < bk.e - TOL).ToList();
            if (touching.Count == 0)
                issues.Add(new { Issue = "Orphan", Corridor = c.Name, Baseline = b.Name, Transition = Label(it), it.param, it.side,
                                 Note = "No region along this range builds the target subassembly - transition has no effect" });
            else if (!blocks.Any(bk => it.s >= bk.s - TOL && it.e <= bk.e + TOL))
            {
                var home = touching.OrderByDescending(bk => Math.Min(it.e, bk.e) - Math.Max(it.s, bk.s)).First();
                issues.Add(new { Issue = "OutsideRegion", Corridor = c.Name, Baseline = b.Name, Transition = Label(it), it.param, it.side,
                                 Regions = string.Join(" + ", home.names), RegionLimits = home.s.ToString("0.000") + "-" + home.e.ToString("0.000"),
                                 OverStart = Math.Round(Math.Max(0, home.s - it.s), 2), OverEnd = Math.Round(Math.Max(0, it.e - home.e), 2),
                                 Fix = "edit_corridor_transitions clip-to-region (index " + it.idx + ")" });
            }
        }
        // 2. overlaps: same parameter + side and at least one subassembly instance targeted by both
        for (int i = 0; i < items.Count; i++)
            for (int j = i + 1; j < items.Count; j++)
            {
                var a = items[i]; var d = items[j];
                if (a.param != d.param || a.side != d.side) continue;
                double os = Math.Max(a.s, d.s), oe = Math.Min(a.e, d.e);
                if (oe - os <= TOL) continue;
                var shared = regs.Where(r => oe > r.s && os < r.e).SelectMany(r => r.subs).Where(sb => Hits(a, sb) && Hits(d, sb)).Select(sb => sb.name).Distinct().ToList();
                if (shared.Count == 0) continue;   // e.g. Walk_RT vs Bikeway_RT_Curb: different instances, not a conflict
                bool sameValues = Math.Abs(a.sv - d.sv) < 1e-6 && Math.Abs(a.ev - d.ev) < 1e-6 && Math.Abs(a.s - d.s) < TOL && Math.Abs(a.e - d.e) < TOL;
                issues.Add(new { Issue = sameValues ? "Overlap (duplicate)" : "Overlap", Corridor = c.Name, Baseline = b.Name, A = Label(a), B = Label(d),
                                 a.param, a.side, OverlapStations = os.ToString("0.00") + "-" + oe.ToString("0.00"), Subassemblies = shared });
            }
        // 3. gaps inside a set where the value is clearly meant to hold (prev end value == next start value)
        foreach (var grp in items.GroupBy(x => x.set))
        {
            var seq = grp.OrderBy(x => x.s).ToList();
            for (int k = 1; k < seq.Count; k++)
            {
                var p = seq[k - 1]; var n = seq[k];
                if (n.s - p.e <= TOL || Math.Abs(p.ev - n.sv) > 1e-6) continue;
                bool covered = items.Any(o => o.param == p.param && o.side == p.side && o.s <= p.e + TOL && o.e >= n.s - TOL && !(o.set == p.set && (o.idx == p.idx || o.idx == n.idx)));
                if (covered) continue;
                var defs = regs.Where(r => n.s > r.s && p.e < r.e).SelectMany(r => r.subs).Where(sb => Hits(p, sb))
                               .Select(sb => sb.defs.TryGetValue(p.param, out var v) ? v : double.NaN).Where(v => !double.IsNaN(v)).Distinct().ToList();
                bool harmless = defs.Count > 0 && defs.All(v => Math.Abs(v - p.ev) < 1e-6);
                issues.Add(new { Issue = harmless ? "Gap (default matches - harmless)" : "Gap", Corridor = c.Name, Baseline = b.Name, Set = p.set, p.param, p.side,
                                 GapStations = p.e.ToString("0.00") + "-" + n.s.ToString("0.00"), HeldValue = p.ev,
                                 AssemblyDefault = defs.Count > 0 ? string.Join(",", defs) : "unknown",
                                 Fix = harmless ? "none needed" : "edit_corridor_transitions add (constant " + p.ev + ")" });
            }
        }
    }
}
return new { IssueCount = issues.Count, Issues = issues };
```

## Usage Notes
- Read-only. It reports problems for review. Apply fixes with `edit_corridor_transitions`.
- **OutsideRegion:** a transition is valid when it spans several regions that sit end to end and all build the target subassembly. It's flagged only when it runs past a block of such regions (into a gap between regions, or into a region whose assembly lacks the subassembly).
- **Orphan:** the target subassembly isn't in any region along the transition's range, usually left over from an assembly swap. Delete these.
- **Overlap:** two transitions only conflict when they share the parameter, the side, **and** a target subassembly instance. Class-name sets (`Subassembly.Dynamic_B_CnG`) target every instance of that class on the side, so two class sets on the same parameter always collide. Name sets for different subassemblies of the same class (Walk_RT / Bikeway_RT_Curb) don't. Which overlapping set Civil 3D applies is undocumented, so treat every overlap as a bug.
- **Gap:** a stretch inside one set where the previous transition's end value equals the next one's start value, but nothing covers it. Across the gap the parameter falls back to the assembly's default value. `AssemblyDefault` shows that default, and when it already equals the held value the gap is harmless.
- `ParamsDouble` keys usually match transition parameter names (OutsideSlope), but some subassemblies also expose display names (Outside Slope). A missing key reports `unknown`.

---
name: annotate_corridor_transitions
category: corridors
description: Draw 2D annotation for every corridor transition whose value changes - a bounding polyline that follows the affected subassembly link section-by-section, begin/end value labels, and filled slope-direction arrows, on C-ANNO-TRAN-<class>-<parameter> layers
requires_write: true
parameters:
  - name: textHeight
    type: number
    required: false
    description: Label text height in drawing units (default 1.0)
  - name: layerPrefix
    type: string
    required: false
    description: Layer prefix (default C-ANNO-TRAN-); everything on these layers is erased and redrawn
---

## Code Template

```csharp
// ---- CONFIG ----
const string PFX = "C-ANNO-TRAN-";   // layers: PFX + <subassembly class> + "-" + <parameter>; ALL entities on PFX* layers are erased first
const double H = 1.0;                 // label text height (ft)
const double GAP = 0.5;               // clear gap between box edge and label (must exceed HEADW/2)
const double HEAD = 2.5, HEADW = 0.8; // arrowhead length / base width (ft)
const double SHAFT = 2.5;             // max arrow shaft length (ft)
const double DENS = 5.0;              // max spacing of box vertices along the alignment (ft), for curves
string CORRIDOR = "";                 // "" = all corridors

var lt = (LayerTable)Transaction.GetObject(Database.LayerTableId, OpenMode.ForRead);
var ms = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);

// 1. erase previous annotation (makes the skill safely re-runnable)
int erased = 0;
foreach (ObjectId id in ms)
{
    var ent = (Autodesk.AutoCAD.DatabaseServices.Entity)Transaction.GetObject(id, OpenMode.ForRead);
    if (ent.Layer.StartsWith(PFX, StringComparison.OrdinalIgnoreCase)) { ent.UpgradeOpen(); ent.Erase(); erased++; }
}

short[] palette = { 1, 2, 3, 4, 5, 6, 30, 40, 140, 200, 210, 150, 90, 20, 170, 240, 60, 110 };
var layers = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
foreach (ObjectId lid in lt) { var l = (LayerTableRecord)Transaction.GetObject(lid, OpenMode.ForRead); if (l.Name.StartsWith(PFX, StringComparison.OrdinalIgnoreCase)) layers[l.Name] = lid; }
var layerCounts = new Dictionary<string, int>();
string Clean(string name) { foreach (var ch in "<>/\\\":;?*|,=`") name = name.Replace(ch, '_'); return name; }
ObjectId Layer(string name)
{
    if (layers.TryGetValue(name, out var id)) return id;
    if (!lt.IsWriteEnabled) lt.UpgradeOpen();
    var rec = new LayerTableRecord { Name = name, Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, palette[layers.Count % palette.Length]) };
    id = lt.Add(rec); Transaction.AddNewlyCreatedDBObject(rec, true); layers[name] = id; return id;
}
void Add(Autodesk.AutoCAD.DatabaseServices.Entity ent, string layerName)
{
    layerName = Clean(layerName);
    ent.LayerId = Layer(layerName); ms.AppendEntity(ent); Transaction.AddNewlyCreatedDBObject(ent, true);
    layerCounts[layerName] = layerCounts.TryGetValue(layerName, out var n) ? n + 1 : 1;
}
string Kind(string p) => p.IndexOf("Slope", StringComparison.OrdinalIgnoreCase) >= 0 ? "Slope"
    : p.IndexOf("Height", StringComparison.OrdinalIgnoreCase) >= 0 ? "Height"
    : p.IndexOf("Width", StringComparison.OrdinalIgnoreCase) >= 0 ? "Width"
    : p.IndexOf("Depth", StringComparison.OrdinalIgnoreCase) >= 0 ? "Length" : "Other";
// label formats: slope = |%| to 0.01 (+ arrow); height = inches to 0.1; width/depth = feet to 0.01; flags = plain number
string Fmt(string kind, double v) => kind == "Slope" ? (Math.Abs(v) * 100).ToString("0.00") + "%"
    : kind == "Height" ? (v * 12).ToString("0.0") + "\""
    : (kind == "Width" || kind == "Length") ? v.ToString("0.00") + "'" : v.ToString("0.##");
double D(object o) { try { return Convert.ToDouble(o); } catch { return double.NaN; } }

var report = new List<object>(); var skipped = new List<object>();
int boxes = 0, labels = 0, arrows = 0, omitted = 0, varying = 0;
foreach (ObjectId cid in CivilDoc.CorridorCollection)
{
    var c = (Corridor)Transaction.GetObject(cid, OpenMode.ForRead);
    if (CORRIDOR != "" && c.Name != CORRIDOR) continue;
    foreach (Baseline b in c.Baselines)
    {
        var al = (Alignment)Transaction.GetObject(b.AlignmentId, OpenMode.ForRead);
        Point2d P(double st, double off) { double x = 0, y = 0; st = Math.Max(al.StartingStation, Math.Min(al.EndingStation, st)); al.PointLocation(st, off, ref x, ref y); return new Point2d(x, y); }
        // every corridor section on this baseline: (station, applied assembly)
        var samples = new List<(double st, AppliedAssembly aa)>();
        foreach (BaselineRegion r in b.BaselineRegions)
            foreach (AppliedAssembly aa in r.AppliedAssemblies)
            {
                double st = double.NaN;
                foreach (AppliedSubassembly asa in aa.GetAppliedSubassemblies())
                {
                    foreach (CalculatedLink lk in asa.Links) { var p = lk.CalculatedPoints.Cast<CalculatedPoint>().FirstOrDefault(); if (p != null) { st = p.StationOffsetElevationToBaseline.X; break; } }
                    if (!double.IsNaN(st)) break;
                }
                if (!double.IsNaN(st)) samples.Add((st, aa));
            }
        samples = samples.OrderBy(x => x.st).ToList();
        foreach (var set in b.getTransitions())
            for (int ti = 0; ti < set.TransitionCount; ti++)
            {
                var t = set.GetTransitionAt(ti);
                double sv = D(t.StartValue), ev = D(t.EndValue), s = t.StartStation, e = t.EndStation;
                if (Math.Abs(sv - ev) < 1e-9) { omitted++; continue; }
                string kind = Kind(t.ParameterName);
                double win = Math.Min(2.0, (e - s) / 2);
                // instances of the target subassembly in one section, keyed "name#n"
                Dictionary<string, (string cls, List<(string codes, List<(double o, double z)> pts)> links)> Get(AppliedAssembly aa)
                {
                    var dict = new Dictionary<string, (string, List<(string, List<(double, double)>)>)>();
                    var ord = new Dictionary<string, int>();
                    foreach (AppliedSubassembly asa in aa.GetAppliedSubassemblies())
                    {
                        var sa = (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(asa.SubassemblyId, OpenMode.ForRead);
                        string cls = ""; try { cls = sa.GeometryGenerator.MacroOrClassName; } catch {}
                        bool ok = set.NameType == CorridorTransitionNameType.ClassName ? cls == set.SubassemblyName : sa.Name == set.SubassemblyName;
                        if (ok && t.HasSide && sa.Side != t.Side) ok = false;
                        if (!ok) continue;
                        ord[sa.Name] = ord.TryGetValue(sa.Name, out var n) ? n + 1 : 1;
                        var links = new List<(string, List<(double, double)>)>();
                        foreach (CalculatedLink lk in asa.Links)
                            links.Add((string.Join("|", lk.CorridorCodes), lk.CalculatedPoints.Cast<CalculatedPoint>().Select(p => (p.StationOffsetElevationToBaseline.Y, p.StationOffsetElevationToBaseline.Z)).ToList()));
                        if (links.Sum(l => l.Item2.Count) == 0) continue;
                        dict[sa.Name + "#" + ord[sa.Name]] = (cls, links);
                    }
                    return dict;
                }
                (double st, Dictionary<string, (string cls, List<(string codes, List<(double o, double z)> pts)> links)> d) Near(double target, double lo, double hi)
                {
                    foreach (var smp in samples.Where(x => x.st >= lo - 0.01 && x.st <= hi + 0.01).OrderBy(x => Math.Abs(x.st - target)))
                    { var d = Get(smp.aa); if (d.Count > 0) return (smp.st, d); }
                    return (double.NaN, null);
                }
                var (stS, atS) = Near(s, s, s + win);
                var (stE, atE) = Near(e, e - win, e);
                if (atS == null || atE == null) { skipped.Add(new { Corridor = c.Name, Set = set.Name, ti, t.ParameterName, S = Math.Round(s, 2), E = Math.Round(e, 2), Reason = "subassembly not built at the " + (atS == null ? "start" : "end") }); continue; }
                double Val(double st) => sv + (ev - sv) * (st - s) / (e - s);
                // does a link's geometry equal the parameter value? slope = outward cross slope, width = horizontal length, height = vertical rise
                bool M(List<(double o, double z)> pts, double v)
                {
                    if (pts.Count < 2) return false;
                    var a = pts[0]; var bb = pts[pts.Count - 1];
                    double dx = Math.Abs(bb.o - a.o), dz = bb.z - a.z;
                    if (kind == "Slope") { if (dx < 0.05) return false; var pin = Math.Abs(a.o) <= Math.Abs(bb.o) ? a : bb; var pout = Math.Abs(a.o) <= Math.Abs(bb.o) ? bb : a; return Math.Abs((pout.z - pin.z) / dx - v) < 0.0015; }
                    if (kind == "Width") return Math.Abs(dx - v) < 0.02;
                    if (kind == "Height") return Math.Abs(Math.Abs(dz) - v) < 0.01;
                    return false;
                }
                // link signature = (codes, nth occurrence of those codes): robust when link counts change between sections
                (string codes, int k) Sig(List<(string codes, List<(double o, double z)> pts)> L, int i) => (L[i].codes, Enumerable.Range(0, i).Count(q => L[q].codes == L[i].codes));
                int Find(List<(string codes, List<(double o, double z)> pts)> L, (string codes, int k) sg) { int n = -1; for (int i = 0; i < L.Count; i++) if (L[i].codes == sg.codes && ++n == sg.k) return i; return -1; }

                foreach (var key in atS.Keys.Intersect(atE.Keys))
                {
                    var ls = atS[key].links; var le = atE[key].links; string cls = atS[key].cls;
                    var sigs = new List<(string codes, int k)>(); string method = "full-subassembly";
                    if (kind != "Other" && kind != "Length")
                    {
                        // prefer Top-coded links; try the opposite sign (Walk, Lane_LT store slopes reversed)
                        var attempts = kind == "Slope" ? new List<(bool top, double sign)> { (true, 1), (true, -1), (false, 1), (false, -1) } : new List<(bool top, double sign)> { (true, 1), (false, 1) };
                        foreach (var at in attempts)
                        {
                            var found = new List<int>();
                            for (int i = 0; i < ls.Count; i++)
                            {
                                if (at.top && !ls[i].codes.Contains("Top")) continue;
                                if (!M(ls[i].pts, at.sign * Val(stS))) continue;
                                int j = Find(le, Sig(ls, i));
                                if (j >= 0 && M(le[j].pts, at.sign * Val(stE))) found.Add(i);
                            }
                            if (found.Count > 0)
                            {
                                // Inside*/Outside* parameters: keep the link nearest/farthest from the baseline
                                if (found.Count > 1 && (t.ParameterName.Contains("Inside") || t.ParameterName.Contains("Outside")))
                                {
                                    double Mid(int i) => ls[i].pts.Average(p => Math.Abs(p.o));
                                    double m0 = Mid(t.ParameterName.Contains("Inside") ? found.OrderBy(Mid).First() : found.OrderBy(Mid).Last());
                                    found = found.Where(i => Math.Abs(Mid(i) - m0) < 0.1).ToList();
                                }
                                sigs = found.Select(i => Sig(ls, i)).ToList();
                                method = "matched" + (at.top ? "-top" : "") + (at.sign < 0 ? "-flipped" : "");
                                break;
                            }
                        }
                    }
                    (double lo, double hi)? Span(List<(string codes, List<(double o, double z)> pts)> L)
                    {
                        var offs = new List<double>();
                        if (sigs.Count > 0) { foreach (var sg in sigs) { int i = Find(L, sg); if (i >= 0) offs.AddRange(L[i].pts.Select(p => p.o)); } }
                        else offs.AddRange(L.SelectMany(l => l.pts.Select(p => p.o)));
                        if (offs.Count == 0) return null;
                        double lo = offs.Min(), hi = offs.Max();
                        if (hi - lo < 0.02) { lo -= 0.05; hi += 0.05; }
                        return (lo, hi);
                    }
                    // edge profile: begin, every corridor section inside the range, end
                    var prof = new List<(double st, double lo, double hi)>();
                    var sp0 = Span(ls); var sp1 = Span(le);
                    if (sp0 == null || sp1 == null) { skipped.Add(new { Corridor = c.Name, Set = set.Name, ti, Instance = key, Reason = "linked geometry not found at an end" }); continue; }
                    prof.Add((s, sp0.Value.lo, sp0.Value.hi));
                    double last = s;
                    foreach (var smp in samples.Where(x => x.st > s + 0.01 && x.st < e - 0.01))
                    {
                        if (smp.st - last < 0.01) continue;
                        var d = Get(smp.aa); if (!d.ContainsKey(key)) continue;
                        var sp = Span(d[key].links); if (sp == null) continue;
                        prof.Add((smp.st, sp.Value.lo, sp.Value.hi)); last = smp.st;
                    }
                    prof.Add((e, sp1.Value.lo, sp1.Value.hi));
                    var dense = new List<(double st, double lo, double hi)> { prof[0] };
                    for (int k = 1; k < prof.Count; k++)
                    {
                        var a0 = prof[k - 1]; var a1 = prof[k];
                        int n = Math.Max(1, (int)Math.Ceiling((a1.st - a0.st) / DENS));
                        for (int q = 1; q <= n; q++) { double f = (double)q / n; dense.Add((a0.st + (a1.st - a0.st) * f, a0.lo + (a1.lo - a0.lo) * f, a0.hi + (a1.hi - a0.hi) * f)); }
                    }
                    if (prof.Max(x => x.lo) - prof.Min(x => x.lo) > 0.05 || prof.Max(x => x.hi) - prof.Min(x => x.hi) > 0.05) varying++;
                    string layer = PFX + cls.Replace("Subassembly.", "") + "-" + t.ParameterName;
                    var pl = new Polyline(); int vi = 0;
                    foreach (var x in dense) pl.AddVertexAt(vi++, P(x.st, x.lo), 0, 0, 0);
                    for (int k = dense.Count - 1; k >= 0; k--) pl.AddVertexAt(vi++, P(dense[k].st, dense[k].hi), 0, 0, 0);
                    pl.Closed = true; pl.Elevation = 0;
                    Add(pl, layer); boxes++;

                    foreach (var end in new[] { (st: s, v: sv, sign: -1.0, links: ls, lo: sp0.Value.lo, hi: sp0.Value.hi), (st: e, v: ev, sign: 1.0, links: le, lo: sp1.Value.lo, hi: sp1.Value.hi) })
                    {
                        var a = P(end.st, end.lo); var bpt = P(end.st, end.hi);
                        var mid = new Point2d((a.X + bpt.X) / 2, (a.Y + bpt.Y) / 2);
                        double om = (end.lo + end.hi) / 2;
                        double ds = end.st + 0.5 <= al.EndingStation ? 0.5 : -0.5;
                        var tan = ((P(end.st + ds, om) - P(end.st, om)) * Math.Sign(ds)).GetNormal();
                        var across = tan.GetPerpendicularVector();
                        var rd = across.X > 1e-9 || (Math.Abs(across.X) <= 1e-9 && across.Y > 0) ? across : across.Negate();  // read SW -> NE
                        var loc = mid + tan * (end.sign * (GAP + H / 2));                                                    // just outside the box
                        Add(new MText { Contents = Fmt(kind, end.v), TextHeight = H, Attachment = AttachmentPoint.MiddleCenter, Location = new Point3d(loc.X, loc.Y, 0), Rotation = Math.Atan2(rd.Y, rd.X) }, layer); labels++;

                        if (kind == "Slope" && Math.Abs(end.v) > 1e-6)
                        {
                            // arrow points downhill: from built link geometry when matched, else sign convention (negative = falls away from baseline)
                            bool towardLo; int li = sigs.Count > 0 ? Find(end.links, sigs[0]) : -1;
                            if (li >= 0)
                            {
                                var lp = end.links[li].pts; var p0 = lp[0]; var p1 = lp[lp.Count - 1];
                                var low = p0.z <= p1.z ? p0 : p1; var high = p0.z <= p1.z ? p1 : p0;
                                towardLo = low.o < high.o;
                            }
                            else { bool outIsLo = Math.Abs(end.lo) > Math.Abs(end.hi); towardLo = end.v < 0 ? outIsLo : !outIsLo; }
                            var tip = towardLo ? a : bpt; var other = towardLo ? bpt : a;
                            var dir = tip - other; double w = dir.Length; dir = w > 1e-6 ? dir.GetNormal() : across;
                            double shaft = Math.Max(1.0, Math.Min(SHAFT, w - HEAD));
                            var headBase = tip - dir * HEAD; var tail = headBase - dir * shaft;
                            var ar = new Polyline();   // filled head = tapered polyline width
                            ar.AddVertexAt(0, tail, 0, 0, 0); ar.AddVertexAt(1, headBase, 0, HEADW, 0); ar.AddVertexAt(2, tip, 0, 0, 0);
                            ar.Elevation = 0; Add(ar, layer); arrows++;
                        }
                    }
                    report.Add(new { Corridor = c.Name, Set = set.Name, ti, Param = t.ParameterName, Instance = key, Sta = Math.Round(s, 2) + "-" + Math.Round(e, 2), Method = method, Sections = prof.Count,
                        Begin = Math.Round(sp0.Value.lo, 2) + ".." + Math.Round(sp0.Value.hi, 2), End = Math.Round(sp1.Value.lo, 2) + ".." + Math.Round(sp1.Value.hi, 2) });
                }
            }
    }
}
return new { Erased = erased, OmittedEqual = omitted, Boxes = boxes, BoxesWithVaryingEdges = varying, Labels = labels, Arrows = arrows, Layers = layerCounts, Skipped = skipped, Items = report };
```

## Usage Notes
- **Re-runnable:** it erases everything on `PFX*` layers first, then redraws. Don't put other work on those layers.
- **Layers:** one per subassembly *class* + parameter (`C-ANNO-TRAN-Walk-Walk_Slope`), so every instance and every transition set for the same parameter shares a layer.
- **Box width = the link the parameter drives.** The API doesn't expose how a parameter maps to links, so it's inferred from built geometry. At the begin and end sections it finds links whose outward cross slope, horizontal length or vertical rise equals the parameter value at both ends. Top-coded links are preferred, and the opposite sign is tried because some subassemblies (Walk, Lane on the left) store slopes reversed. `Inside*`/`Outside*` parameters keep the link nearest or farthest from the baseline. Box edges then follow that link through **every** corridor section, so the box tracks widening and shifting links.
- **Fallback = whole subassembly width** for flag or type parameters (DriveCurbCut, BlvdType), thickness parameters (`*Depth`), and slopes that match no link. Check the `Method` column: `full-subassembly` slope arrows use the sign convention, not geometry.
- **Not drawn:** transitions whose subassembly isn't built at the begin or end station (orphans, see `audit_corridor_transitions`).
- **Output is large:** about 100 items is ~60 KB of JSON. Use `CORRIDOR` to work on one corridor at a time if needed.
- All entities are 2D at elevation 0. MText is MiddleCenter, rotated perpendicular to the alignment and reading SW→NE.

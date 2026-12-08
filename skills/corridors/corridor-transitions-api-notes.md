# Civil 3D 2025 Corridor Transitions: API Notes & Workflow

Field notes from working through corridor transitions on 00325 6th Ave (Dec 2026) using the civil3d-mcp bridge. Everything below was verified against the live drawing unless it is marked *untested*.

## Skill templates (civil3d-mcp)

Located in `C:\dev\civil3d-mcp\skills\corridors\`. Claude finds them with `civil3d_skills` (`list`, category `corridors`).

| Skill | Mode | What it does |
|---|---|---|
| `list_corridor_transitions` | read | Every set and transition per baseline, plus region limits. Can filter to transitions whose value changes. |
| `audit_corridor_transitions` | read | Flags OutsideRegion, Orphan, Overlap (only real conflicts on a shared instance), and Gap (a held value falling back to the assembly default, with the default value shown). |
| `edit_corridor_transitions` | write | add / modify / clip-to-region / delete-transition / delete-set |
| `annotate_corridor_transitions` | write | Boxes that follow the affected link section by section, begin/end value labels, and slope arrows on `C-ANNO-TRAN-<class>-<parameter>` layers. Re-runnable. |

Typical session: **audit → review → edit → re-audit → annotate.** Run edits against a local copy of the drawing, not the ACC-synced file.

## Object model

```
Corridor
 └─ Baseline                       (one per baseline alignment)
     ├─ BaselineRegions            (StartStation/EndStation, AssemblyId)
     │   └─ AppliedAssemblies → GetAppliedSubassemblies() → Links → CalculatedPoints
     └─ getTransitions()           → List<CorridorTransitionSet>      (lower-case "g")
         SetTransitions(IEnumerable<CorridorTransitionSet>)
         ExportTransitions(csv) / ImportTransitions(csv)
CorridorTransitionSet
   Name, Comment, StationLocked, SubassemblyName, NameType (SubassemblyName | ClassName), TransitionCount
   GetTransitionAt(i), AddTransition(), AddTransition(parameterName)
   ctor (name, BaselineRegion, subassemblyName, nameType[, SubassemblySideType])
   ctor (name, BaselineRegion, ObjectId subassemblyId, nameType)
CorridorTransition
   ParameterName, Side/HasSide, StartStation, EndStation, StartValue, EndValue (object), TransitionType
   CorridorTransitionType: Linear, BayTaper, CubicIn, CubicOut, ParabolicIn, ParabolicOut, ReverseParabolic
```

Transitions are **not** on the Corridor or BaselineRegion classes. Searching those types finds nothing; they hang off `Baseline`.

## Read / write pattern

1. Open the corridor and call `UpgradeOpen()` **before** taking the Baseline from it.
2. `var sets = baseline.getTransitions();`, then edit the wrapper objects.
3. `baseline.SetTransitions(sets)` with **the full list**. A set left out of the list is deleted.
4. `corridor.Rebuild()` is optional. `SetTransitions` sometimes rebuilds on its own, and sometimes only flags the corridor out of date.

## Deleting

There is no `Remove` method on sets or transitions.
- **Delete a set:** call `SetTransitions` with a list that leaves it out.
- **Delete one transition:** create `new CorridorTransitionSet(name, region, subassemblyName, nameType, side)`, call `AddTransition(param)` for each transition you keep and copy its stations, values and type, then swap the new set into the list and call `SetTransitions`.

Both were verified in a rolled-back test on 1st Ave NW.

**CSV round-trip:** `ExportTransitions` writes `Version 1.0` plus a header row (Transition Set Name, Comment, Subassembly, Subassembly Name Type, Lock, Parameter, Start Station, Start Value, End Station, End Value, Transition Type, Side). Continuation rows leave the set columns blank. It **rounds values to 3 decimals** (0.0625 → 0.062), so it's not safe for an exact round-trip. `ImportTransitions` is *untested*.

## Gotchas

| Symptom | Cause / fix |
|---|---|
| `Station is out of range of the transition set` | The station is past the region limit, usually from rounding (10098.14 vs. 10098.135474). Use the exact `BaselineRegion.StartStation`/`EndStation`. |
| Long corridor rebuilds | Rebuilds took more than 2 minutes on 6th Ave South, which used to hit a fixed 2-minute timeout even though the change went through. There's no fixed limit any more: the server waits as long as Civil 3D reports progress, including the time it spends updating the drawing after the script, up to `CIVIL3D_RUN_TIMEOUT` (30 min). If a call does fail as "still running" or "stopped responding", re-query before retrying. |
| `'Subassembly' is a namespace but is used like a type` | Use `Autodesk.Civil.DatabaseServices.Subassembly`. |
| `'Entity' is an ambiguous reference` | Use `Autodesk.AutoCAD.DatabaseServices.Entity` (Civil also defines `Entity`). |
| `AppliedAssembly` has no `Station` | Read it from any link point: `CalculatedPoint.StationOffsetElevationToBaseline.X` (Y = offset, Z = elevation). |
| `Operation is not valid due to the current state of the object` | Some subassemblies throw on `Side` or `ParamsDouble`. Wrap those reads in try/catch. |
| Slope sign doesn't match the geometry | Walk, Bikeway and Lane (LT) subassemblies store slopes with the opposite sign from "outward rise". Compare the absolute value, or try both signs. |
| Parameter "doesn't work" over a stretch | There's a gap between transitions, and the assembly default applies there. Fill it with a constant transition. `audit_corridor_transitions` finds these and compares against `ParamsDouble`. |

## Name sets vs. class sets

- `NameType = SubassemblyName`: targets one named subassembly (`Lane_LT`) on the transition's side.
- `NameType = ClassName`: targets **every** instance of the class (`Subassembly.Dynamic_B_CnG`) on that side, including two instances in the same assembly.
- Two transitions conflict only when they share parameter, side **and** a target instance. `Walk_RT`, `Bikeway_RT_Curb` and `Bikeway_RT_Median_Monolithic` are all `Subassembly.Walk` but are separate instances, so their name sets don't conflict. Which of two conflicting sets wins is undocumented.

## Mapping a parameter to its link (no API for this)

The API doesn't say which link a parameter drives, so it's inferred from the built corridor. Sample the subassembly at the transition's begin and end sections and keep the links whose geometry equals the parameter value at **both** ends:
- slope: outward cross slope, (z_out − z_in) / |Δoffset|
- width: horizontal length
- height: |Δz|

Prefer `Top`-coded links. For `Inside*`/`Outside*` parameters, keep the link nearest or farthest from the baseline. To follow the link through intermediate sections, identify it by **(corridor codes, nth occurrence of those codes)** rather than link index, which survives sections with a different number of links. Flag and type parameters (DriveCurbCut, BlvdType) and thicknesses (`*Depth`) have no single link, so they fall back to the full subassembly width.

## Dry runs

`civil3d_query` runs in a transaction that is never committed, so any write code can be run there first. `SetTransitions`, `AddTransition` and set rebuilds all roll back cleanly; this was verified.

## Turning a template into a custom command

The templates are C# script bodies using the bridge's globals (`Document`, `CivilDoc`, `Database`, `Transaction`, `Editor`). To compile one into a NETLOAD command:

```csharp
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

public class TransitionCommands
{
    [CommandMethod("TDTRANSAUDIT")]
    public void Audit()
    {
        Document Document = AcApp.DocumentManager.MdiActiveDocument;
        Database Database = Document.Database;
        Editor Editor = Document.Editor;
        CivilDocument CivilDoc = CivilDocument.GetCivilDocument(Database);
        using (Document.LockDocument())
        using (Transaction Transaction = Database.TransactionManager.StartTransaction())
        {
            // paste the template body here; replace the final `return new {...}` with
            // Editor.WriteMessage(...) output (or System.Text.Json serialize to a CSV/JSON file)
            Transaction.Commit();   // read-only templates: Abort() instead
        }
    }
}
```

Replace the `// ---- CONFIG ----` values with `Editor.GetString` / `GetDouble` prompts. Script-level local functions (`Kind`, `Fmt`, `Get`, `Span`…) become private methods, or stay as local functions inside the command method. Reference the same five DLLs as the MCP plugin (accoremgd, acdbmgd, acmgd, AecBaseMgd, AeccDbMgd), target `net8.0-windows`, and give the command a company prefix.

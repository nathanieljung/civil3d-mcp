using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using App = Autodesk.AutoCAD.ApplicationServices.Application;
using Civil = Autodesk.Civil.DatabaseServices;
using Exception = System.Exception;

namespace Civil3DMcpPlugin;

/// <summary>
/// "Pick in drawing" for civil3d_ask's pick questions: the user selects one object in the active drawing,
/// optionally limited to a kind (<see cref="AskQuestions.PickTypes"/>). Runs on the UI thread from the
/// question panel; returns the answer text ("Alignment \"Main St CL\" (handle 2A3F)") or null when cancelled.
/// </summary>
internal static class DrawingPicker
{
  private static readonly Dictionary<string, Type[]> Classes = new(StringComparer.OrdinalIgnoreCase)
  {
    ["Alignment"] = new[] { typeof(Civil.Alignment) },
    ["Profile"] = new[] { typeof(Civil.Profile) },
    ["Surface"] = new[] { typeof(Civil.Surface) },
    ["FeatureLine"] = new[] { typeof(Civil.FeatureLine) },
    ["Corridor"] = new[] { typeof(Civil.Corridor) },
    ["CogoPoint"] = new[] { typeof(Civil.CogoPoint) },
    ["Parcel"] = new[] { typeof(Civil.Parcel) },
    ["Pipe"] = new[] { typeof(Civil.Pipe) },
    ["Structure"] = new[] { typeof(Civil.Structure) },
    ["Polyline"] = new[] { typeof(Polyline), typeof(Polyline2d), typeof(Polyline3d) },
    ["Line"] = new[] { typeof(Line) },
    ["BlockReference"] = new[] { typeof(BlockReference) },
    ["Text"] = new[] { typeof(DBText), typeof(MText) },
  };

  /// <summary>Ask the user to pick; the answer text, or null (cancelled, no drawing). <paramref name="problem"/> says why not.</summary>
  public static string? Pick(AskQuestion question, out string? problem)
  {
    problem = null;
    var doc = App.DocumentManager.MdiActiveDocument;
    if (doc == null) { problem = "No drawing is open."; return null; }
    try
    {
      var kind = question.ObjectType;
      var options = new PromptEntityOptions($"\nPick {(kind.Length > 0 ? Article(kind) + " " + Readable(kind) : "an object")} for Claude: ");
      if (kind.Length > 0 && Classes.TryGetValue(kind, out var types))
      {
        options.SetRejectMessage($"\nThat isn't {Article(kind)} {Readable(kind)}.");
        foreach (var allowed in types) options.AddAllowedClass(allowed, exactMatch: false);
      }
      options.AllowNone = false;

      // The palette has the focus: give it to the drawing so the pick can happen there
      Autodesk.AutoCAD.Internal.Utils.SetFocusToDwgView();
      var result = doc.Editor.GetEntity(options);
      if (result.Status != PromptStatus.OK) { problem = "Pick cancelled."; return null; }

      using var _ = doc.LockDocument();
      using var tr = doc.Database.TransactionManager.StartOpenCloseTransaction();
      var entity = (Entity)tr.GetObject(result.ObjectId, OpenMode.ForRead);
      var type = entity.GetType().Name;   // "Alignment", "TinSurface", "Polyline"
      var name = entity.GetType().GetProperty("Name")?.GetValue(entity) as string;
      var handle = entity.Handle.ToString();
      return name is { Length: > 0 }
        ? $"{type} \"{name}\" (handle {handle}, layer {entity.Layer})"
        : $"{type} (handle {handle}, layer {entity.Layer})";
    }
    catch (Exception ex)
    {
      problem = "The pick failed: " + ex.Message;
      return null;
    }
  }

  /// <summary>
  /// A station range picked in three clicks: the alignment (in plan) or the profile view (a profile line
  /// inside a view selects that view), then the start point and the end point. On an alignment a point
  /// may be off the line: its station is taken square to the alignment. In a profile view it's the
  /// station under the point. Returns both stations (in the order picked) and the alignment's name, or
  /// nulls with <paramref name="problem"/>.
  /// </summary>
  public static (double? Start, double? End, string? Alignment) PickStationRange(out string? problem)
  {
    problem = null;
    var doc = App.DocumentManager.MdiActiveDocument;
    if (doc == null) { problem = "No drawing is open."; return (null, null, null); }
    var ed = doc.Editor;
    try
    {
      // 1. The alignment or the profile view
      var options = new PromptEntityOptions("\nPick the alignment (in plan) or the profile view for the station range: ");
      options.SetRejectMessage("\nPick an alignment, or a profile view.");
      options.AddAllowedClass(typeof(Civil.Alignment), exactMatch: false);
      options.AddAllowedClass(typeof(Civil.ProfileView), exactMatch: false);
      options.AddAllowedClass(typeof(Civil.Profile), exactMatch: false);
      options.AllowNone = false;
      Autodesk.AutoCAD.Internal.Utils.SetFocusToDwgView();
      var picked = ed.GetEntity(options);
      if (picked.Status != PromptStatus.OK) { problem = "Pick cancelled."; return (null, null, null); }

      ObjectId alignmentId = ObjectId.Null, viewId = ObjectId.Null;
      string alignmentName;
      using (doc.LockDocument())
      using (var tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
      {
        var obj = tr.GetObject(picked.ObjectId, OpenMode.ForRead);
        if (obj is Civil.Alignment a) alignmentId = a.ObjectId;
        else if (obj is Civil.ProfileView v) viewId = v.ObjectId;
        else if (obj is Civil.Profile profile)
        {
          // A profile line: the profile view it was picked in
          var point = picked.PickedPoint.TransformBy(ed.CurrentUserCoordinateSystem);
          var owner = (Civil.Alignment)tr.GetObject(profile.AlignmentId, OpenMode.ForRead);
          foreach (ObjectId id in owner.GetProfileViewIds())
          {
            var box = ((Civil.ProfileView)tr.GetObject(id, OpenMode.ForRead)).GeometricExtents;
            if (point.X >= box.MinPoint.X && point.X <= box.MaxPoint.X && point.Y >= box.MinPoint.Y && point.Y <= box.MaxPoint.Y) { viewId = id; break; }
          }
          if (viewId.IsNull) { problem = "That profile isn't shown in a profile view there. Pick the profile view."; return (null, null, null); }
        }
        var alignment = (Civil.Alignment)tr.GetObject(
          alignmentId.IsNull ? ((Civil.ProfileView)tr.GetObject(viewId, OpenMode.ForRead)).AlignmentId : alignmentId, OpenMode.ForRead);
        alignmentName = alignment.Name;
      }
      string where = viewId.IsNull ? $"along {alignmentName} (it can be off the alignment)" : "in the profile view";

      // 2 and 3. The start point, then the end point (with a rubber band from the start)
      var first = ed.GetPoint(new PromptPointOptions($"\nPick the start point {where}: "));
      if (first.Status != PromptStatus.OK) { problem = "Pick cancelled."; return (null, null, null); }
      var second = ed.GetPoint(new PromptPointOptions($"\nPick the end point {where}: ") { UseBasePoint = true, BasePoint = first.Value, UseDashedLine = true });
      if (second.Status != PromptStatus.OK) { problem = "Pick cancelled."; return (null, null, null); }
      var ucs = ed.CurrentUserCoordinateSystem;
      var p1 = first.Value.TransformBy(ucs);
      var p2 = second.Value.TransformBy(ucs);

      using (doc.LockDocument())
      using (var tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
      {
        double? Station(Autodesk.AutoCAD.Geometry.Point3d p, string which, out string? why)
        {
          why = null;
          double station = 0, other = 0;
          if (viewId.IsNull)
          {
            var alignment = (Civil.Alignment)tr.GetObject(alignmentId, OpenMode.ForRead);
            try { alignment.StationOffset(p.X, p.Y, ref station, ref other); return station; }
            catch { why = $"The {which} point is beyond the ends of alignment {alignment.Name}."; return null; }
          }
          var view = (Civil.ProfileView)tr.GetObject(viewId, OpenMode.ForRead);
          if (view.FindStationAndElevationAtXY(p.X, p.Y, ref station, ref other)) return station;
          why = $"The {which} point is outside the profile view's station range.";
          return null;
        }
        var s1 = Station(p1, "start", out var why1);
        if (s1 == null) { problem = why1; return (null, null, null); }
        var s2 = Station(p2, "end", out var why2);
        if (s2 == null) { problem = why2; return (null, null, null); }
        return (s1, s2, alignmentName);
      }
    }
    catch (Exception ex)
    {
      problem = "The pick failed: " + ex.Message;
      return (null, null, null);
    }
  }

  private static string Readable(string kind) => kind switch
  {
    "FeatureLine" => "feature line",
    "CogoPoint" => "COGO point",
    "BlockReference" => "block",
    _ => kind.ToLowerInvariant(),
  };

  private static string Article(string kind) => "aeiouAEIOU".Contains(Readable(kind)[0]) ? "an" : "a";
}

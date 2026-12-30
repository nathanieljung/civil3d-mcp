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
  /// One station picked in the drawing: on an alignment in plan (the station at the picked point), or in a
  /// profile view or on a profile shown in one (the station under the picked point). Returns the station and
  /// the alignment's name, or null with <paramref name="problem"/>.
  /// </summary>
  public static (double? Station, string? Alignment) PickStation(string prompt, out string? problem)
  {
    problem = null;
    var doc = App.DocumentManager.MdiActiveDocument;
    if (doc == null) { problem = "No drawing is open."; return (null, null); }
    try
    {
      var options = new PromptEntityOptions($"\n{prompt}: ");
      options.SetRejectMessage("\nPick an alignment in plan, or a profile view.");
      options.AddAllowedClass(typeof(Civil.Alignment), exactMatch: false);
      options.AddAllowedClass(typeof(Civil.ProfileView), exactMatch: false);
      options.AddAllowedClass(typeof(Civil.Profile), exactMatch: false);
      options.AllowNone = false;

      Autodesk.AutoCAD.Internal.Utils.SetFocusToDwgView();
      var ed = doc.Editor;
      var result = ed.GetEntity(options);
      if (result.Status != PromptStatus.OK) { problem = "Pick cancelled."; return (null, null); }
      // The picked point is in the current UCS
      var point = result.PickedPoint.TransformBy(ed.CurrentUserCoordinateSystem);

      using var _ = doc.LockDocument();
      using var tr = doc.Database.TransactionManager.StartOpenCloseTransaction();
      var picked = tr.GetObject(result.ObjectId, OpenMode.ForRead);

      if (picked is Civil.Alignment alignment)
      {
        double station = 0, offset = 0;
        try { alignment.StationOffset(point.X, point.Y, ref station, ref offset); }
        catch { problem = $"That point is beyond the ends of alignment {alignment.Name}."; return (null, null); }
        return (station, alignment.Name);
      }

      // A profile view, or a profile line in one: find the view under the point
      Civil.ProfileView? view = picked as Civil.ProfileView;
      if (view == null && picked is Civil.Profile profile)
      {
        var owner = (Civil.Alignment)tr.GetObject(profile.AlignmentId, OpenMode.ForRead);
        foreach (ObjectId id in owner.GetProfileViewIds())
        {
          var candidate = (Civil.ProfileView)tr.GetObject(id, OpenMode.ForRead);
          var box = candidate.GeometricExtents;
          if (point.X >= box.MinPoint.X && point.X <= box.MaxPoint.X && point.Y >= box.MinPoint.Y && point.Y <= box.MaxPoint.Y) { view = candidate; break; }
        }
        if (view == null) { problem = "That profile isn't in a profile view at that point. Pick inside a profile view."; return (null, null); }
      }
      if (view != null)
      {
        double station = 0, elevation = 0;
        if (!view.FindStationAndElevationAtXY(point.X, point.Y, ref station, ref elevation))
        {
          problem = "That point is outside the profile view's station range.";
          return (null, null);
        }
        var viewAlignment = (Civil.Alignment)tr.GetObject(view.AlignmentId, OpenMode.ForRead);
        return (station, viewAlignment.Name);
      }
      problem = "Pick an alignment in plan, or a profile view.";
      return (null, null);
    }
    catch (Exception ex)
    {
      problem = "The pick failed: " + ex.Message;
      return (null, null);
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

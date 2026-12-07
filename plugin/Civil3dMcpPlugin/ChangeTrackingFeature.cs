using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using App = Autodesk.AutoCAD.ApplicationServices.Application;
using AcEntity = Autodesk.AutoCAD.DatabaseServices.Entity;
using Turn = Civil3DMcpPlugin.ConversationLog.Turn;
using ToolStep = Civil3DMcpPlugin.ConversationLog.ToolStep;

namespace Civil3DMcpPlugin;

/// <summary>
/// "What changed": records the objects each change step created, modified or erased.
/// The step viewer lists them under the result and can zoom to them; a finished turn
/// gets a summary line ("Changed the drawing: 3 created, 1 modified") and a
/// "Show changes" link.
///
/// Writes are watched through CivilExecution.WriteStarting/WriteFinished: the
/// database events only record ids while the code runs, and details (type, name,
/// layer) are read once the transaction is committed.
/// </summary>
internal sealed class ChangeTrackingFeature : IPaletteFeature
{
  private const string TrackerKey = "changeTracking.tracker";

  /// <summary>Most objects listed per step; the rest are only counted.</summary>
  private const int MaxListed = 500;

  private static ClaudePaletteControl? _palette;
  private static bool _hooked;

  /// <summary>What each palette step changed (weak, so steps of a cleared log can go).</summary>
  private static readonly ConditionalWeakTable<ToolStep, StepChanges> Changes = new();

  public int Order => 300;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    if (_hooked) return;
    _hooked = true;

    CivilExecution.WriteStarting += OnWriteStarting;
    CivilExecution.WriteFinished += OnWriteFinished;
    palette.Conversation.TurnEnded += OnTurnEnded;
    StepViewer.ResultExtras.Add(DescribeStep);
    StepViewer.Created += AddViewerButton;
  }

  // ---- Data --------------------------------------------------------------

  private enum ChangeKind { Created, Modified, Erased }

  private sealed record ChangedObject(ObjectId Id, ChangeKind Kind, string Handle, string Type, string? Name, string? Layer, bool IsEntity);

  /// <summary>The objects one write changed, in the drawing it changed.</summary>
  private sealed class ChangeSet
  {
    public required Document Document;
    public readonly List<ChangedObject> Objects = new();
    public readonly Dictionary<ChangeKind, int> Counts = new() { [ChangeKind.Created] = 0, [ChangeKind.Modified] = 0, [ChangeKind.Erased] = 0 };

    public int Total => Counts.Values.Sum();

    /// <summary>Created or modified entities that can be zoomed to and selected.</summary>
    public IEnumerable<ObjectId> Visible =>
      Objects.Where(o => o.IsEntity && o.Kind != ChangeKind.Erased).Select(o => o.Id);
  }

  private sealed class StepChanges
  {
    public ChangeSet? Original;   // the write Claude's step made
    public ChangeSet? Rerun;      // the latest re-run from the step viewer
  }

  /// <summary>Ids seen by the database events during one write, netted out as they come in.</summary>
  private sealed class Tracker
  {
    public required Database Database;
    public readonly Dictionary<ObjectId, ChangeKind> Seen = new();
    public ObjectEventHandler? Appended, Modified;
    public ObjectErasedEventHandler? Erased;
  }

  // ---- Watching writes ---------------------------------------------------

  private static void OnWriteStarting(WriteOperation operation)
  {
    if (_palette == null || operation.Code == null) return;

    var tracker = new Tracker { Database = operation.Document.Database };
    tracker.Appended = (_, e) => Record(tracker, e.DBObject, ChangeKind.Created);
    tracker.Modified = (_, e) => Record(tracker, e.DBObject, ChangeKind.Modified);
    tracker.Erased = (_, e) => Record(tracker, e.DBObject, e.Erased ? ChangeKind.Erased : ChangeKind.Modified);
    tracker.Database.ObjectAppended += tracker.Appended;
    tracker.Database.ObjectModified += tracker.Modified;
    tracker.Database.ObjectErased += tracker.Erased;
    operation.Data[TrackerKey] = tracker;
  }

  private static void Record(Tracker tracker, DBObject obj, ChangeKind kind)
  {
    try
    {
      if (IsNoise(obj, kind)) return;
      var id = obj.ObjectId;
      if (id.IsNull) return;

      if (!tracker.Seen.TryGetValue(id, out var previous))
      {
        tracker.Seen[id] = kind;
        return;
      }

      // Net out: created then erased is nothing; created then modified stays created;
      // erased then unerased is just modified
      switch (previous, kind)
      {
        case (ChangeKind.Created, ChangeKind.Erased):
          tracker.Seen.Remove(id);
          break;
        case (ChangeKind.Created, _):
          break;
        case (_, ChangeKind.Erased):
          tracker.Seen[id] = ChangeKind.Erased;
          break;
        case (ChangeKind.Erased, _):
          tracker.Seen[id] = ChangeKind.Modified;
          break;
      }
    }
    catch
    {
      // Never let bookkeeping disturb the user's change
    }
  }

  /// <summary>
  /// Objects that change as a side effect: owners updated because something was added
  /// to them (block table records, dictionaries, symbol tables) and internal storage.
  /// </summary>
  private static bool IsNoise(DBObject obj, ChangeKind kind) => obj switch
  {
    DBDictionary or Xrecord or SymbolTable => true,
    BlockTableRecord => kind != ChangeKind.Created,
    _ => false,
  };

  private static void OnWriteFinished(WriteOperation operation)
  {
    if (!operation.Data.TryGetValue(TrackerKey, out var value) || value is not Tracker tracker) return;

    // Always stop listening, even when the code failed
    try
    {
      tracker.Database.ObjectAppended -= tracker.Appended;
      tracker.Database.ObjectModified -= tracker.Modified;
      tracker.Database.ObjectErased -= tracker.Erased;
    }
    catch { }

    if (!operation.Committed || tracker.Seen.Count == 0 || operation.Code == null) return;

    try
    {
      var set = Resolve(operation.Document, tracker);
      if (set.Total > 0) Attribute(operation.Code, set);
    }
    catch (Exception ex)
    {
      System.Diagnostics.Debug.WriteLine($"[C3D-MCP] change tracking failed: {ex.Message}");
    }
  }

  /// <summary>Read type, name and layer of the changed objects (after the commit).</summary>
  private static ChangeSet Resolve(Document doc, Tracker tracker)
  {
    var set = new ChangeSet { Document = doc };
    foreach (var kind in tracker.Seen.Values) set.Counts[kind]++;

    using var docLock = doc.LockDocument();
    using var tr = doc.Database.TransactionManager.StartTransaction();

    // Created first, then modified, then erased, so the list reads in order of interest
    foreach (var (id, kind) in tracker.Seen.OrderBy(p => p.Value).Take(MaxListed))
    {
      string type = Safe(() => id.ObjectClass.DxfName) ?? "object";
      string? name = null, layer = null;
      bool isEntity = false;
      try
      {
        var obj = tr.GetObject(id, OpenMode.ForRead, openErased: true);
        type = ReadableType(obj, id) ?? type;
        name = ReadName(obj);
        if (obj is AcEntity entity)
        {
          layer = Safe(() => entity.Layer);
          isEntity = !obj.IsErased && IsInLayout(tr, entity);
        }
      }
      catch
      {
        // Listed with what the id alone tells
      }
      set.Objects.Add(new ChangedObject(id, kind, id.Handle.ToString(), type, name, layer, isEntity));
    }

    tr.Commit();
    return set;
  }

  /// <summary>True when the entity is in model space or a paper space, not inside a block definition.</summary>
  private static bool IsInLayout(Transaction tr, AcEntity entity)
  {
    try
    {
      return tr.GetObject(entity.OwnerId, OpenMode.ForRead) is BlockTableRecord owner && owner.IsLayout;
    }
    catch
    {
      return false;
    }
  }

  /// <summary>Class name of the managed wrapper (Alignment, CogoPoint, Line…), else the DXF name.</summary>
  private static string? ReadableType(DBObject obj, ObjectId id)
  {
    var name = obj.GetType().Name;
    if (name.StartsWith("Imp", StringComparison.Ordinal) || name is "DBObject" or "Entity" or "Curve")
    {
      return Safe(() => id.ObjectClass.DxfName) ?? Safe(() => id.ObjectClass.Name);
    }
    return name;
  }

  /// <summary>Name, for objects that have one (Civil objects, layers, blocks, styles).</summary>
  private static string? ReadName(DBObject obj)
  {
    if (obj is SymbolTableRecord record) return Safe(() => record.Name);
    try
    {
      var property = obj.GetType().GetProperty("Name", typeof(string));
      return property?.GetValue(obj) as string is { Length: > 0 } name ? name : null;
    }
    catch
    {
      return null;
    }
  }

  private static string? Safe(Func<string?> read)
  {
    try { return read(); } catch { return null; }
  }

  /// <summary>
  /// File the changes under the step that made them: the live turn's first change step
  /// with this code that has none yet, else (a step viewer re-run) the latest step with this code.
  /// </summary>
  private static void Attribute(string code, ChangeSet set)
  {
    var log = _palette?.Conversation;
    if (log == null) return;

    bool Matches(ToolStep s) => s.ShortName == "civil3d_execute" && s.Code == code;

    var live = log.LiveTurn?.ToolSteps
      .FirstOrDefault(s => Matches(s) && s.Approved != false && !(Changes.TryGetValue(s, out var c) && c.Original != null));
    if (live != null)
    {
      Changes.GetOrCreateValue(live).Original = set;
      return;
    }

    var latest = log.Turns.SelectMany(t => t.ToolSteps).LastOrDefault(Matches);
    if (latest != null) Changes.GetOrCreateValue(latest).Rerun = set;
  }

  // ---- Showing changes ---------------------------------------------------

  private static void OnTurnEnded(Turn turn)
  {
    var sets = turn.ToolSteps
      .Select(s => Changes.TryGetValue(s, out var c) ? c.Original : null)
      .OfType<ChangeSet>()
      .ToList();
    if (sets.Count == 0 || _palette == null) return;

    int Count(ChangeKind kind) => sets.Sum(s => s.Counts[kind]);
    var parts = new List<string>();
    if (Count(ChangeKind.Created) > 0) parts.Add($"{Count(ChangeKind.Created)} created");
    if (Count(ChangeKind.Modified) > 0) parts.Add($"{Count(ChangeKind.Modified)} modified");
    if (Count(ChangeKind.Erased) > 0) parts.Add($"{Count(ChangeKind.Erased)} erased");
    if (parts.Count == 0) return;

    var log = _palette.Conversation;
    log.AddFooter(turn, "Changed the drawing: " + string.Join(", ", parts));
    if (sets.Any(s => s.Visible.Any()))
    {
      log.AddAction(turn, "Show changes", _ => { var zoom = ZoomToAsync(sets); });
    }
  }

  /// <summary>The step viewer's text under a step's result.</summary>
  private static string? DescribeStep(ToolStep step)
  {
    if (!Changes.TryGetValue(step, out var changes)) return null;
    var text = new StringBuilder();
    if (changes.Original != null) Describe(text, "Changes to the drawing:", changes.Original);
    if (changes.Rerun != null)
    {
      if (text.Length > 0) text.Append('\n');
      Describe(text, "Changes made by the re-run:", changes.Rerun);
    }
    return text.Length > 0 ? text.ToString() : null;
  }

  private static void Describe(StringBuilder text, string title, ChangeSet set)
  {
    text.Append(title).Append('\n');
    foreach (var kind in new[] { ChangeKind.Created, ChangeKind.Modified, ChangeKind.Erased })
    {
      if (set.Counts[kind] == 0) continue;
      text.Append($"  {kind} ({set.Counts[kind]})\n");
      var listed = set.Objects.Where(o => o.Kind == kind).ToList();
      foreach (var o in listed)
      {
        text.Append("    ").Append(o.Type);
        if (o.Name != null) text.Append($" \"{o.Name}\"");
        if (o.Layer != null) text.Append($"  · layer {o.Layer}");
        text.Append($"  · handle {o.Handle}\n");
      }
      int rest = set.Counts[kind] - listed.Count;
      if (rest > 0) text.Append($"    … and {rest} more\n");
    }
  }

  private static void AddViewerButton(StepViewerForm form)
  {
    var button = new Button { Text = "Zoom to changes", AutoSize = true, Enabled = false };
    new ToolTip().SetToolTip(button, "Zoom to the objects this step created or modified, and select them.");
    button.Click += (_, _) =>
    {
      if (form.CurrentStep is { } step && SetsFor(step) is { Count: > 0 } sets) _ = ZoomToAsync(sets);
    };
    form.StepSelected += () =>
    {
      var step = form.CurrentStep;
      button.Enabled = step != null && SetsFor(step).Any(s => StillThere(s).Any());
    };
    form.AddAction(button);
  }

  private static List<ChangeSet> SetsFor(ToolStep step) =>
    Changes.TryGetValue(step, out var c) ? new[] { c.Original, c.Rerun }.OfType<ChangeSet>().ToList() : new List<ChangeSet>();

  private static bool IsOpen(Document doc) => App.DocumentManager.Cast<Document>().Contains(doc);

  /// <summary>Changed entities that still exist (not erased since, drawing still open).</summary>
  private static IEnumerable<ObjectId> StillThere(ChangeSet set) =>
    IsOpen(set.Document) ? set.Visible.Where(id => !id.IsNull && !id.IsErased && id.IsValid) : Enumerable.Empty<ObjectId>();

  /// <summary>Zoom to the changed entities and select them. Main (UI) thread.</summary>
  private static async Task ZoomToAsync(IReadOnlyList<ChangeSet> sets)
  {
    try
    {
      var open = sets.Where(s => IsOpen(s.Document)).ToList();
      if (open.Count == 0)
      {
        MessageBox.Show("The drawing these changes were made in is no longer open.", "Claude", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return;
      }

      // Changes in one drawing at a time: the first one's (a turn rarely spans drawings)
      var doc = open[0].Document;
      var ids = open.Where(s => s.Document == doc).SelectMany(StillThere).Distinct().ToArray();
      if (ids.Length == 0)
      {
        MessageBox.Show("The objects these changes created or modified no longer exist.", "Claude", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return;
      }

      // Switching drawings has to happen outside the command context
      if (App.DocumentManager.MdiActiveDocument != doc) App.DocumentManager.MdiActiveDocument = doc;

      string? problem = null;
      await App.DocumentManager.ExecuteInCommandContextAsync(_ =>
      {
        try { problem = ZoomAndSelect(doc, ids); }
        catch (Exception ex) { problem = $"Could not zoom to the changes: {ex.Message}"; }
        return Task.CompletedTask;
      }, null);

      if (problem != null) ClaudePalette.Post(c => c.AppendError(problem));
    }
    catch (Exception ex)
    {
      ClaudePalette.Post(c => c.AppendError($"Could not zoom to the changes: {ex.Message}"));
    }
  }

  /// <summary>Runs in the command context. Returns a problem to report, or null. Never throws.</summary>
  private static string? ZoomAndSelect(Document doc, ObjectId[] ids)
  {
    try
    {
      var db = doc.Database;
      var ed = doc.Editor;
      var modelSpace = SymbolUtilityServices.GetBlockModelSpaceId(db);

      // Which space each entity is in (model space or a layout's paper space)
      var bySpace = new Dictionary<ObjectId, List<ObjectId>>();
      var layoutOf = new Dictionary<ObjectId, ObjectId>();
      using (doc.LockDocument())
      using (var tr = db.TransactionManager.StartTransaction())
      {
        foreach (var id in ids)
        {
          if (id.IsNull || id.IsErased || !id.IsValid) continue;
          if (tr.GetObject(id, OpenMode.ForRead, false) is not AcEntity entity) continue;
          if (tr.GetObject(entity.OwnerId, OpenMode.ForRead) is not BlockTableRecord owner || !owner.IsLayout) continue;
          if (!bySpace.TryGetValue(owner.ObjectId, out var list)) bySpace[owner.ObjectId] = list = new List<ObjectId>();
          list.Add(id);
          layoutOf[owner.ObjectId] = owner.LayoutId;
        }
        tr.Commit();
      }
      if (bySpace.Count == 0) return "The changed objects are inside block definitions, so there is nothing to zoom to.";

      // Model space first, else the first paper space
      var space = bySpace.ContainsKey(modelSpace) ? modelSpace : bySpace.Keys.First();
      var selected = bySpace[space].ToArray();
      int skipped = ids.Length - selected.Length;

      if (space == modelSpace)
      {
        // Model space objects can't be seen from a layout's paper space: go to the Model tab
        if (!db.TileMode && Convert.ToInt32(App.GetSystemVariable("CVPORT")) == 1)
        {
          LayoutManager.Current.CurrentLayout = "Model";
        }
      }
      else
      {
        string? layoutName = null;
        using (doc.LockDocument())
        using (var tr = db.TransactionManager.StartTransaction())
        {
          if (tr.GetObject(layoutOf[space], OpenMode.ForRead) is Layout layout) layoutName = layout.LayoutName;
          tr.Commit();
        }
        if (layoutName == null) return "Could not find the layout the changed objects are on.";
        if (db.TileMode || LayoutManager.Current.CurrentLayout != layoutName) LayoutManager.Current.CurrentLayout = layoutName;
        if (Convert.ToInt32(App.GetSystemVariable("CVPORT")) != 1) ed.SwitchToPaperSpace();
      }

      // Extents of what's selected, read after the switch
      Extents3d? extents = null;
      using (doc.LockDocument())
      using (var tr = db.TransactionManager.StartTransaction())
      {
        foreach (var id in selected)
        {
          if (tr.GetObject(id, OpenMode.ForRead, false) is not AcEntity entity) continue;
          try
          {
            var e = entity.GeometricExtents;
            if (!IsSane(e)) continue;
            if (extents is { } current) { current.AddExtents(e); extents = current; }
            else extents = e;
          }
          catch
          {
            // Some objects have no extents (empty or not drawn); they're still selected
          }
        }
        tr.Commit();
      }

      if (extents is { } box) ZoomTo(ed, box);
      ed.SetImpliedSelection(selected);

      if (extents == null) return "The changed objects have no extents to zoom to; they are selected.";
      if (skipped > 0) return $"Showing {selected.Length} changed object(s); {skipped} more are in another layout or inside block definitions.";
      return null;
    }
    catch (Exception ex)
    {
      return $"Could not zoom to the changes: {ex.Message}";
    }
  }

  /// <summary>Extents a view can be set to (no NaN, infinity or absurd sizes).</summary>
  private static bool IsSane(Extents3d e)
  {
    double[] values = { e.MinPoint.X, e.MinPoint.Y, e.MinPoint.Z, e.MaxPoint.X, e.MaxPoint.Y, e.MaxPoint.Z };
    return values.All(v => !double.IsNaN(v) && !double.IsInfinity(v) && Math.Abs(v) < 1e12)
           && e.MaxPoint.X >= e.MinPoint.X && e.MaxPoint.Y >= e.MinPoint.Y;
  }

  /// <summary>Set the current view to show the extents with a margin.</summary>
  private static void ZoomTo(Autodesk.AutoCAD.EditorInput.Editor ed, Extents3d box)
  {
    using var view = ed.GetCurrentView();

    // World coordinates to the view's display coordinates
    var worldToDisplay =
      (Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target) *
       Matrix3d.Displacement(view.Target - Point3d.Origin) *
       Matrix3d.PlaneToWorld(view.ViewDirection)).Inverse();
    box.TransformBy(worldToDisplay);

    double width = box.MaxPoint.X - box.MinPoint.X;
    double height = box.MaxPoint.Y - box.MinPoint.Y;
    double margin = Math.Max(Math.Max(width, height) * 0.1, 1.0);
    width += 2 * margin;
    height += 2 * margin;

    // Keep the window's aspect ratio so nothing is cut off
    double aspect = view.Height > 0 && view.Width > 0 ? view.Width / view.Height : 1.0;
    if (width / height < aspect) width = height * aspect; else height = width / aspect;

    view.CenterPoint = new Point2d((box.MinPoint.X + box.MaxPoint.X) / 2, (box.MinPoint.Y + box.MaxPoint.Y) / 2);
    view.Width = width;
    view.Height = height;
    ed.SetCurrentView(view);
  }
}

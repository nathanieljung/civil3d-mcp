using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// "Use the current selection": while objects are selected in the drawing, a chip above
/// the input says so ("3 selected objects  ✕") and the next message tells Claude what
/// they are, so "label these" or "what's wrong with this profile" just work.
/// </summary>
internal sealed class SelectionContextFeature : IPaletteFeature
{
  /// <summary>Objects described to Claude; more than this are counted but not listed.</summary>
  private const int MaxListed = 50;

  private readonly InputChip _chip = new();
  private Document? _watched;
  private ObjectId[] _selection = Array.Empty<ObjectId>();
  private bool _excluded;

  public int Order => 40;

  public void Attach(ClaudePaletteControl palette)
  {
    // ✕ leaves the selection out of the next message; clicking the gray chip brings it back
    _chip.Dismissed += () => { _excluded = true; UpdateChip(); };
    _chip.TextClicked += () => { if (_excluded) { _excluded = false; UpdateChip(); } };
    palette.AddInputAccessory(_chip);

    var docs = App.DocumentManager;
    docs.DocumentActivated += (_, e) => Watch(e.Document);
    docs.DocumentToBeDestroyed += (_, e) => { if (e.Document == _watched) Watch(null); };
    Watch(docs.MdiActiveDocument);
  }

  private void Watch(Document? doc)
  {
    if (_watched != null) _watched.ImpliedSelectionChanged -= OnSelectionChanged;
    _watched = doc;
    if (doc != null) doc.ImpliedSelectionChanged += OnSelectionChanged;
    ReadSelection();
  }

  private void OnSelectionChanged(object? sender, EventArgs e) => ReadSelection();

  private void ReadSelection()
  {
    ObjectId[] ids = Array.Empty<ObjectId>();
    try
    {
      var result = _watched?.Editor.SelectImplied();
      if (result?.Status == PromptStatus.OK && result.Value != null) ids = result.Value.GetObjectIds();
    }
    catch
    {
      // No selection to read (e.g. while the drawing is closing)
    }

    // A different selection is included again, even if the last one was dismissed
    if (!ids.SequenceEqual(_selection)) _excluded = false;
    _selection = ids;
    UiThread.Post(UpdateChip);
  }

  private void UpdateChip()
  {
    int n = _selection.Length;
    _chip.Visible = n > 0;
    if (n == 0) return;
    var what = n == 1 ? "1 selected object" : $"{n} selected objects";
    _chip.SetText(_excluded ? what + " (not sent)" : what,
      _excluded
        ? "Left out of your next message. Click to include it again."
        : "Your next message tells Claude which objects are selected. Click ✕ to leave them out.");
    _chip.SetActive(!_excluded);
  }

  public void BeforeLaunch(LaunchContext launch)
  {
    var doc = App.DocumentManager.MdiActiveDocument;
    if (_excluded || doc == null || doc != _watched || _selection.Length == 0) return;

    var lines = Describe(doc, _selection);
    if (lines.Count == 0) return;

    int n = _selection.Length;
    var shown = launch.DisplayText ?? launch.Prompt;
    var block = new StringBuilder();
    block.Append($"\n\n[Selected in the drawing: {n} object{(n == 1 ? "" : "s")}]\n");
    foreach (var line in lines) block.Append("- ").Append(line).Append('\n');
    if (n > lines.Count) block.Append($"- … and {n - lines.Count} more\n");
    block.Append("The handles identify these objects, e.g. " +
      "db.GetObjectId(false, new Handle(Convert.ToInt64(\"2A3F\", 16)), 0).");

    launch.Prompt += block.ToString();
    launch.DisplayText = $"[{(n == 1 ? "1 selected object" : $"{n} selected objects")}] {shown}";
  }

  /// <summary>"Alignment "CL Main" (layer C-ROAD-CNTR, handle 2A3F)" for each object, read under a document lock.</summary>
  private static List<string> Describe(Document doc, ObjectId[] ids)
  {
    var lines = new List<string>();
    using var docLock = doc.LockDocument();
    using var tr = doc.Database.TransactionManager.StartTransaction();
    foreach (var id in ids.Take(MaxListed))
    {
      try
      {
        if (id.IsNull || id.IsErased || !id.IsValid) continue;
        var obj = tr.GetObject(id, OpenMode.ForRead);
        var type = obj.GetType();

        // Civil objects are best known by their class (Alignment, TinSurface…); others by DXF name (LINE, MTEXT…)
        string kind = type.Namespace?.StartsWith("Autodesk.Civil", StringComparison.Ordinal) == true
          ? type.Name
          : id.ObjectClass?.DxfName is { Length: > 0 } dxf ? dxf : type.Name;

        string? name = null;
        try { name = type.GetProperty("Name", typeof(string))?.GetValue(obj) as string; } catch { }

        var details = new List<string>();
        if (obj is Entity entity) details.Add($"layer {entity.Layer}");
        details.Add($"handle {id.Handle}");

        lines.Add(string.IsNullOrWhiteSpace(name)
          ? $"{kind} ({string.Join(", ", details)})"
          : $"{kind} \"{name}\" ({string.Join(", ", details)})");
      }
      catch
      {
        lines.Add($"object (handle {id.Handle})");
      }
    }
    tr.Abort();
    return lines;
  }
}

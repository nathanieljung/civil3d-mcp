using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.Civil.ApplicationServices;
using Civil3DMcpPlugin.SheetSetModel;

namespace Civil3DMcpPlugin;

/// <summary>
/// Globals exposed to Roslyn scripts. Every property here is accessible
/// directly by name in the C# code sent by the AI.
/// </summary>
public class ScriptContext
{
  public Document Document { get; }
  public CivilDocument CivilDoc { get; }
  public Database Database { get; }
  public Transaction Transaction { get; }
  public Editor Editor { get; }

  public ScriptContext(
    Document document,
    CivilDocument civilDoc,
    Database database,
    Transaction transaction)
  {
    Document = document;
    CivilDoc = civilDoc;
    Database = database;
    Transaction = transaction;
    Editor = document.Editor;
  }

  // ---- File reads (the only way a civil3d_query reads files; see ScriptFileAccess) ----

  private List<string>? _readRoots;

  /// <summary>The folders ReadText, ReadLines and OpenSideDatabase may read.</summary>
  public IReadOnlyList<string> ReadableFolders => _readRoots ??= ScriptFileAccess.AllowedRoots(
    Document.Name, XrefPaths(), ScriptFileAccess.ConfiguredFolders(ClaudePaths.WorkDir), ClaudePaths.WorkDir);

  /// <summary>A text file's contents, from the drawing's project folders.</summary>
  public string ReadText(string path) => File.ReadAllText(Allowed(path));

  /// <summary>A text file's lines, from the drawing's project folders.</summary>
  public string[] ReadLines(string path) => File.ReadAllLines(Allowed(path));

  /// <summary>
  /// Another drawing, opened read-only in memory (not on screen), from the drawing's project
  /// folders or an xref's folder. Dispose it when done: <c>using (var side = OpenSideDatabase(path)) { ... }</c>
  /// </summary>
  public Database OpenSideDatabase(string path)
  {
    var full = Allowed(path);
    var db = new Database(false, true);
    try
    {
      db.ReadDwgFile(full, FileOpenMode.OpenForReadAndAllShare, true, null);
      return db;
    }
    catch
    {
      db.Dispose();
      throw;
    }
  }

  // ---- Sheet sets -------------------------------------------------------------------

  private SheetSetTools? _sheetSets;

  /// <summary>
  /// The Sheet Set Manager: <c>SheetSets.List()</c>, <c>Read()</c>, <c>PreviewRenumber(rule)</c>, and
  /// <c>ApplyRenumber(rule, token)</c> (civil3d_execute only). A .dst path, when given, must be in the
  /// drawing's project folders.
  /// </summary>
  public SheetSetTools SheetSets => _sheetSets ??= new SheetSetTools(Allowed, Document.Name, CurrentLayout());

  private static string? CurrentLayout()
  {
    try { return LayoutManager.Current.CurrentLayout; }
    catch { return null; }
  }

  private string Allowed(string path)
  {
    // Relative paths are relative to the drawing's folder
    if (!string.IsNullOrEmpty(path) && !Path.IsPathRooted(path) && Path.GetDirectoryName(Document.Name) is { Length: > 0 } dir)
      path = Path.Combine(dir, path);
    var problem = ScriptFileAccess.Check(path, ReadableFolders, ClaudePaths.WorkDir);
    if (problem != null) throw new JsonRpcDispatchException("CIVIL3D.READ_BLOCKED", problem);
    return Path.GetFullPath(path);
  }

  private List<string> XrefPaths()
  {
    var paths = new List<string>();
    try
    {
      var bt = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForRead);
      foreach (ObjectId id in bt)
      {
        if (Transaction.GetObject(id, OpenMode.ForRead) is BlockTableRecord btr && btr.IsFromExternalReference && !string.IsNullOrEmpty(btr.PathName))
          paths.Add(btr.PathName);
      }
    }
    catch
    {
      // No xref folders then; the drawing's own folders still work
    }
    return paths;
  }
}

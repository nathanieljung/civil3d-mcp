using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>
/// Which files a script may read through the ScriptContext helpers (ReadText, ReadLines,
/// OpenSideDatabase): the drawing's project folders, its xrefs' folders, the palette's work
/// folder and any folders listed in palette-files.json ("allowedReadFolders"). Queries run
/// without approval and their results go to Claude, so they can't read anywhere else.
/// No AutoCAD types, so it's unit tested.
/// </summary>
internal static class ScriptFileAccess
{
  /// <summary>How many folders above the drawing's own folder count as its project.</summary>
  public const int ParentLevels = 3;

  /// <summary>The settings file in the work folder that lists extra readable folders ("allowedReadFolders").</summary>
  public const string SettingsFileName = "palette-files.json";

  /// <summary>
  /// How the user adds a readable folder, with the settings file's full path so Claude doesn't have to look for it
  /// (it can't open the file: the user edits it).
  /// </summary>
  public static string AddFolderHint(string? workDir) =>
    $"the user can add the folder to \"allowedReadFolders\" in " +
    (string.IsNullOrEmpty(workDir) ? SettingsFileName : Path.Combine(workDir, SettingsFileName)) +
    " (they edit it themselves, creating it if it isn't there: {\"allowedReadFolders\": [\"C:\\\\folder\"]})";

  /// <summary>
  /// A ProjectWise working folder for one document: "C:\pwworking\central01\d5561641" (d or dms and the document
  /// folder's number). Each document has its own, so the folders above are every project's local copies, not the
  /// drawing's project, and the walk up stops here.
  /// </summary>
  public static bool IsProjectWiseDocumentFolder(string dir)
  {
    var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(dir));
    return System.Text.RegularExpressions.Regex.IsMatch(name, @"^(d|dms)\d{4,}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
  }

  /// <summary>The folders a script may read, for a drawing and its xref paths.</summary>
  public static List<string> AllowedRoots(string? drawing, IEnumerable<string> xrefPaths, IEnumerable<string> extraFolders, string workDir)
  {
    var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    var roots = new List<string>();

    void Add(string? dir)
    {
      if (string.IsNullOrWhiteSpace(dir)) return;
      try
      {
        var full = Normalize(dir);
        if (!TooBroad(full, profile) && !roots.Contains(full, StringComparer.OrdinalIgnoreCase)) roots.Add(full);
      }
      catch { /* not a usable path */ }
    }

    if (TryFolder(drawing) is { } folder)
    {
      // A ProjectWise document folder is the whole project as far as the disk shows: don't walk up into
      // the working folder, which holds every project's local copies
      int levels = IsProjectWiseDocumentFolder(folder) ? 0 : ParentLevels;
      var dir = folder;
      for (int i = 0; i <= levels && dir != null; i++)
      {
        Add(dir);
        dir = Path.GetDirectoryName(dir);
      }
    }
    foreach (var xref in xrefPaths)
    {
      var resolved = xref;
      // Relative xref paths are relative to the host drawing
      if (TryFolder(drawing) is { } host && !string.IsNullOrEmpty(xref) && !Path.IsPathRooted(xref))
      {
        try { resolved = Path.Combine(host, xref); } catch { continue; }
      }
      Add(TryFolder(resolved));
    }
    foreach (var extra in extraFolders) Add(extra);
    Add(workDir);
    return roots;
  }

  /// <summary>
  /// Why <paramref name="path"/> can't be read, or null when it is under an allowed root. <paramref name="workDir"/>
  /// puts the settings file's full path in the message.
  /// </summary>
  public static string? Check(string path, IReadOnlyList<string> roots, string? workDir = null)
  {
    if (string.IsNullOrWhiteSpace(path)) return "No path given.";
    string full;
    try { full = Normalize(path); }
    catch { return $"Not a valid path: {path}"; }

    if (full.Split('\\', '/').Any(s => s.Equals(".claude", StringComparison.OrdinalIgnoreCase)))
      return "Scripts can't read the .claude folder (Claude Code settings and memory).";

    foreach (var root in roots)
    {
      var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
      if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || full.Equals(root, StringComparison.OrdinalIgnoreCase)) return null;
    }
    return $"{full} is outside the drawing's project folders, so a query can't read it. Allowed: " +
           (roots.Count == 0 ? "(none: save the drawing first)" : string.Join("; ", roots)) +
           ". Use civil3d_execute (asks for approval), or " + AddFolderHint(workDir) + ".";
  }

  /// <summary>"allowedReadFolders" from palette-files.json in the work folder.</summary>
  public static List<string> ConfiguredFolders(string workDir)
  {
    try
    {
      var file = Path.Combine(workDir, SettingsFileName);
      if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject root && root["allowedReadFolders"] is JsonArray list)
        return list.Select(n => n?.ToString()).OfType<string>().Where(s => s.Length > 0).ToList();
    }
    catch { /* a damaged settings file just means no extra folders */ }
    return new List<string>();
  }

  private static string Normalize(string path) =>
    Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

  private static string? TryFolder(string? file)
  {
    try { return string.IsNullOrEmpty(file) || !Path.IsPathRooted(file) ? null : Path.GetDirectoryName(Path.GetFullPath(file)); }
    catch { return null; }
  }

  /// <summary>A drive root, the user profile or a folder right under it (Documents, OneDrive) is not a project.</summary>
  private static bool TooBroad(string dir, string profile)
  {
    if (Path.GetPathRoot(dir) is { } r && Normalize(r).Equals(dir, StringComparison.OrdinalIgnoreCase)) return true;
    if (string.IsNullOrEmpty(profile)) return false;
    var p = Normalize(profile);
    if (dir.Equals(p, StringComparison.OrdinalIgnoreCase)) return true;
    if (!dir.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return
      // A folder that contains the profile (C:\Users)
      p.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    var depth = dir[(p.Length + 1)..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length;
    return depth < 3;
  }
}

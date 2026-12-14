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
      var dir = folder;
      for (int i = 0; i <= ParentLevels && dir != null; i++)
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

  /// <summary>Why <paramref name="path"/> can't be read, or null when it is under an allowed root.</summary>
  public static string? Check(string path, IReadOnlyList<string> roots)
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
           ". Use civil3d_execute (asks for approval), or add the folder to \"allowedReadFolders\" in palette-files.json.";
  }

  /// <summary>"allowedReadFolders" from palette-files.json in the work folder.</summary>
  public static List<string> ConfiguredFolders(string workDir)
  {
    try
    {
      var file = Path.Combine(workDir, "palette-files.json");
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

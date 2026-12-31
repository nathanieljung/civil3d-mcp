using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>
/// Claude Code's own file tools in the palette (docs/features/native-file-access.md). Phase 1: Read, Glob and Grep.
/// Every call goes to civil3d_approve (they are in permissions.ask, which beats --add-dir and the user's allow
/// rules), and the palette decides by path with the folders queries may read (<see cref="ScriptFileAccess"/>):
/// inside, allowed without a dialog; outside, refused with a reason Claude can pass on; in Strict, asked.
/// No AutoCAD types, unit tested.
/// </summary>
internal static class FileTools
{
  public static readonly string[] ReadTools = { "Read", "Glob", "Grep" };

  public static bool IsReadTool(string toolName) => ReadTools.Contains(toolName);

  /// <summary>The folders this message's file tools may read (set when the message starts; see ClaudeSession).</summary>
  public static IReadOnlyList<string> Roots { get; set; } = Array.Empty<string>();

  /// <summary>
  /// The path a call reads: Read's file_path, Glob's and Grep's path (the working folder when left out), or the
  /// folder part of an absolute Glob pattern ("C:\Proj\**\*.csv"). Null when the input has no usable path.
  /// </summary>
  public static string? TargetPath(string toolName, JsonObject? input, string workDir)
  {
    string? Str(string key) => input?[key]?.ToString() is { Length: > 0 } s ? s.Trim() : null;
    switch (toolName)
    {
      case "Read":
        return Str("file_path");
      case "Glob":
        var pattern = Str("pattern") ?? "";
        if (Path.IsPathRooted(pattern)) return FixedPart(pattern);
        return Str("path") ?? workDir;
      case "Grep":
        return Str("path") ?? workDir;
      default:
        return null;
    }
  }

  /// <summary>"C:\Proj\**\*.csv" → "C:\Proj": the folders before the first wildcard.</summary>
  private static string FixedPart(string pattern)
  {
    var parts = pattern.Replace('/', '\\').Split('\\');
    var fixedParts = parts.TakeWhile(p => p.IndexOfAny(new[] { '*', '?', '[', '{' }) < 0).ToList();
    if (fixedParts.Count == parts.Length) fixedParts.RemoveAt(fixedParts.Count - 1);   // a file name: its folder
    var joined = string.Join("\\", fixedParts);
    return joined.EndsWith(':') ? joined + "\\" : joined;
  }

  internal enum Verdict { Allow, Deny, Ask }

  /// <summary>
  /// What to do with a read: allowed inside <paramref name="roots"/> (asked instead in Strict), refused outside,
  /// in a .claude folder, or for the palette's own settings files in the work folder.
  /// </summary>
  public static (Verdict Verdict, string? Reason) Decide(string toolName, JsonObject? input, IReadOnlyList<string> roots, string workDir, bool strict)
  {
    var target = TargetPath(toolName, input, workDir);
    if (target == null) return (Verdict.Deny, $"{toolName} needs a path.");
    if (target.Contains("..", StringComparison.Ordinal) && target.Split('\\', '/').Contains(".."))
      return (Verdict.Deny, "Use a full path without \"..\".");
    if (IsPaletteFile(target, workDir))
      return (Verdict.Deny, "That is one of the palette's own settings files, which Claude can't read.");
    if (ScriptFileAccess.Check(target, roots) is { } problem)
      return (Verdict.Deny, OutsideReason(target, roots, problem));
    return (strict ? Verdict.Ask : Verdict.Allow, null);
  }

  private static string OutsideReason(string target, IReadOnlyList<string> roots, string problem)
  {
    if (problem.Contains(".claude", StringComparison.Ordinal)) return "Files in .claude folders (Claude Code settings and memory) can't be read.";
    return $"{target} is outside the drawing's project folders, so it can't be read. Allowed: " +
           (roots.Count == 0 ? "(none: save the drawing first)" : string.Join("; ", roots)) +
           ". The user can add a folder to \"allowedReadFolders\" in palette-files.json.";
  }

  /// <summary>The palette's settings and MCP config in the work folder (palette-*.json, mcp-config.json).</summary>
  public static bool IsPaletteFile(string path, string workDir)
  {
    try
    {
      var full = Path.GetFullPath(path);
      var dir = Path.GetDirectoryName(full) ?? "";
      if (!dir.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(workDir)), StringComparison.OrdinalIgnoreCase)) return false;
      var name = Path.GetFileName(full);
      return name.Equals("mcp-config.json", StringComparison.OrdinalIgnoreCase)
          || (name.StartsWith("palette-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
    }
    catch
    {
      return false;
    }
  }

  // ---- Launch ---------------------------------------------------------------------------

  /// <summary>
  /// A path as a Claude Code permission rule path. On Windows "//C:/..." doesn't match (spike, 2026-12-30);
  /// "//c/..." does: lower-case drive letter, no colon, forward slashes. Null for paths without a drive (UNC).
  /// </summary>
  public static string? RulePath(string path)
  {
    if (path.Length < 3 || path[1] != ':' || !char.IsAsciiLetter(path[0])) return null;
    return "//" + char.ToLowerInvariant(path[0]) + path[2..].Replace('\\', '/');
  }

  /// <summary>Deny rules, a second line behind the palette's own check: .claude folders and the palette's settings files.</summary>
  public static List<string> DenyRules(string workDir)
  {
    var rules = new List<string> { "Read(//**/.claude/**)" };
    if (RulePath(Path.TrimEndingDirectorySeparator(workDir)) is { } work)
    {
      rules.Add($"Read({work}/palette-*.json)");
      rules.Add($"Read({work}/mcp-config.json)");
    }
    return rules;
  }

  /// <summary>The system prompt line that tells Claude about the file tools and where they may read.</summary>
  public static string SystemPromptLine(IReadOnlyList<string> roots) =>
    "You can read files with Read (text, CSV, PDF, images), Glob (find files by name) and Grep (search file contents), " +
    "in these folders only: " + (roots.Count == 0 ? "(none: the drawing isn't saved)" : string.Join("; ", roots)) + ". " +
    "Use them for files (specs, sheet indexes, point lists, PDFs) instead of civil3d_query; use ReadText in a query only " +
    "when the same script also needs the drawing. Reads elsewhere are refused; say so and tell the user they can add a " +
    "folder to \"allowedReadFolders\" in palette-files.json. You can't create or change files.";

  /// <summary>The step's line in the conversation: the file, or what was searched for and where.</summary>
  public static string StepText(string toolName, JsonObject? input)
  {
    string Str(string key) => input?[key]?.ToString() ?? "";
    static string Short(string path) => string.IsNullOrEmpty(path) ? "" : Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } n ? n : path;
    return toolName switch
    {
      "Read" => Short(Str("file_path")) + (Str("pages") is { Length: > 0 } pages ? $" (pages {pages})" : ""),
      "Glob" => $"Find {Str("pattern")}" + (Str("path") is { Length: > 0 } p ? $" in {Short(p)}" : ""),
      "Grep" => $"Search for \"{Str("pattern")}\"" + (Str("path") is { Length: > 0 } g ? $" in {Short(g)}" : ""),
      _ => toolName,
    };
  }
}

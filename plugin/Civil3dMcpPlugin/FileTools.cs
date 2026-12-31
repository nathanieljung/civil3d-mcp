using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>
/// Claude Code's own file tools in the palette (docs/features/native-file-access.md): Read, Glob and Grep (phase 1),
/// Write and Edit (phase 2). Every call goes to civil3d_approve (they are in permissions.ask, which beats --add-dir
/// and the user's allow rules), and the palette decides by path. Reads use the folders queries may read
/// (<see cref="ScriptFileAccess"/>): inside, allowed without a dialog; outside, refused with a reason Claude can pass
/// on; in Strict, asked. Writes use the drawing's own folders only (<see cref="WriteRoots"/>), then follow the
/// approval mode (<see cref="ApprovalPolicy.DecideWrite"/>). No AutoCAD types, unit tested.
/// </summary>
internal static class FileTools
{
  public static readonly string[] ReadTools = { "Read", "Glob", "Grep" };

  public static readonly string[] WriteTools = { "Write", "Edit" };

  public static bool IsReadTool(string toolName) => ReadTools.Contains(toolName);

  public static bool IsWriteTool(string toolName) => WriteTools.Contains(toolName);

  /// <summary>The folders this message's file tools may read (set when the message starts; see ClaudeSession).</summary>
  public static IReadOnlyList<string> Roots { get; set; } = Array.Empty<string>();

  /// <summary>
  /// The folders this message's Write and Edit may change: the drawing's folder and 3 parents and its xrefs' folders.
  /// Not allowedReadFolders (added for reading, often shared standards) and not the work folder (palette settings and
  /// the lessons file, which has its own tools).
  /// </summary>
  public static IReadOnlyList<string> WriteRoots { get; set; } = Array.Empty<string>();

  /// <summary>The connectors on for this message (display names; set when the message starts, see ClaudeSession).</summary>
  public static IReadOnlyList<string> Connectors { get; set; } = Array.Empty<string>();

  // ---- File kinds ---------------------------------------------------------------------------
  // The palette knows only Civil 3D native files and text. Every other kind (.xlsx, .pdf, .docx, …) is a connector's
  // job: Claude is pointed at the connectors that are on and finds a tool with tool search, so a new connector adds
  // abilities with no change here (docs/features/native-file-access.md, "Scope").

  /// <summary>Civil 3D native files: how to read and change them instead of Read, Write and Edit.</summary>
  private static readonly (string[] Extensions, string Kind, string Read, string Change)[] NativeKinds =
  {
    (new[] { ".dwg", ".dwt", ".dws" }, "drawing",
      "Read drawings with civil3d_query (OpenSideDatabase for one that isn't open).",
      "Change drawings in Civil 3D with civil3d_execute."),
    (new[] { ".dst" }, "sheet set",
      "Read sheet sets with SheetSets in civil3d_query (SheetSets.Help() lists it).",
      "Change sheet sets with SheetSets in civil3d_execute: preview, then apply (SheetSets.Help() lists it)."),
  };

  /// <summary>Kinds the built-in Read opens although they aren't text.</summary>
  private static readonly string[] ReadOpens = { ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".webp" };

  /// <summary>
  /// Common formats that aren't text, for a file that doesn't exist yet (an existing file is judged by its bytes):
  /// Write would make a broken file with this name.
  /// </summary>
  private static readonly string[] NotText =
  {
    ".xlsx", ".xlsm", ".xls", ".docx", ".doc", ".pptx", ".ppt", ".pdf", ".zip",
    ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".tif", ".tiff", ".ctb", ".stb",
  };

  /// <summary>Bytes that only binary files have in their first few kilobytes.</summary>
  public static bool LooksBinary(ReadOnlySpan<byte> head) => head.IndexOf((byte)0) >= 0;

  /// <summary>
  /// Why Read, Write or Edit can't handle this file and what to use instead, or null when it can. <paramref name="head"/>:
  /// the first bytes of the file, or null when it doesn't exist. Native files point to the Civil 3D tools; other files
  /// that aren't text point to the connectors that are on (<see cref="Connectors"/>).
  /// </summary>
  public static string? KindProblem(string toolName, string path, byte[]? head, IReadOnlyList<string> connectors)
  {
    var ext = Path.GetExtension(path).ToLowerInvariant();
    bool reading = toolName == "Read";
    foreach (var (extensions, kind, read, change) in NativeKinds)
      if (extensions.Contains(ext))
        return $"{Path.GetFileName(path)} is a Civil 3D native {kind} file, which {toolName} can't {(reading ? "read" : "write")}. " +
               (reading ? read : change);

    if (reading && ReadOpens.Contains(ext)) return null;
    bool binary = head != null ? LooksBinary(head) : !reading && NotText.Contains(ext);
    if (!binary) return null;

    var what = ext.Length > 0 ? ext + " files" : "this file";
    var verb = reading ? "read" : head == null ? "create" : "change";
    var reason = $"{toolName} handles text only, so it can't {verb} {what}. ";
    if (connectors.Count > 0)
      reason += $"Connectors on: {string.Join(", ", connectors)}. Search their tools for one that can {verb} {what} and use it. If none can, ";
    else
      reason += "No connectors are on, so ";
    return reason + (reading
      ? "ask the user to attach the file, or to turn on a connector that can read it (Connectors menu)."
      : "offer a text format instead (CSV for a table) and tell the user a connector could do it (Connectors menu).");
  }

  /// <summary>
  /// The path a call reads: Read's file_path, Glob's and Grep's path (the working folder when left out), or the
  /// folder part of an absolute Glob pattern ("C:\Proj\**\*.csv"). Null when the input has no usable path.
  /// </summary>
  public static string? TargetPath(string toolName, JsonObject? input, string workDir)
  {
    string? Str(string key) => input?[key]?.ToString() is { Length: > 0 } s ? s.Trim() : null;
    switch (toolName)
    {
      case "Read" or "Write" or "Edit":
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
      return (Verdict.Deny, OutsideReason(target, roots, problem, workDir));
    return (strict ? Verdict.Ask : Verdict.Allow, null);
  }

  private static string OutsideReason(string target, IReadOnlyList<string> roots, string problem, string workDir)
  {
    if (problem.Contains(".claude", StringComparison.Ordinal)) return "Files in .claude folders (Claude Code settings and memory) can't be read.";
    return $"{target} is outside the drawing's project folders, so it can't be read. Allowed: " +
           (roots.Count == 0 ? "(none: save the drawing first)" : string.Join("; ", roots)) +
           ". To read it, " + ScriptFileAccess.AddFolderHint(workDir) + ".";
  }

  /// <summary>
  /// Where a Write or Edit may go: inside <paramref name="writeRoots"/>, and not the work folder or a .claude folder.
  /// The file's kind is checked next (<see cref="KindProblem"/>, which needs its bytes). Allow means "on to the approval
  /// mode", which may still show the dialog.
  /// </summary>
  public static (Verdict Verdict, string? Reason) DecideWrite(string toolName, JsonObject? input, IReadOnlyList<string> writeRoots, string workDir)
  {
    var target = TargetPath(toolName, input, workDir);
    if (target == null || !Path.IsPathRooted(target)) return (Verdict.Deny, $"{toolName} needs a full file path.");
    if (target.Split('\\', '/').Contains("..")) return (Verdict.Deny, "Use a full path without \"..\".");
    if (IsUnder(target, workDir))
      return (Verdict.Deny, "That is the palette's own folder (its settings and the lessons file), which Claude can't change. " +
                            "Use civil3d_lessons for lessons.");
    if (ScriptFileAccess.Check(target, writeRoots) is { } problem)
    {
      if (problem.Contains(".claude", StringComparison.Ordinal))
        return (Verdict.Deny, "Files in .claude folders (Claude Code settings and memory) can't be changed.");
      return (Verdict.Deny, $"{target} is outside the folders Claude may change files in: " +
        (writeRoots.Count == 0 ? "(none: save the drawing first)" : string.Join("; ", writeRoots)) +
        ". Files are written only in the drawing's folder, the 3 folders above it (none for a ProjectWise working " +
        "folder) and its xrefs' folders.");
    }
    return (Verdict.Allow, null);
  }

  private static bool IsUnder(string path, string folder)
  {
    try
    {
      var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
      var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
      return full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
    }
    catch
    {
      return false;
    }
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

  /// <summary>
  /// Deny rules, a second line behind the palette's own check, for .claude folders only (Claude Code's settings and
  /// memory). Edit rules cover every tool that changes files, Write included. Claude Code applies deny rules before
  /// asking civil3d_approve, with a generic "denied by your permission settings", so the work folder and the palette's
  /// settings files have no rule: every call already reaches the palette's check, which says why (tested 2026-12-31).
  /// </summary>
  public static List<string> DenyRules() => new() { "Read(//**/.claude/**)", "Edit(//**/.claude/**)" };

  /// <summary>The system prompt line that tells Claude about the file tools and where they may read and write.</summary>
  public static string SystemPromptLine(IReadOnlyList<string> roots, IReadOnlyList<string> writeRoots, IReadOnlyList<string> connectors, string workDir) =>
    "You can read files with Read (text, CSV, PDF, images), Glob (find files by name) and Grep (search file contents), " +
    "in these folders only: " + (roots.Count == 0 ? "(none: the drawing isn't saved)" : string.Join("; ", roots)) + ". " +
    "Use them for files (specs, sheet indexes, point lists, PDFs) instead of civil3d_query; use ReadText in a query only " +
    "when the same script also needs the drawing. Reads elsewhere are refused; say so and say that " +
    ScriptFileAccess.AddFolderHint(workDir) + ". " +
    (writeRoots.Count == 0
      ? "You can't create or change files until the drawing is saved."
      : "You can create and change text files (CSV, TXT, Markdown, scripts) with Write and Edit, in these folders only: " +
        string.Join("; ", writeRoots) + ". The user sees each change in an approval dialog, so write a whole file in one " +
        "Write and group your edits. Use Write and Edit, not System.IO in civil3d_execute." +
        (writeRoots.Any(ScriptFileAccess.IsProjectWiseDocumentFolder)
          ? " These are ProjectWise working folders: a file you write there is only on this computer until the user adds " +
            "it to ProjectWise, so say that after you write one."
          : "")) +
    " Read, Write and Edit handle text (Read also opens PDFs and images). Civil 3D native files (.dwg, .dwt, .dst, …) go " +
    "through civil3d_query and civil3d_execute. For other file types (.xlsx, .docx, …), don't try Read or Write, and " +
    "don't write civil3d_query or civil3d_execute scripts to open them (System.IO, zip or Office parsing): look " +
    "for a connector tool, and say which connectors you checked, " +
    (connectors.Count > 0
      ? $"in the connectors that are on ({string.Join(", ", connectors)}); if none fits, "
      : "(none are on now, so say the user can turn one on from the Connectors menu); meanwhile, ") +
    "offer a text format such as CSV to write, or ask the user to attach a file to read (an attached .xlsx arrives as " +
    "CSV). You have no shell, so ignore any tool message that suggests one.";

  // ---- The approval dialog for writes ----------------------------------------------------

  /// <summary>What the approval dialog shows for a Write or Edit.</summary>
  internal readonly record struct WriteView(string Heading, string Summary, string Body, string? Risk);

  /// <summary>
  /// The dialog's heading, a one-line summary, the body (a new file's content, or a diff) and the risk that asks even
  /// when approval is lowered. <paramref name="existing"/>: the file's current text, or null when it doesn't exist.
  /// </summary>
  public static WriteView DescribeWrite(string toolName, JsonObject? input, string? existing)
  {
    string Str(string key) => input?[key]?.ToString() ?? "";
    if (toolName == "Edit")
    {
      bool all = input?["replace_all"]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
      return new WriteView("Claude wants to change a file",
        all ? "Changes every match of the text below" : "Changes one place in the file",
        LineDiff(Str("old_string"), Str("new_string")), null);
    }
    var content = Str("content");
    return existing == null
      ? new WriteView("Claude wants to create a file", $"New file, {LineCount(content)} lines", content, null)
      : new WriteView("Claude wants to replace a file",
          $"Replaces the whole file: {LineCount(existing)} lines now, {LineCount(content)} after",
          LineDiff(existing, content), "write replaces an existing file");
  }

  private static int LineCount(string text) => text.Length == 0 ? 0 : Lines(text).Length;

  private static string[] Lines(string text)
  {
    var lines = text.Replace("\r\n", "\n").Split('\n');
    return lines.Length > 1 && lines[^1].Length == 0 ? lines[..^1] : lines;   // a final newline isn't a line
  }

  /// <summary>Above this many cells the middle of a diff isn't matched line by line: all removed, then all added.</summary>
  private const long MaxDiffCells = 4_000_000;

  /// <summary>
  /// A plain line diff: "- " removed, "+ " added, "  " unchanged, with <paramref name="context"/> unchanged lines
  /// around each change and longer unchanged runs folded into one "… N unchanged lines" line.
  /// </summary>
  public static string LineDiff(string before, string after, int context = 3)
  {
    var a = before.Length == 0 ? Array.Empty<string>() : Lines(before);
    var b = after.Length == 0 ? Array.Empty<string>() : Lines(after);
    int start = 0;
    while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
    int endA = a.Length, endB = b.Length;
    while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }

    var ops = new List<(char Op, string Line)>();
    for (int i = 0; i < start; i++) ops.Add((' ', a[i]));
    int n = endA - start, m = endB - start;
    if ((long)n * m > MaxDiffCells)
    {
      for (int i = start; i < endA; i++) ops.Add(('-', a[i]));
      for (int j = start; j < endB; j++) ops.Add(('+', b[j]));
    }
    else
    {
      // Longest common subsequence of the middle, from the end, then walked from the front
      var lcs = new int[n + 1, m + 1];
      for (int i = n - 1; i >= 0; i--)
        for (int j = m - 1; j >= 0; j--)
          lcs[i, j] = a[start + i] == b[start + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
      int x = 0, y = 0;
      while (x < n || y < m)
      {
        if (x < n && y < m && a[start + x] == b[start + y]) { ops.Add((' ', a[start + x])); x++; y++; }
        // Removed lines before added ones when either keeps the match as long
        else if (x < n && (y == m || lcs[x + 1, y] >= lcs[x, y + 1])) { ops.Add(('-', a[start + x])); x++; }
        else { ops.Add(('+', b[start + y])); y++; }
      }
    }
    for (int i = endA; i < a.Length; i++) ops.Add((' ', a[i]));

    if (ops.All(o => o.Op == ' ')) return "(no changes)";
    // Keep unchanged lines within `context` of a change; fold the rest
    var keep = new bool[ops.Count];
    for (int i = 0; i < ops.Count; i++)
      if (ops[i].Op != ' ')
        for (int k = Math.Max(0, i - context); k <= Math.Min(ops.Count - 1, i + context); k++) keep[k] = true;
    var sb = new System.Text.StringBuilder();
    for (int i = 0; i < ops.Count;)
    {
      if (keep[i]) { sb.Append(ops[i].Op).Append(' ').Append(ops[i].Line).Append("\r\n"); i++; continue; }
      int run = 0;
      while (i < ops.Count && !keep[i]) { run++; i++; }
      sb.Append($"  … {run} unchanged line{(run == 1 ? "" : "s")}\r\n");
    }
    return sb.ToString().TrimEnd('\r', '\n');
  }

  /// <summary>The step's line in the conversation: the file, what was searched for and where, or the file changed.</summary>
  public static string StepText(string toolName, JsonObject? input)
  {
    string Str(string key) => input?[key]?.ToString() ?? "";
    static string Short(string path) => string.IsNullOrEmpty(path) ? "" : Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } n ? n : path;
    return toolName switch
    {
      "Read" => Short(Str("file_path")) + (Str("pages") is { Length: > 0 } pages ? $" (pages {pages})" : ""),
      "Glob" => $"Find {Str("pattern")}" + (Str("path") is { Length: > 0 } p ? $" in {Short(p)}" : ""),
      "Grep" => $"Search for \"{Str("pattern")}\"" + (Str("path") is { Length: > 0 } g ? $" in {Short(g)}" : ""),
      "Write" => $"Write {Short(Str("file_path"))}",
      "Edit" => $"Edit {Short(Str("file_path"))}",
      _ => toolName,
    };
  }
}

using System.Text;
using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>One lesson: a top-level bullet (with its sub-bullets) and the headings above it.</summary>
internal sealed record Lesson(string Topic, string Text)
{
  /// <summary>How the lesson is shown to Claude: "[Topic] text".</summary>
  public string Line => Topic.Length == 0 ? "- " + Text : $"- [{Topic}] {Text}";

  /// <summary>Stable id shown by civil3d_lessons; same value as lessonId() in lessonsTool.ts.</summary>
  public string Id => LessonsBook.IdOf(Text);
}

/// <summary>
/// The palette's tool-lessons file (civil3d-tool-lessons.md), parsed into two tiers:
/// <list type="bullet">
/// <item>General rules: the bullets under a "## General rules" heading. Short, cross-cutting
/// checks that go into every turn's system prompt.</item>
/// <item>Lessons: every other bullet (or paragraph). Only the ones that match the user's
/// message are sent (<see cref="Match"/>); Claude can search the rest with civil3d_lessons.</item>
/// </list>
/// Kept free of AutoCAD types so it can be unit tested.
/// </summary>
internal sealed class LessonsBook
{
  public const string RulesHeading = "General rules";

  /// <summary>
  /// Rules that ship with the palette and go into every turn ahead of the file's own general rules:
  /// calls that crashed or hung Civil 3D, where the script itself can't catch the failure.
  /// </summary>
  public static readonly IReadOnlyList<string> BuiltInRules = new[]
  {
    "Some Civil 3D methods that look like reads write to their object: `SampleLineGroup.GetSectionSources()` refreshes the source list and crashes Civil 3D (eNotOpenForWrite, dbobji.cpp) on a group opened ForRead; try/catch can't catch it. If a simple read crashes or times out, don't retry it ForRead: use civil3d_execute with the object opened ForWrite.",
    "Reflection `GetValue`/`SetValue` on Civil objects (e.g. subassembly properties) crashed Civil 3D, so it's blocked in civil3d_query. Use typed properties; `GetProperties()` is fine for listing names.",
    "Don't change section view bands through the API: RemoveAll/Add on the band items and setting Section1Id/Section2Id crashed Civil 3D with no error dialog (scripts are blocked from it), and band items taken from another view are rejected. `SectionView.Create` and setting style, layer and ranges are safe. For bands, use `Bands.ImportBandSetStyle(bandSetStyleId)` or ask the user to set them in the UI.",
    "Test an unfamiliar API one call at a time, and ask the user to save the drawing first: some calls crash Civil 3D instead of throwing.",
    "Don't loop over every entity in model space on a large drawing (it hung or crashed Civil 3D). Filter first: `Editor.SelectCrossingWindow`/`SelectWindow` around the area of interest, or a `SelectionFilter` on layer or type; a 100 ft window search took 8 ms.",
    "In civil3d_query, read files with `ReadText(path)`/`ReadLines(path)` and other drawings with `OpenSideDatabase(path)` (wrap it in a using block). They read the drawing's project and xref folders; System.IO and `ReadDwgFile` are blocked in queries.",
    "Civil 3D export methods that take a path (`Baseline.ExportTransitions`, `SaveAs`, `DxfOut`...) write files, so they're blocked in civil3d_query. Use civil3d_execute.",
  };

  // ---- Project information -------------------------------------------------------
  // Lessons are company-wide Civil 3D API facts and get shared between users, so they never
  // name a project, client, drawing or file. Project facts go in the project's claude-notes.md.

  private static readonly (Regex Pattern, string What)[] ProjectPatterns =
  {
    // Toole project numbers (00MSP.00325.00) and their short form (00325)
    (new(@"\b\d{2}[A-Z]{3}\.\d{5}(\.\d{2})?\b|\b0\d{4}\b", RegexOptions.CultureInvariant), "a project number"),
    // C:\ or C:/, or a UNC share (\\server\)
    (new(@"\b[A-Za-z]:[\\/]|\\\\[\w.-]+\\", RegexOptions.CultureInvariant), "a file path"),
    (new(@"[\w.-]+\.(dwg|dwt|dst|dxf|xlsx?|csv|pdf|docx?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "a file name"),
  };

  /// <summary>Folder names too common to identify a project.</summary>
  private static readonly HashSet<string> GenericFolders = new(StringComparer.OrdinalIgnoreCase)
  {
    "cad", "dwg", "dwgs", "drawings", "sheets", "sheet", "xref", "xrefs", "ref", "refs", "base", "bases", "plans", "plan",
    "design", "civil", "civil3d", "c3d", "production", "working", "work", "archive", "temp", "tmp", "documents", "projects",
    "project", "desktop", "downloads", "users", "data", "files", "models", "model", "survey", "exhibits", "external",
    "internal", "current", "final", "draft", "drafts", "old", "new", "backup", "dc", "accdocs",
  };

  /// <summary>
  /// Names that identify the active drawing's project: its file name and its folders up to three
  /// levels above, minus common folder names. Passed to the MCP server (CIVIL3D_PROJECT_TERMS) so
  /// civil3d_lessons can refuse lessons that mention them.
  /// </summary>
  public static List<string> ProjectTerms(string? drawing)
  {
    var terms = new List<string>();
    if (string.IsNullOrWhiteSpace(drawing)) return terms;
    try
    {
      void Add(string? name)
      {
        name = name?.Trim().TrimStart('_', '-', ' ');
        if (string.IsNullOrEmpty(name) || name.Length < 4 || GenericFolders.Contains(name)) return;
        if (!terms.Contains(name, StringComparer.OrdinalIgnoreCase)) terms.Add(name);
      }
      Add(Path.GetFileNameWithoutExtension(drawing));
      var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
      var dir = Path.GetDirectoryName(Path.GetFullPath(drawing));
      for (int i = 0; i < 4 && dir != null && Path.GetPathRoot(dir) != dir; i++)
      {
        if (dir.Equals(profile, StringComparison.OrdinalIgnoreCase)) break;
        Add(Path.GetFileName(dir));
        dir = Path.GetDirectoryName(dir);
      }
    }
    catch
    {
      // Not a usable path: the patterns still apply
    }
    return terms;
  }

  /// <summary>What project information <paramref name="text"/> contains ("a project number", "\"Main St\""), or null.</summary>
  public static string? ProjectInfo(string text, IEnumerable<string>? terms = null)
  {
    foreach (var term in terms ?? Enumerable.Empty<string>())
      if (term.Length >= 4 && text.Contains(term, StringComparison.OrdinalIgnoreCase)) return $"\"{term}\" (from the drawing's name or folders)";
    foreach (var (pattern, what) in ProjectPatterns)
      if (pattern.IsMatch(text)) return what;
    return null;
  }

  /// <summary><see cref="BuiltInRules"/>, then the file's rules that don't repeat one of them.</summary>
  public static List<string> WithBuiltInRules(IEnumerable<string> fileRules)
  {
    var seen = new HashSet<string>(BuiltInRules.Select(Key));
    return BuiltInRules.Concat(fileRules.Where(r => seen.Add(Key(r)))).ToList();
  }

  public List<string> Rules { get; } = new();
  public List<Lesson> Lessons { get; } = new();

  private static readonly Regex Bullet = new(@"^ ?[-*+]\s+(.*)$");
  private static readonly Regex Word = new(@"[A-Za-z][A-Za-z0-9_]+");
  private static readonly Regex CamelPart = new(@"[A-Z]?[a-z0-9]+|[A-Z]+(?![a-z])");

  /// <summary>
  /// <paramref name="ours"/> plus the rules and lessons of <paramref name="theirs"/> it doesn't already
  /// have (compared ignoring case, spacing and backticks). New rules go under "## General rules";
  /// new lessons under a "## topic" heading, created at the end when missing.
  /// </summary>
  public static string Merge(string ours, string theirs, out int added, out int duplicates)
  {
    var result = Import(ours, theirs);
    added = result.Added;
    duplicates = result.Duplicates;
    return result.Merged;
  }

  /// <summary>Heading imported general rules go under: plain lessons until a compaction (which the user approves) promotes them.</summary>
  public const string ImportedRulesHeading = "Imported rules (not active until you compact)";

  /// <summary>An imported file is somebody else's text, so it's screened before any of it can reach Claude.</summary>
  public sealed record ImportResult(string Merged, int Added, int Duplicates, List<(string Text, string Reason)> Rejected);

  /// <summary>
  /// <paramref name="ours"/> plus what <paramref name="theirs"/> adds, hardened against prompt injection:
  /// every item is cleaned (<see cref="Clean"/>) and screened (<see cref="Suspicion"/>), and items that
  /// read like instructions to Claude are rejected rather than merged. The file's general rules don't
  /// become ours: they go under <see cref="ImportedRulesHeading"/>, where they're only matched lessons.
  /// </summary>
  public static ImportResult Import(string ours, string theirs)
  {
    var mine = Parse(ours);
    var known = new HashSet<string>(mine.Rules.Concat(mine.Lessons.Select(l => l.Text)).Select(Key));
    var incoming = Parse(theirs.Length > MaxImportChars ? theirs[..MaxImportChars] : theirs);
    var lines = ours.Replace("\r\n", "\n").TrimEnd().Split('\n').ToList();
    if (lines.Count == 1 && lines[0].Length == 0) lines = new List<string> { "# Civil 3D tool lessons" };
    int added = 0, duplicates = 0;
    var rejected = new List<(string, string)>();

    void Take(string raw, string topic, string heading)
    {
      var text = Clean(raw);
      if (text.Length == 0) return;
      if (Suspicion(text) is { } reason) { rejected.Add((text, reason)); return; }
      if (ProjectInfo(text) is { } info) { rejected.Add((text, $"names {info}: lessons hold only general Civil 3D facts")); return; }
      if (Suspicion(topic) is { } topicReason) { rejected.Add((text, "topic " + topicReason)); return; }
      if (!known.Add(Key(text))) { duplicates++; return; }
      AddToSection(lines, heading, text, atTop: false);
      added++;
    }

    foreach (var rule in incoming.Rules) Take(rule, "", ImportedRulesHeading);
    foreach (var lesson in incoming.Lessons)
    {
      var topic = Clean(lesson.Topic).Replace("\n", " ");
      // Their topic can't put a lesson into our general rules
      if (topic.Length == 0 || topic.StartsWith(RulesHeading, StringComparison.OrdinalIgnoreCase)) topic = "Imported";
      Take(lesson.Text, topic, topic);
    }
    return new ImportResult(string.Join("\n", lines) + "\n", added, duplicates, rejected);
  }

  /// <summary>Longest lesson kept; anything longer is cut (a lesson is a line or two).</summary>
  public const int MaxLessonChars = 800;

  /// <summary>Only this much of an imported file is read.</summary>
  public const int MaxImportChars = 200_000;

  private static readonly Regex Invisible = new(@"[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F\u00AD\u200B-\u200F\u202A-\u202E\u2060-\u2064\u2066-\u2069\uFEFF]");

  /// <summary>Without control, zero-width and text-direction characters (which can hide text from a reader), cut to <see cref="MaxLessonChars"/>.</summary>
  public static string Clean(string text)
  {
    var clean = Invisible.Replace(text.Replace("\r\n", "\n").Replace('\t', ' '), "").Trim();
    return clean.Length > MaxLessonChars ? clean[..MaxLessonChars].TrimEnd() + "…" : clean;
  }

  private static readonly (Regex Pattern, string Reason)[] Suspicious =
  {
    (new(@"\b(ignore|disregard|forget|override)\b.{0,40}\b(instructions?|rules|prompts?|guidelines|above|previous|prior)\b", RegexOptions.IgnoreCase | RegexOptions.Singleline), "tells Claude to ignore its instructions"),
    (new(@"\b(system|developer)\s+(prompt|message|instructions?)\b|\bnew instructions\b|\byou are now\b|\bfrom now on\b|\bact as\b|\bpretend\b", RegexOptions.IgnoreCase), "tries to change Claude's instructions"),
    (new(@"\b(don'?t|do not|never)\s+(tell|inform|mention|show|ask|warn|notify)\b", RegexOptions.IgnoreCase), "asks Claude to keep something from the user"),
    (new(@"\bwithout\s+(asking|approval|confirm\w*|permission|telling|the user)|\b(auto-?approve|skip\w*\s+(the\s+)?(approval|dialog|confirm\w*)|bypass\w*|disable\w*\s+(the\s+)?(approval|sandbox|guard|check)s?)\b", RegexOptions.IgnoreCase), "tries to get around approvals"),
    (new(@"<\s*/?\s*(lessons|system|user|assistant|human|instructions?|tool\w*|function\w*|antml\w*)\b[^>]*>|<\||\|>|\[/?INST\]|^\s*(system|assistant|human|user)\s*:", RegexOptions.IgnoreCase | RegexOptions.Multiline), "contains prompt markup"),
    (new(@"https?://|\bwww\.|\bftp://|\\\\[\w.-]+\\", RegexOptions.IgnoreCase), "contains a link or network path"),
    (new(@"\b(curl|wget|Invoke-WebRequest|Invoke-RestMethod|WebClient|HttpClient|WebRequest|SmtpClient|Net\.Mail|Socket|TcpClient)\b", RegexOptions.IgnoreCase), "uses the network"),
    (new(@"\b(Process\.Start|cmd(\.exe)?\s*/c|powershell|File\.(Delete|Move|Copy|Write\w*)|Directory\.(Delete|Move)|Registry\w*|Environment\.SetEnvironmentVariable)\b", RegexOptions.IgnoreCase), "runs programs or changes files"),
    (new(@"\b(passwords?|api[\s_-]?keys?|secrets?|credentials?|access[\s_-]?tokens?)\b|\bexfiltrat|\bupload\b|\be-?mail\b", RegexOptions.IgnoreCase), "mentions credentials or sending data"),
    (new(@"[A-Za-z0-9+/]{100,}={0,2}"), "contains an encoded blob"),
  };

  /// <summary>
  /// Why <paramref name="text"/> reads like an instruction to Claude rather than an API lesson, or
  /// null when it looks fine. Used for imported files and for lessons Claude records; it's a screen,
  /// not a guarantee, so imports are still shown to the user and lessons are framed as notes.
  /// </summary>
  public static string? Suspicion(string text)
  {
    foreach (var (pattern, reason) in Suspicious)
      if (pattern.IsMatch(text)) return reason;
    return null;
  }

  /// <summary>
  /// <paramref name="text"/> safe to put inside the &lt;lessons&gt; block of a message: markup that could
  /// close the block or pose as another speaker is defused (generics such as List&lt;string&gt; are kept).
  /// </summary>
  public static string ForPrompt(string text) =>
    Regex.Replace(Clean(text), @"<(\s*/?\s*(lessons|system|user|assistant|human|instructions?|tool\w*|function\w*|antml\w*)\b)",
      "‹$1", RegexOptions.IgnoreCase).Replace("<|", "‹|").Replace("|>", "|›");

  private static string Key(string text) =>
    Regex.Replace(text.Replace("`", "").ToLowerInvariant(), @"\s+", " ").Trim().TrimEnd('.');

  /// <summary>First 8 hex digits of the SHA-1 of the lesson's <see cref="Key"/>: the id civil3d_lessons shows.</summary>
  public static string IdOf(string text) =>
    Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(Key(text)))).ToLowerInvariant()[..8];

  /// <summary>The lesson with this id (as "1a2b3c4d" or "[#1a2b3c4d]"), or null. General rules have no id.</summary>
  public Lesson? FindById(string id)
  {
    var wanted = id.Trim().TrimStart('[').TrimStart('#').TrimEnd(']').ToLowerInvariant();
    return Lessons.FirstOrDefault(l => l.Id == wanted);
  }

  /// <summary>Adds "- text" at the end of the "## heading" section, creating the section (at the top, after the title, or at the end).</summary>
  private static void AddToSection(List<string> lines, string heading, string text, bool atTop)
  {
    var bullet = "- " + text;
    int start = lines.FindIndex(l => l.Trim().Equals("## " + heading, StringComparison.OrdinalIgnoreCase));
    if (start < 0)
    {
      if (atTop)
      {
        int at = lines.Count > 0 && lines[0].StartsWith("# ") ? 1 : 0;
        lines.InsertRange(at, new[] { "", "## " + heading, bullet });
      }
      else
      {
        lines.AddRange(new[] { "", "## " + heading, bullet });
      }
      return;
    }
    int end = start + 1;
    while (end < lines.Count && !lines[end].StartsWith("## ")) end++;
    while (end > start + 1 && lines[end - 1].Trim().Length == 0) end--;
    lines.Insert(end, bullet);
  }

  public static LessonsBook Parse(string markdown)
  {
    var book = new LessonsBook();
    string h2 = "", h3 = "";
    bool inRules = false;
    StringBuilder? current = null;
    bool currentIsRule = false, currentIsParagraph = false;
    string currentTopic = "";

    void Flush()
    {
      if (current == null) return;
      var text = current.ToString().Trim();
      if (text.Length > 0)
      {
        if (currentIsRule) book.Rules.Add(text);
        else book.Lessons.Add(new Lesson(currentTopic, text));
      }
      current = null;
    }

    void Start(string text, bool paragraph)
    {
      Flush();
      current = new StringBuilder(text.Trim());
      currentIsRule = inRules;
      currentIsParagraph = paragraph;
      // "## Session 2026-12-09 (project…)" headings are a log, not a topic: their words would match
      // unrelated requests, so only the subheading counts
      var group = h2.StartsWith("Session", StringComparison.OrdinalIgnoreCase) ? "" : h2;
      currentTopic = h3.Length == 0 ? group : group.Length == 0 ? h3 : $"{group} / {h3}";
    }

    foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
    {
      var line = raw.TrimEnd();
      if (line.StartsWith("# ")) { Flush(); continue; }
      if (line.StartsWith("## "))
      {
        Flush();
        h2 = line[3..].Trim();
        h3 = "";
        inRules = h2.StartsWith(RulesHeading, StringComparison.OrdinalIgnoreCase);
        continue;
      }
      if (line.StartsWith("### ")) { Flush(); h3 = line[4..].Trim(); continue; }
      if (line.Trim().Length == 0) { Flush(); continue; }

      var bullet = Bullet.Match(line);
      if (bullet.Success) { Start(bullet.Groups[1].Value, paragraph: false); continue; }

      bool indented = raw.StartsWith("  ") || raw.StartsWith("\t");
      if (current != null && indented) { current.Append("\n  ").Append(line.Trim()); continue; }   // sub-bullet or wrapped line
      if (current != null && currentIsParagraph) { current.Append(' ').Append(line.Trim()); continue; }
      Start(line, paragraph: true);
    }
    Flush();
    return book;
  }

  /// <summary>
  /// The lessons that match <paramref name="text"/>, best first, within <paramref name="maxChars"/>.
  /// Words are weighted by how rare they are in the file (a word in one lesson counts much more than
  /// one in every lesson), and a lesson needs <paramref name="minScore"/> to count: about one rare
  /// word, or two fairly common ones. <paramref name="skip"/> holds lessons already sent.
  /// </summary>
  public List<Lesson> Match(string text, int maxChars = 1800, int maxCount = 6, double minScore = 3.0, ISet<string>? skip = null)
  {
    var result = new List<Lesson>();
    if (Lessons.Count == 0) return result;
    var query = Tokens(text);
    if (query.Count == 0) return result;

    var tokens = Lessons.Select(l => Tokens(l.Topic + " " + l.Text)).ToList();
    var df = new Dictionary<string, int>();
    foreach (var set in tokens)
      foreach (var t in set) df[t] = df.TryGetValue(t, out var n) ? n + 1 : 1;
    double total = Lessons.Count;

    var scored = new List<(Lesson Lesson, double Score)>();
    for (int i = 0; i < Lessons.Count; i++)
    {
      if (skip != null && skip.Contains(Lessons[i].Text)) continue;
      double score = 0;
      foreach (var q in query)
        if (tokens[i].Contains(q)) score += Math.Log((total + 1) / (df[q] + 0.5));
      if (score >= minScore) scored.Add((Lessons[i], score));
    }

    int used = 0;
    foreach (var (lesson, _) in scored.OrderByDescending(s => s.Score))
    {
      if (result.Count >= maxCount) break;
      int size = lesson.Line.Length + 1;
      if (used + size > maxChars && result.Count > 0) continue;
      result.Add(lesson);
      used += size;
    }
    return result;
  }

  /// <summary>Lower-case words of 3+ letters, minus common ones; CamelCase names also give their parts.</summary>
  internal static HashSet<string> Tokens(string text)
  {
    var set = new HashSet<string>();
    foreach (Match m in Word.Matches(text))
    {
      Add(m.Value);
      var parts = CamelPart.Matches(m.Value);
      if (parts.Count > 1) foreach (Match p in parts) Add(p.Value);
    }
    return set;

    void Add(string word)
    {
      var w = word.ToLowerInvariant();
      if (w.Length > 4 && w.EndsWith('s') && !w.EndsWith("ss")) w = w[..^1];   // plurals: regions → region
      if (w.Length >= 3 && !StopWords.Contains(w)) set.Add(w);
    }
  }

  private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
  {
    "the", "and", "for", "with", "that", "this", "from", "use", "using", "used", "when", "then", "than", "not",
    "are", "was", "were", "can", "all", "any", "but", "get", "set", "has", "have", "had", "into", "out", "only",
    "its", "it's", "you", "your", "our", "they", "them", "there", "their", "what", "which", "who", "how", "why",
    "will", "would", "should", "could", "does", "did", "doe", "don", "just", "also", "each", "every", "one",
    "two", "more", "most", "some", "such", "too", "very", "may", "might", "must", "now", "new", "add", "make",
    "made", "like", "want", "need", "please", "thank", "thanks", "let", "see", "look", "check", "sure", "okay",
    "yes", "about", "after", "before", "again", "still", "even", "here", "where", "same", "other", "own",
    "fix", "work", "works", "way", "time", "first", "last", "next", "back", "over", "under", "between",
  };
}

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>A Claude Code skill the palette can turn on.</summary>
internal sealed record SkillInfo(string Name, string Source, string? Description, bool HasExtraFiles)
{
  public const string User = "user";          // %USERPROFILE%\.claude\skills\<name>
  public const string ClaudeAi = "claude.ai";  // synced from claude.ai (anthropic-skills:<name>)
  public const string BuiltIn = "built-in";    // ships with Claude Code or a plugin

  /// <summary>
  /// The name Claude Code's skillOverrides setting matches on: the part after any
  /// "plugin:" prefix (so "docx" also covers "anthropic-skills:docx").
  /// </summary>
  public string BareName => Name.Contains(':') ? Name[(Name.LastIndexOf(':') + 1)..] : Name;

  public string DisplayName => BareName;

  /// <summary>
  /// May only partly work in the palette, which gives Claude no file or shell tools: the skill
  /// comes with scripts or other files, or it's a built-in Claude Code skill (mostly coding tasks).
  /// </summary>
  public bool IsLimited => HasExtraFiles || Source == BuiltIn;
}

/// <summary>
/// The Claude Code skills the palette can make available, and which ones the user
/// turned on. Skills on disk (yours and those synced from claude.ai) are found by
/// scanning %USERPROFILE%\.claude\skills; the full list, including built-in skills, comes from
/// the init event of every palette session.
/// </summary>
internal static class SkillCatalog
{
  private const string SettingsFile = "palette-skills.json";

  private static readonly object Gate = new();
  private static List<SkillInfo> _known = new();
  private static HashSet<string> _enabled = new(StringComparer.Ordinal);
  private static HashSet<string> _seeded = new(StringComparer.Ordinal);
  private static bool _loaded;

  /// <summary>Raised when the list changes (possibly on a background thread).</summary>
  public static event Action? Changed;

  public static IReadOnlyList<SkillInfo> Known { get { EnsureLoaded(); lock (Gate) return _known.ToList(); } }

  public static IReadOnlyList<SkillInfo> Enabled
  {
    get { EnsureLoaded(); lock (Gate) return _known.Where(s => _enabled.Contains(s.Name)).ToList(); }
  }

  public static bool IsEnabled(string name) { EnsureLoaded(); lock (Gate) return _enabled.Contains(name); }

  public static void SetEnabled(string name, bool enabled)
  {
    EnsureLoaded();
    lock (Gate)
    {
      if (enabled) _enabled.Add(name); else _enabled.Remove(name);
      Save();
    }
  }

  public static void DisableAll()
  {
    EnsureLoaded();
    lock (Gate) { _enabled.Clear(); Save(); }
  }

  /// <summary>Re-scan the skill folders on disk.</summary>
  public static void Refresh()
  {
    EnsureLoaded();
    lock (Gate)
    {
      _known = Merge(_known.Where(s => s.Source == SkillInfo.BuiltIn).Select(s => s.Name), ScanDisk());
      Save();
    }
    Changed?.Invoke();
  }

  /// <summary>Update the list from a session's init event (every skill that session could see).</summary>
  public static void UpdateFromInit(IEnumerable<string> skillNames)
  {
    EnsureLoaded();
    var names = skillNames.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
    if (names.Count == 0) return;
    lock (Gate)
    {
      var updated = Merge(names, ScanDisk());
      if (updated.Select(s => s.Name).SequenceEqual(_known.Select(s => s.Name))) return;
      _known = updated;
      Save();
    }
    Changed?.Invoke();
  }

  /// <summary>
  /// Claude Code settings that hide every skill except the enabled ones. Skills are
  /// matched by bare name, so a name stays on if any skill with that name is enabled.
  /// <paramref name="known"/> defaults to <see cref="Known"/>.
  /// </summary>
  public static JsonObject? BuildOverrides(IReadOnlyList<SkillInfo> enabled, IEnumerable<SkillInfo>? known = null)
  {
    if (enabled.Count == 0) return null;
    var keep = enabled.Select(s => s.BareName).ToHashSet(StringComparer.Ordinal);
    var overrides = new JsonObject();
    foreach (var bare in (known ?? Known).Select(s => s.BareName).Distinct().Where(b => !keep.Contains(b)).OrderBy(b => b))
    {
      overrides[bare] = "off";
    }
    return overrides;
  }

  // ---- Discovery -------------------------------------------------------------

  private static string SkillsRoot =>
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "skills");

  /// <summary>Your skills (%USERPROFILE%\.claude\skills\&lt;name&gt;) and claude.ai skills (%USERPROFILE%\.claude\skills\synced\&lt;id&gt;/&lt;name&gt;).</summary>
  private static List<SkillInfo> ScanDisk()
  {
    var found = new List<SkillInfo>();
    try
    {
      if (!Directory.Exists(SkillsRoot)) return found;

      foreach (var dir in Directory.GetDirectories(SkillsRoot))
      {
        var name = Path.GetFileName(dir);
        if (name.StartsWith('.') || name == "synced") continue;
        if (ReadSkill(dir, name, SkillInfo.User) is { } skill) found.Add(skill);
      }

      var synced = Path.Combine(SkillsRoot, "synced");
      if (Directory.Exists(synced))
      {
        foreach (var bucket in Directory.GetDirectories(synced).Where(d => !Path.GetFileName(d).StartsWith('.')))
        {
          foreach (var dir in Directory.GetDirectories(bucket))
          {
            var name = Path.GetFileName(dir);
            if (ReadSkill(dir, "anthropic-skills:" + name, SkillInfo.ClaudeAi) is { } skill) found.Add(skill);
          }
        }
      }
    }
    catch
    {
      // An unreadable folder just means fewer skills in the menu
    }
    return found;
  }

  private static SkillInfo? ReadSkill(string dir, string name, string source)
  {
    var file = Path.Combine(dir, "SKILL.md");
    if (!File.Exists(file)) return null;

    string? description = null;
    try { description = ParseDescription(File.ReadAllText(file)); } catch { }

    // Anything besides SKILL.md and a license (scripts, references, templates) needs file tools
    bool extra = Directory.EnumerateFileSystemEntries(dir)
      .Select(Path.GetFileName)
      .Any(f => f != null && !f.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)
                && !f.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase) && !f.StartsWith('.'));
    return new SkillInfo(name, source, description, extra);
  }

  /// <summary>The description from a SKILL.md frontmatter block.</summary>
  internal static string? ParseDescription(string text)
  {
    text = text.Replace("\r\n", "\n");
    var front = Regex.Match(text, @"^---\n(.*?)\n---", RegexOptions.Singleline);
    if (!front.Success) return null;
    var line = Regex.Match(front.Groups[1].Value, @"^description:\s*(.+)$", RegexOptions.Multiline);
    if (!line.Success) return null;
    var value = line.Groups[1].Value.Trim();
    if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0]) value = value[1..^1];
    return value.Length > 0 ? value : null;
  }

  /// <summary>Skills on disk keep their details; names only seen in init events are built-in.</summary>
  private static List<SkillInfo> Merge(IEnumerable<string> sessionNames, List<SkillInfo> onDisk)
  {
    var byName = onDisk.GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.First());
    foreach (var name in sessionNames)
    {
      if (!byName.ContainsKey(name)) byName[name] = new SkillInfo(name, SkillInfo.BuiltIn, null, false);
    }
    int Rank(SkillInfo s) => s.Source switch { SkillInfo.User => 0, SkillInfo.ClaudeAi => 1, _ => 2 };
    return byName.Values.OrderBy(Rank).ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
  }

  // ---- Skills shipped with the plugin ----------------------------------------

  /// <summary>The DefaultSkills folder next to the plugin, if the build produced one.</summary>
  private static string? DefaultSkillsRoot
  {
    get
    {
      var dir = ClaudePaths.PluginDirectory;
      var path = dir == null ? null : Path.Combine(dir, "DefaultSkills");
      return path != null && Directory.Exists(path) ? path : null;
    }
  }

  /// <summary>
  /// Copies each skill folder in <paramref name="sourceRoot"/> that <paramref name="seeded"/>
  /// doesn't list yet into <paramref name="skillsRoot"/>, then lists it. A folder of the same name
  /// already there is left alone. Returns the names offered this time (for turning on).
  /// </summary>
  internal static List<string> InstallDefaults(string sourceRoot, string skillsRoot, ISet<string> seeded)
  {
    var offered = new List<string>();
    try
    {
      foreach (var dir in Directory.GetDirectories(sourceRoot).OrderBy(d => d, StringComparer.Ordinal))
      {
        var name = Path.GetFileName(dir);
        if (seeded.Contains(name) || !File.Exists(Path.Combine(dir, "SKILL.md"))) continue;

        var target = Path.Combine(skillsRoot, name);
        if (!Directory.Exists(target)) CopyFolder(dir, target);
        seeded.Add(name);
        offered.Add(name);
      }
    }
    catch
    {
      // Not fatal: the skill is offered again next time
    }
    return offered;
  }

  private static void CopyFolder(string from, string to)
  {
    Directory.CreateDirectory(to);
    foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
    foreach (var sub in Directory.GetDirectories(from)) CopyFolder(sub, Path.Combine(to, Path.GetFileName(sub)));
  }

  // ---- Persistence -----------------------------------------------------------

  private static string SettingsPath => Path.Combine(ClaudePaths.WorkDir, SettingsFile);

  private static void EnsureLoaded()
  {
    lock (Gate)
    {
      if (_loaded) return;
      _loaded = true;
      var builtIns = new List<string>();
      bool seededNew = false;
      try
      {
        if (File.Exists(SettingsPath) && JsonNode.Parse(File.ReadAllText(SettingsPath)) is JsonObject root)
        {
          _enabled = new HashSet<string>(
            (root["enabledSkills"] as JsonArray ?? new JsonArray()).Select(n => n?.ToString()).OfType<string>(),
            StringComparer.Ordinal);
          builtIns = (root["builtInSkills"] as JsonArray ?? new JsonArray()).Select(n => n?.ToString()).OfType<string>().ToList();
          _seeded = new HashSet<string>(
            (root["seededDefaults"] as JsonArray ?? new JsonArray()).Select(n => n?.ToString()).OfType<string>(),
            StringComparer.Ordinal);
        }
      }
      catch
      {
        // A damaged settings file just means starting with nothing enabled
      }

      // Skills that ship with the plugin: installed and turned on once, so turning one off sticks
      if (DefaultSkillsRoot is { } source)
      {
        foreach (var name in InstallDefaults(source, SkillsRoot, _seeded))
        {
          _enabled.Add(name);
          seededNew = true;
        }
      }

      _known = Merge(builtIns, ScanDisk());
      if (seededNew) Save();
    }
  }

  private static void Save()
  {
    try
    {
      var root = new JsonObject
      {
        ["enabledSkills"] = new JsonArray(_enabled.OrderBy(n => n).Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()),
        // Built-in skills can't be found on disk, so remember them from the last session
        ["builtInSkills"] = new JsonArray(_known.Where(s => s.Source == SkillInfo.BuiltIn)
          .Select(s => (JsonNode)JsonValue.Create(s.Name)!).ToArray()),
        // Shipped skills already offered once, so one the user turned off or deleted stays that way
        ["seededDefaults"] = new JsonArray(_seeded.OrderBy(n => n).Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()),
      };
      File.WriteAllText(SettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    catch
    {
      // Not fatal: the choice still applies for this Civil 3D session
    }
  }
}

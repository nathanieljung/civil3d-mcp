using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using App = Autodesk.AutoCAD.ApplicationServices.Application;
using Turn = Civil3DMcpPlugin.ConversationLog.Turn;

namespace Civil3DMcpPlugin;

/// <summary>
/// Settings > Appearance: the palette's theme, text size and density, and custom skins.
/// <list type="bullet">
/// <item>By default the palette matches Civil 3D, following COLORTHEME (0 = dark, 1 = light) as it
/// changes, in Autodesk's current UI colors.</item>
/// <item>Skins are JSON files (see <see cref="SkinFile"/>) in a personal folder and, optionally, a
/// shared team folder. Both are watched: saving a skin file restyles the palette right away.</item>
/// <item>"Design a skin with Claude" asks Claude for a skin; a reply that contains one gets a
/// "Use this skin" link, which saves it to the personal folder and switches to it.</item>
/// </list>
/// </summary>
internal sealed class AppearanceFeature : IPaletteFeature, ISettingsProvider
{
  private static readonly (ThemeChoice Choice, string Label, string Hint)[] Choices =
  {
    (ThemeChoice.MatchCivil3D, "Match Civil 3D", "Autodesk dark or light, switching when Civil 3D's color theme does. (Default)"),
    (ThemeChoice.AutodeskDark, "Autodesk dark", "Autodesk's dark palette and dialog colors."),
    (ThemeChoice.AutodeskLight, "Autodesk light", "The same layout in Autodesk's light colors."),
    (ThemeChoice.Classic, "Classic", "The palette's original Windows look."),
  };

  private static readonly (int Offset, string Label)[] TextSizes = { (-1, "Smaller"), (0, "Default"), (1, "Larger"), (2, "Largest") };

  private const string SettingsFile = "palette-appearance.json";
  private const string SkinActionKey = "appearance.skin";

  private ThemeChoice _choice = ThemeChoice.MatchCivil3D;
  private string? _skin;          // a custom skin's name, instead of _choice
  private int _sizeOffset;        // points added to the theme's font sizes
  private bool _compact;
  private string? _sharedFolder;

  /// <summary>
  /// Draw the conversation in the classic RichTextBox instead of the WebView2 page. Read when the
  /// palette opens, so a change takes effect the next time Civil 3D starts.
  /// </summary>
  public static bool ClassicConversation { get; private set; }

  private readonly Dictionary<string, (string Path, SkinFile.Result Result)> _skins = new(StringComparer.OrdinalIgnoreCase);
  private readonly List<FileSystemWatcher> _watchers = new();
  private System.Threading.Timer? _reloadTimer;
  private ClaudePaletteControl? _palette;

  /// <summary>Before the palette's other features, so they start in the right theme.</summary>
  public int Order => 1;

  public int SettingsOrder => 2;

  private static string PersonalFolder => Path.Combine(ClaudePaths.WorkDir, "skins");

  public void OnPluginLoaded()
  {
    Load();
    ReloadSkins();
    WatchFolders();
    Apply();
    // Civil 3D's theme can change while it runs (OPTIONS > Display > Color theme)
    App.SystemVariableChanged += (_, e) =>
    {
      if (string.Equals(e.Name, "COLORTHEME", StringComparison.OrdinalIgnoreCase) && _skin == null && _choice == ThemeChoice.MatchCivil3D)
        UiThread.Post(Apply);
    };
  }

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    palette.Conversation.TurnEnded += OnTurnEnded;
  }

  public IEnumerable<SlashCommand> SlashCommands => new[]
  {
    new SlashCommand("font", "Make the palette's text bigger or smaller", FontCommand)
    {
      ArgumentHint = "[bigger|smaller|reset]",
      Choices = SlashChoice.FirstArg("bigger|One step bigger", "smaller|One step smaller", "reset|Normal size"),
      Preview = args => FontPreview(args),
      NeedsIdle = false,
    },
  };

  private const int MinSize = -1, MaxSize = 2;   // the same range as Settings > Appearance

  /// <summary>The text size offset a /font argument leads to, or null when it isn't one.</summary>
  internal static int? FontTarget(int current, string args) => args.Trim().ToLowerInvariant() switch
  {
    "" => null,
    "bigger" or "larger" or "+" or "up" => Math.Min(MaxSize, current + 1),
    "smaller" or "-" or "down" => Math.Max(MinSize, current - 1),
    "reset" or "default" or "normal" => 0,
    _ => null,
  };

  private string FontPreview(string args)
  {
    if (args.Length == 0) return $"Text size is {(_sizeOffset == 0 ? "normal" : (_sizeOffset > 0 ? "+" : "") + _sizeOffset + " pt")}. Type bigger, smaller or reset.";
    return FontTarget(_sizeOffset, args) is { } target
      ? (target == _sizeOffset ? "Already at the " + (target == 0 ? "normal size." : "limit.") : $"Set the text size to {(target == 0 ? "normal" : (target > 0 ? "+" : "") + target + " pt")}.")
      : $"\"{args}\" is not a size change. Type bigger, smaller or reset.";
  }

  private void FontCommand(string args)
  {
    if (args.Length == 0) { _palette?.AppendInfo(FontPreview("")); return; }
    if (FontTarget(_sizeOffset, args) is not { } target) { _palette?.AppendError(FontPreview(args)); return; }
    if (target == _sizeOffset) { _palette?.AppendInfo(FontPreview(args)); return; }
    _sizeOffset = target;
    Save();
    Apply();
  }

  // ---- The effective theme ------------------------------------------------------

  /// <summary>The chosen theme or skin, with the text size and density applied.</summary>
  private PaletteTheme Effective()
  {
    var theme = _skin != null && _skins.TryGetValue(_skin, out var skin) && skin.Result.Theme is { } custom
      ? custom
      : Theme.For(_choice, CivilIsDark());
    return theme with
    {
      FontSize = Math.Max(6, theme.FontSize + _sizeOffset),
      CodeFontSize = Math.Max(6, theme.CodeFontSize + _sizeOffset),
      Compact = _compact,
    };
  }

  private void Apply() => Theme.Set(Effective());

  /// <summary>COLORTHEME: 0 = dark (Civil 3D's default), 1 = light.</summary>
  private static bool CivilIsDark()
  {
    try { return Convert.ToInt32(App.GetSystemVariable("COLORTHEME")) == 0; }
    catch { return true; }
  }

  // ---- Skin files ----------------------------------------------------------------

  private IEnumerable<string> Folders()
  {
    yield return PersonalFolder;
    if (!string.IsNullOrWhiteSpace(_sharedFolder)) yield return _sharedFolder!;
  }

  /// <summary>Read every skin file. A personal skin wins over a shared one with the same name.</summary>
  private void ReloadSkins()
  {
    _skins.Clear();
    try { Directory.CreateDirectory(PersonalFolder); } catch { }
    foreach (var folder in Folders().Reverse())
    {
      string[] files;
      try { files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : Array.Empty<string>(); }
      catch { continue; }
      foreach (var file in files)
      {
        SkinFile.Result result;
        try { result = SkinFile.Parse(File.ReadAllText(file), Path.GetFileNameWithoutExtension(file)); }
        catch (Exception ex) { result = new SkinFile.Result(null, new[] { ex.Message }); }
        var name = result.Theme?.Name ?? Path.GetFileNameWithoutExtension(file);
        _skins[name] = (file, result);
      }
    }
  }

  private void WatchFolders()
  {
    foreach (var w in _watchers) w.Dispose();
    _watchers.Clear();
    foreach (var folder in Folders())
    {
      try
      {
        if (!Directory.Exists(folder)) continue;
        var watcher = new FileSystemWatcher(folder, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
        FileSystemEventHandler changed = (_, _) => ScheduleReload();
        watcher.Changed += changed;
        watcher.Created += changed;
        watcher.Deleted += changed;
        watcher.Renamed += (_, _) => ScheduleReload();
        watcher.EnableRaisingEvents = true;
        _watchers.Add(watcher);
      }
      catch (Exception ex)
      {
        PluginLog.Write($"Can't watch skins folder {folder}: {ex.Message}");
      }
    }
  }

  /// <summary>Editors save in several writes: reload once things settle.</summary>
  private void ScheduleReload()
  {
    _reloadTimer ??= new System.Threading.Timer(_ => UiThread.Post(() => { ReloadSkins(); Apply(); }));
    _reloadTimer.Change(400, Timeout.Infinite);
  }

  /// <summary>Save a skin to the personal folder and switch to it.</summary>
  private void UseSkin(string json)
  {
    var result = SkinFile.Parse(json);
    if (result.Theme == null)
    {
      _palette?.AppendError("That skin couldn't be used: " + string.Join(" ", result.Problems));
      return;
    }
    var path = Path.Combine(PersonalFolder, SkinFile.FileName(result.Theme.Name));
    try
    {
      Directory.CreateDirectory(PersonalFolder);
      File.WriteAllText(path, json);
    }
    catch (Exception ex)
    {
      _palette?.AppendError($"Couldn't save the skin: {ex.Message}");
      return;
    }
    _skins[result.Theme.Name] = (path, result);
    _skin = result.Theme.Name;
    Save();
    Apply();
    var note = result.Problems.Count > 0 ? " (" + string.Join(" ", result.Problems) + ")" : "";
    _palette?.AppendInfo($"Using the \"{result.Theme.Name}\" skin, saved to {path}. Settings > Appearance switches back.{note}");
  }

  // ---- Claude designs a skin --------------------------------------------------------

  private void DesignWithClaude(IWin32Window owner)
  {
    if (_palette == null) return;
    if (_palette.IsBusy)
    {
      MessageBox.Show(owner, "Claude is busy. Try again when it's done.", "Design a skin", MessageBoxButtons.OK, MessageBoxIcon.Information);
      return;
    }
    var description = AskDescription(owner);
    if (string.IsNullOrWhiteSpace(description)) return;
    _palette.Send(DesignPrompt(description), "Design a palette skin: " + description);
  }

  private static string DesignPrompt(string description)
  {
    var keys = new StringBuilder();
    foreach (var (key, what) in SkinFile.ColorKeys) keys.Append($"\n- {key}: {what}");
    return
      "Design a color skin for this Claude palette in Civil 3D. Don't use any tools. The user wants: " + description + "\n\n" +
      "Reply with one short sentence about the design, then the skin as a single ```json code block in this format:\n" +
      "{ \"name\": \"Short name\", \"base\": \"Autodesk dark\" or \"Autodesk light\", \"dark\": true or false,\n" +
      "  \"colors\": { \"background\": \"#RRGGBB\", ... },\n" +
      "  \"fonts\": { \"ui\": \"Artifakt Element\", \"uiSize\": 9, \"code\": \"Cascadia Mono\", \"codeSize\": 9 } }\n\n" +
      "Colors you can set (anything left out comes from the base):" + keys + "\n\n" +
      "Keep all text readable: at least 4.5:1 contrast against background, panel, field and chip colors. " +
      "Fonts are optional; use only fonts that come with Windows or Civil 3D (Segoe UI, Artifakt Element, Calibri, " +
      "Cascadia Mono, Consolas). The user switches to the skin with a link under your reply.";
  }

  private static string? AskDescription(IWin32Window owner)
  {
    using var form = new Form
    {
      Text = "Design a skin with Claude",
      FormBorderStyle = FormBorderStyle.FixedDialog,
      StartPosition = FormStartPosition.CenterParent,
      MinimizeBox = false,
      MaximizeBox = false,
      ShowInTaskbar = false,
      ClientSize = new Size(420, 150),
    };
    var label = new Label
    {
      Text = "Describe the look you want (e.g. \"our blue plan-set colors, high contrast\" or \"warm, easy on the eyes at night\"):",
      Location = new Point(12, 12), Size = new Size(396, 36),
    };
    var box = new TextBox { Location = new Point(12, 54), Width = 396 };
    var ok = new Button { Text = "Ask Claude", DialogResult = DialogResult.OK, Location = new Point(312, 108), Size = new Size(96, 26) };
    var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(208, 108), Size = new Size(96, 26) };
    form.Controls.AddRange(new Control[] { label, box, ok, cancel });
    form.AcceptButton = ok;
    form.CancelButton = cancel;
    DialogTheme.Apply(form);
    return form.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
  }

  /// <summary>A reply with a skin in it gets a "Use this skin" link.</summary>
  private void OnTurnEnded(Turn turn)
  {
    if (_palette == null) return;
    var json = SkinFile.FindInReply(turn.TextShown);
    if (json == null || !SkinFile.Parse(json).Ok) return;
    turn.Data[SkinActionKey] = json;
    _palette.Conversation.AddAction(turn, "Use this skin", t =>
    {
      if (t.Data.TryGetValue(SkinActionKey, out var value) && value is string skinJson) UseSkin(skinJson);
    });
  }

  /// <summary>Write the current theme as a new skin file to edit, and show it in Explorer.</summary>
  private void NewSkinFromCurrent()
  {
    var theme = Effective();
    var baseName = theme.Name is "Autodesk dark" or "Autodesk light" or "Classic" ? theme.Name : (theme.IsDark ? "Autodesk dark" : "Autodesk light");
    string name = "My skin";
    for (int i = 2; _skins.ContainsKey(name) || File.Exists(Path.Combine(PersonalFolder, SkinFile.FileName(name))); i++) name = $"My skin {i}";
    var path = Path.Combine(PersonalFolder, SkinFile.FileName(name));
    try
    {
      Directory.CreateDirectory(PersonalFolder);
      // The text size offset isn't part of a skin
      File.WriteAllText(path, SkinFile.Serialize(theme with { Name = name, FontSize = theme.FontSize - _sizeOffset, CodeFontSize = theme.CodeFontSize - _sizeOffset }, baseName));
      Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }
    catch (Exception ex)
    {
      MessageBox.Show($"Couldn't create the skin file: {ex.Message}", "New skin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
  }

  // ---- Settings --------------------------------------------------------------

  public SettingsSection CreateSettings()
  {
    ReloadSkins();
    var panel = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    Label Hint(string text, int left = 18) => new()
    {
      Text = text, AutoSize = true, MaximumSize = new Size(380 - left, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(left, 0, 0, 4),
    };

    panel.Controls.Add(new Label { Text = "Theme:", AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
    var themeButtons = new List<(RadioButton Button, ThemeChoice Choice, string? Skin)>();
    foreach (var (choice, label, hint) in Choices)
    {
      var radio = new RadioButton { Text = label, AutoSize = true, Checked = _skin == null && choice == _choice, Margin = new Padding(0, 2, 0, 0) };
      panel.Controls.Add(radio);
      panel.Controls.Add(Hint(hint));
      themeButtons.Add((radio, choice, null));
    }
    foreach (var (name, (path, result)) in _skins.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
    {
      bool shared = !path.StartsWith(PersonalFolder, StringComparison.OrdinalIgnoreCase);
      var radio = new RadioButton
      {
        Text = name + (shared ? "  (shared)" : ""), AutoSize = true, Enabled = result.Ok,
        Checked = string.Equals(_skin, name, StringComparison.OrdinalIgnoreCase), Margin = new Padding(0, 2, 0, 0),
      };
      panel.Controls.Add(radio);
      panel.Controls.Add(Hint(result.Problems.Count == 0 ? $"Custom skin: {Path.GetFileName(path)}" : string.Join(" ", result.Problems)));
      themeButtons.Add((radio, ThemeChoice.MatchCivil3D, name));
    }
    if (!Fonts.IsInstalled("Artifakt Element"))
      panel.Controls.Add(Hint("Autodesk's UI font (Artifakt Element) isn't installed, so the Autodesk themes use Segoe UI.", 0));

    // Text size and density
    var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 8, 0, 4) };
    var sizeBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, Margin = new Padding(0, 0, 0, 4) };
    foreach (var (_, label) in TextSizes) sizeBox.Items.Add(label);
    sizeBox.SelectedIndex = Math.Max(0, Array.FindIndex(TextSizes, s => s.Offset == _sizeOffset));
    var densityBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, Margin = new Padding(0, 0, 0, 4) };
    densityBox.Items.AddRange(new object[] { "Comfortable", "Compact" });
    densityBox.SelectedIndex = _compact ? 1 : 0;
    Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 4, 12, 0) };
    grid.Controls.Add(Caption("Text size:"), 0, 0);
    grid.Controls.Add(sizeBox, 1, 0);
    grid.Controls.Add(Caption("Density:"), 0, 1);
    grid.Controls.Add(densityBox, 1, 1);
    panel.Controls.Add(grid);

    var classic = new CheckBox { Text = "Classic conversation view", AutoSize = true, Checked = ClassicConversation, Margin = new Padding(0, 4, 0, 0) };
    panel.Controls.Add(classic);
    panel.Controls.Add(Hint("The conversation as plain rich text, as before the new view. Use it if the new view misbehaves. Takes effect when Civil 3D restarts."));

    // Skins: folder, a starting file, Claude
    var links = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 6, 0, 2) };
    LinkLabel Link(string text, Action<Control> act)
    {
      var link = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(0, 0, 14, 4) };
      link.LinkClicked += (_, _) => act(link);
      return link;
    }
    links.Controls.Add(Link("Open my skins folder", _ =>
    {
      try { Directory.CreateDirectory(PersonalFolder); Process.Start(new ProcessStartInfo("explorer.exe", $"\"{PersonalFolder}\"") { UseShellExecute = true }); }
      catch (Exception ex) { MessageBox.Show(ex.Message, "Skins folder"); }
    }));
    links.Controls.Add(Link("New skin from current theme", _ => NewSkinFromCurrent()));
    links.Controls.Add(Link("Design a skin with Claude…", link =>
    {
      // Close Settings first (the request goes to the palette), then ask once it has closed
      link.FindForm()?.Close();
      if (_palette != null) _palette.BeginInvoke(() => DesignWithClaude(_palette));
    }));
    panel.Controls.Add(links);
    panel.Controls.Add(Hint("Skins are JSON files; saving one restyles the palette right away. A skin's name appears above once its file is in a skins folder.", 0));

    // Shared team folder
    panel.Controls.Add(new Label { Text = "Shared skins folder (optional):", AutoSize = true, Margin = new Padding(0, 8, 0, 2) });
    var sharedRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
    var sharedBox = new TextBox { Width = 300, Text = _sharedFolder ?? "", Margin = new Padding(0, 0, 6, 0) };
    var browse = new Button { Text = "Browse…", AutoSize = true, Height = 24 };
    browse.Click += (_, _) =>
    {
      using var dialog = new FolderBrowserDialog { Description = "Folder with your team's palette skins", UseDescriptionForTitle = true, SelectedPath = sharedBox.Text };
      if (dialog.ShowDialog(browse.FindForm()) == DialogResult.OK) sharedBox.Text = dialog.SelectedPath;
    };
    sharedRow.Controls.Add(sharedBox);
    sharedRow.Controls.Add(browse);
    panel.Controls.Add(sharedRow);
    panel.Controls.Add(Hint("A network or Teams folder everyone can read, so the whole team can pick the same skins.", 0));

    return new SettingsSection
    {
      Title = "Appearance",
      Content = panel,
      Validate = () =>
      {
        var folder = sharedBox.Text.Trim();
        return folder.Length > 0 && !Directory.Exists(folder) ? $"The shared skins folder doesn't exist: {folder}" : null;
      },
      Apply = () =>
      {
        var picked = themeButtons.FirstOrDefault(b => b.Button.Checked);
        if (picked.Button != null) { _choice = picked.Choice; _skin = picked.Skin; }
        _sizeOffset = TextSizes[Math.Max(0, sizeBox.SelectedIndex)].Offset;
        _compact = densityBox.SelectedIndex == 1;
        if (classic.Checked != ClassicConversation)
        {
          ClassicConversation = classic.Checked;
          _palette?.AppendInfo($"The {(ClassicConversation ? "classic" : "new")} conversation view starts the next time Civil 3D does.");
        }
        var folder = sharedBox.Text.Trim();
        bool folderChanged = !string.Equals(folder, _sharedFolder ?? "", StringComparison.OrdinalIgnoreCase);
        _sharedFolder = folder.Length > 0 ? folder : null;
        Save();
        if (folderChanged) { ReloadSkins(); WatchFolders(); }
        Apply();
      },
    };
  }

  // ---- Persistence -----------------------------------------------------------

  private static string SettingsPath => Path.Combine(ClaudePaths.WorkDir, SettingsFile);

  private void Load()
  {
    try
    {
      if (!File.Exists(SettingsPath) || JsonNode.Parse(File.ReadAllText(SettingsPath)) is not JsonObject root) return;
      if (root["theme"] is JsonValue v && v.TryGetValue<string>(out var text) && Enum.TryParse<ThemeChoice>(text, out var choice)) _choice = choice;
      if (root["skin"] is JsonValue s && s.TryGetValue<string>(out var skin) && skin.Length > 0) _skin = skin;
      if (root["textSize"] is JsonValue z && z.TryGetValue<int>(out var size)) _sizeOffset = Math.Clamp(size, -1, 2);
      if (root["density"] is JsonValue d && d.TryGetValue<string>(out var density)) _compact = density == "Compact";
      if (root["sharedSkins"] is JsonValue f && f.TryGetValue<string>(out var folder) && folder.Length > 0) _sharedFolder = folder;
      if (root["conversationView"] is JsonValue cv && cv.TryGetValue<string>(out var view)) ClassicConversation = view == "Classic";
    }
    catch
    {
      // A damaged settings file means the defaults
    }
  }

  private void Save()
  {
    try
    {
      var root = new JsonObject
      {
        ["theme"] = _choice.ToString(),
        ["skin"] = _skin,
        ["textSize"] = _sizeOffset,
        ["density"] = _compact ? "Compact" : "Comfortable",
        ["sharedSkins"] = _sharedFolder,
        ["conversationView"] = ClassicConversation ? "Classic" : "Web",
      };
      File.WriteAllText(SettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    catch
    {
      // Not fatal: the appearance still applies for this Civil 3D session
    }
  }
}

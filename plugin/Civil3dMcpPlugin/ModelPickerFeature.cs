using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// "Model" toolbar menu: which Claude model and effort level the palette uses. Both
/// default to Claude Code's own settings; a choice applies from the next message on and
/// the conversation carries on (Claude Code accepts --model and --effort with --resume).
/// </summary>
internal sealed class ModelPickerFeature : IPaletteFeature, ISettingsProvider
{
  private const string SettingsFile = "palette-model.json";

  // Claude Code aliases for the latest model of each family (checked with claude -p --model <alias>)
  private static readonly (string? Alias, string Label, string Hint)[] Models =
  {
    (null, "Default", "Claude Code's own model setting"),
    ("haiku", "Haiku", "Fastest and cheapest: quick lookups and simple questions"),
    ("sonnet", "Sonnet", "Fast and capable: most everyday requests"),
    ("opus", "Opus", "Most capable for complex, multi-step drawing changes"),
    ("fable", "Fable", "Most capable, for the hardest problems. Runs on usage credits, not your plan's included usage"),
  };

  /// <summary>The model that runs on usage credits: picking it asks first (unless turned off).</summary>
  private const string CreditsModel = "fable";

  private bool _fableConfirmed;   // "Don't ask again" was ticked in the confirmation

  // claude --effort levels
  private static readonly string?[] Efforts = { null, "low", "medium", "high", "xhigh", "max" };

  // Full model ids, for Claude Code's per-model settings (modelSettings.<id>.autoCompactWindow)
  private static readonly string[] ModelIds = { "claude-haiku-5-5", "claude-sonnet-5-5", "claude-opus-5-5", "claude-fable-5-2" };

  private readonly object _gate = new();
  private int? _autoCompact;   // tokens the context may reach before Claude Code compacts it (null: Claude Code's own setting)
  private string? _model;
  private string? _effort;
  private ToolStripDropDownButton? _button;

  public int Order => 30;

  public bool AppliesToSlashCommands => true;   // the model decides the context window /context reports

  public ModelPickerFeature() => Load();

  private ClaudePaletteControl? _palette;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    var menu = new ContextMenuStrip { ShowItemToolTips = true };
    _button = new ToolStripDropDownButton { DropDown = menu, ToolTipText = "Model and effort for Claude in this palette" };
    menu.Opening += (_, _) => Rebuild(menu);
    menu.ItemClicked += (_, e) =>
    {
      switch (e.ClickedItem?.Tag)
      {
        case ModelChoice m:
          if (m.Alias == CreditsModel && !ConfirmCredits(palette)) return;
          lock (_gate) _model = m.Alias;
          break;
        case EffortChoice ef: lock (_gate) _effort = ef.Level; break;
        default: return;
      }
      Save();
      UpdateButton();
    };
    UpdateButton();
    palette.AddToolbarItem(_button, ToolbarSlot.Model);
  }

  public IEnumerable<SlashCommand> SlashCommands => new[]
  {
    new SlashCommand("model", "Choose the Claude model", SetModel)
    {
      ArgumentHint = "[haiku|sonnet|opus|fable|default]",
      Preview = args => ModelPreview(args),
      Choices = SlashChoice.FirstArg(() => Models.Select(m => new SlashChoice(m.Alias ?? "default", m.Label + ": " + m.Hint))),
      NeedsIdle = false,
    },
    new SlashCommand("autocompact", "Set the context size at which Claude compacts itself", SetAutoCompact)
    {
      ArgumentHint = "[200k|500k|1m|default]",
      Preview = args => AutoCompactPreview(args),
      Choices = SlashChoice.FirstArg("200k|Compact at 200k tokens", "500k|Compact at 500k tokens", "1m|Compact at 1M tokens", "default|Claude Code's own setting"),
      NeedsIdle = false,
    },
    new SlashCommand("effort", "Choose how long Claude thinks", SetEffort)
    {
      ArgumentHint = "[low|medium|high|xhigh|max|default]",
      Preview = args => EffortPreview(args),
      Choices = SlashChoice.FirstArg(() => Efforts.Select(e => new SlashChoice(e ?? "default", e == null ? "Claude Code's own setting" : ""))),
      NeedsIdle = false,
    },
  };

  private string ModelPreview(string args)
  {
    string? model; lock (_gate) model = _model;
    var current = model == null ? "Default" : Models.FirstOrDefault(m => m.Alias == model).Label ?? model;
    if (args.Length == 0) return $"Model is {current}. Type a name: " + string.Join(", ", Models.Select(m => m.Alias ?? "default")) + ".";
    var match = FindModel(args);
    return match is { } m ? $"Switch to {m.Label} from your next message: {m.Hint}" : $"No model called \"{args}\". Try " + string.Join(", ", Models.Select(x => x.Alias ?? "default")) + ".";
  }

  private string AutoCompactPreview(string args)
  {
    int? current; lock (_gate) current = _autoCompact;
    var now = current is { } c ? FormatTokens(c) : "Claude Code's own setting";
    if (args.Length == 0) return $"Auto-compact window: {now}. Type a size such as 200k or 500k, or default.";
    if (args.Equals("default", StringComparison.OrdinalIgnoreCase)) return "Go back to Claude Code's own auto-compact setting from your next message.";
    return SlashArgs.TryParseTokens(args, out var tokens)
      ? $"Compact automatically once the conversation reaches {FormatTokens(tokens)} tokens, from your next message."
      : $"\"{args}\" is not a size. Try 200k, 500k or 1m.";
  }

  internal static string FormatTokens(int tokens) =>
    tokens >= 1_000_000 && tokens % 100_000 == 0 ? $"{tokens / 1_000_000.0:0.#}M" : tokens >= 1000 ? $"{tokens / 1000.0:0.#}k" : tokens.ToString();

  private void SetAutoCompact(string args)
  {
    if (args.Length == 0) { _palette?.AppendInfo(AutoCompactPreview("")); return; }
    if (args.Equals("default", StringComparison.OrdinalIgnoreCase))
    {
      lock (_gate) _autoCompact = null;
      Save();
      _palette?.AppendInfo("Auto-compact: Claude Code's own setting, from your next message.");
      return;
    }
    if (!SlashArgs.TryParseTokens(args, out var tokens)) { _palette?.AppendError(AutoCompactPreview(args)); return; }
    lock (_gate) _autoCompact = tokens;
    Save();
    _palette?.AppendInfo($"Auto-compact at {FormatTokens(tokens)} tokens, from your next message. /context shows the window.");
  }

  /// <summary>One line for /status: model, effort and auto-compact window.</summary>
  public string Describe()
  {
    string? model, effort; int? window;
    lock (_gate) { model = _model; effort = _effort; window = _autoCompact; }
    var label = model == null ? "default" : Models.FirstOrDefault(m => m.Alias == model).Label ?? model;
    return $"Model {label} · effort {effort ?? "default"} · auto-compact {(window is { } w ? FormatTokens(w) : "default")}";
  }

  private string EffortPreview(string args)
  {
    string? effort; lock (_gate) effort = _effort;
    if (args.Length == 0) return $"Effort is {effort ?? "default"}. Type a level: " + string.Join(", ", Efforts.Select(e => e ?? "default")) + ".";
    return FindEffort(args, out var level) ? $"Set effort to {level ?? "default"} from your next message." : $"No effort level \"{args}\".";
  }

  private static (string? Alias, string Label, string Hint)? FindModel(string text)
  {
    var key = text.Trim();
    if (key.Equals("default", StringComparison.OrdinalIgnoreCase)) return Models[0];
    foreach (var m in Models) if (m.Alias != null && m.Alias.Equals(key, StringComparison.OrdinalIgnoreCase)) return m;
    return null;
  }

  private static bool FindEffort(string text, out string? level)
  {
    var key = text.Trim();
    level = null;
    if (key.Equals("default", StringComparison.OrdinalIgnoreCase)) return true;
    foreach (var e in Efforts) if (e != null && e.Equals(key, StringComparison.OrdinalIgnoreCase)) { level = e; return true; }
    return false;
  }

  private void SetModel(string args)
  {
    if (args.Length == 0) { _palette?.AppendInfo(ModelPreview("")); return; }
    if (FindModel(args) is not { } m) { _palette?.AppendError(ModelPreview(args)); return; }
    if (m.Alias == CreditsModel && !ConfirmCredits(_palette)) return;
    lock (_gate) _model = m.Alias;
    Save();
    UpdateButton();
    _palette?.AppendInfo($"Model: {m.Label}, from your next message.");
  }

  private void SetEffort(string args)
  {
    if (args.Length == 0) { _palette?.AppendInfo(EffortPreview("")); return; }
    if (!FindEffort(args, out var level)) { _palette?.AppendError(EffortPreview(args)); return; }
    lock (_gate) _effort = level;
    Save();
    UpdateButton();
    _palette?.AppendInfo($"Effort: {level ?? "default"}, from your next message.");
  }

  public void BeforeLaunch(LaunchContext launch)
  {
    string? model, effort; int? window;
    lock (_gate) { model = _model; effort = _effort; window = _autoCompact; }
    if (model != null) launch.Args.AddRange(new[] { "--model", model });
    if (effort != null) launch.Args.AddRange(new[] { "--effort", effort });
    if (window is { } tokens)
    {
      // Claude Code's /autocompact stores the window per model id, so set it for each model the palette offers
      var perModel = new JsonObject();
      foreach (var id in ModelIds) perModel[id] = new JsonObject { ["autoCompactWindow"] = tokens };
      launch.Settings["modelSettings"] = perModel;
    }
  }

  // ---- Settings --------------------------------------------------------------

  public int SettingsOrder => 5;

  public SettingsSection CreateSettings()
  {
    string? model, effort;
    lock (_gate) { model = _model; effort = _effort; }

    var panel = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
    panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

    var modelBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Margin = new Padding(0, 0, 0, 2) };
    foreach (var m in Models) modelBox.Items.Add(m.Label);
    modelBox.SelectedIndex = Math.Max(0, Array.FindIndex(Models, m => m.Alias == model));
    var modelHint = new Label { AutoSize = true, MaximumSize = new Size(320, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, 8) };
    int shownIndex = modelBox.SelectedIndex;
    void ShowHint()
    {
      var picked = Models[Math.Max(0, modelBox.SelectedIndex)];
      modelHint.Text = picked.Hint;
      // Usage credits stand out (the theme's warning color); other hints stay muted
      modelHint.Tag = picked.Alias == CreditsModel ? DialogTheme.KeepColors : null;
      modelHint.ForeColor = picked.Alias == CreditsModel ? Theme.Current.Warning : Theme.Current.TextDetail;
    }
    // The same choice as the dialog's "Don't ask again", the other way round; applied with OK
    bool confirmed;
    lock (_gate) confirmed = _fableConfirmed;
    var askToggle = new ToggleCheckBox
    {
      Text = "Ask before switching to Fable (usage credits)",
      Checked = !confirmed,
      AutoSize = true,
      Margin = new Padding(0, 6, 0, 2),
    };
    modelBox.SelectedIndexChanged += (_, _) =>
    {
      if (modelBox.SelectedIndex == shownIndex) return;
      if (Models[Math.Max(0, modelBox.SelectedIndex)].Alias == CreditsModel && askToggle.Checked)
      {
        if (!AskAboutCredits(modelBox.FindForm(), out bool dontAsk))
        {
          modelBox.SelectedIndex = shownIndex;   // declined: back to what it was
          return;
        }
        if (dontAsk) askToggle.Checked = false;
      }
      shownIndex = modelBox.SelectedIndex;
      ShowHint();
    };
    ShowHint();

    var effortBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Margin = new Padding(0, 0, 0, 2) };
    foreach (var level in Efforts) effortBox.Items.Add(level == null ? "Default" : Capitalize(level));
    effortBox.SelectedIndex = Math.Max(0, Array.IndexOf(Efforts, effort));
    var effortHint = new Label
    {
      Text = "Higher effort thinks longer: better on hard requests, slower and uses more.",
      AutoSize = true, MaximumSize = new Size(320, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, 6),
    };

    Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 4, 8, 0) };
    panel.Controls.Add(Caption("Model:"), 0, 0);
    panel.Controls.Add(modelBox, 1, 0);
    panel.Controls.Add(modelHint, 1, 1);
    panel.Controls.Add(Caption("Effort:"), 0, 2);
    panel.Controls.Add(effortBox, 1, 2);
    panel.Controls.Add(effortHint, 1, 3);
    var note = new Label
    {
      Text = "Default uses Claude Code's own setting. Changes apply to your next message; the conversation continues. " +
             "The Model button on the toolbar sets the same values.",
      AutoSize = true, MaximumSize = new Size(390, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(0, 2, 0, 0),
    };
    panel.Controls.Add(askToggle, 0, 4);
    panel.SetColumnSpan(askToggle, 2);
    panel.Controls.Add(note, 0, 5);
    panel.SetColumnSpan(note, 2);

    return new SettingsSection
    {
      Title = "Model",
      Content = panel,
      Apply = () =>
      {
        lock (_gate)
        {
          _model = Models[Math.Max(0, modelBox.SelectedIndex)].Alias;
          _effort = Efforts[Math.Max(0, effortBox.SelectedIndex)];
          _fableConfirmed = !askToggle.Checked;
        }
        Save();
        UpdateButton();
      },
    };
  }

  private sealed record ModelChoice(string? Alias);
  private sealed record EffortChoice(string? Level);

  private void Rebuild(ContextMenuStrip menu)
  {
    string? model, effort;
    lock (_gate) { model = _model; effort = _effort; }

    var items = menu.Items;
    items.Clear();
    items.Add(Heading("Model", menu.Font));
    foreach (var (alias, label, hint) in Models)
    {
      items.Add(new ToolStripMenuItem(alias == CreditsModel ? label + "  ·  uses usage credits" : label)
        { Tag = new ModelChoice(alias), Checked = alias == model, ToolTipText = hint });
    }

    items.Add(new ToolStripSeparator());
    items.Add(Heading("Effort", menu.Font));
    foreach (var level in Efforts)
    {
      items.Add(new ToolStripMenuItem(level == null ? "Default" : Capitalize(level))
      {
        Tag = new EffortChoice(level),
        Checked = level == effort,
        ToolTipText = level == null ? "Claude Code's own effort setting" : "Higher effort thinks longer: better on hard requests, slower and costlier",
      });
    }

    items.Add(new ToolStripSeparator());
    items.Add(Note("Haiku or Sonnet for quick lookups, Opus or Fable\nfor complex edits. Applies to your next message;\nthe conversation continues."));
  }

  private void UpdateButton()
  {
    if (_button == null) return;
    string? model, effort;
    lock (_gate) { model = _model; effort = _effort; }

    var label = model == null ? null : Models.FirstOrDefault(m => m.Alias == model).Label ?? model;
    _button.ToolTipText = model == CreditsModel
      ? "Fable runs on usage credits, not your plan's included usage. Click to change the model."
      : "Model and effort for Claude in this palette";
    _button.Text = (label, effort) switch
    {
      (null, null) => "Model",
      (null, _) => $"Model · {effort}",
      (_, null) => label,
      _ => $"{label} · {effort}",
    };
  }

  // ---- Usage credits confirmation ------------------------------------------------

  /// <summary>
  /// Ask before switching to the model that runs on usage credits. Returns true to switch.
  /// "Don't ask again" skips the question from then on (remembered in the settings file).
  /// </summary>
  private bool ConfirmCredits(IWin32Window? owner)
  {
    lock (_gate) if (_fableConfirmed) return true;
    if (!AskAboutCredits(owner, out bool dontAsk)) return false;
    if (dontAsk)
    {
      lock (_gate) _fableConfirmed = true;
      Save();
    }
    return true;
  }

  /// <summary>
  /// The confirmation dialog. Returns true to switch; <paramref name="dontAsk"/> is the state of
  /// its "Don't ask again" toggle (the caller decides when to save it: Settings saves it with OK).
  /// </summary>
  private static bool AskAboutCredits(IWin32Window? owner, out bool dontAsk)
  {
    dontAsk = false;

    using var form = new Form
    {
      Text = "Switch to Fable?",
      FormBorderStyle = FormBorderStyle.FixedDialog,
      StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
      MinimizeBox = false,
      MaximizeBox = false,
      ShowInTaskbar = false,
      ClientSize = new Size(420, 196),
    };
    var heading = new Label
    {
      Text = "Fable runs on usage credits",
      Location = new Point(16, 14), AutoSize = true,
      Font = Theme.Current.CreateFont(FontStyle.Bold, Theme.Current.FontSize + 2),
      ForeColor = Theme.Current.Warning, Tag = DialogTheme.KeepColors,
    };
    var body = new Label
    {
      Text = "Messages sent with Fable are charged to your usage credits, not your plan's included usage. " +
             "Fable is the most capable model, so it can use them up quickly on long tasks. " +
             "You can switch back to another model at any time.",
      Location = new Point(16, 44), Size = new Size(388, 80),
    };
    var dontAskToggle = new ToggleCheckBox { Text = "Don't ask again", Location = new Point(16, 132), AutoSize = true };
    var use = new Button { Text = "Use Fable", DialogResult = DialogResult.OK, Location = new Point(308, 158), Size = new Size(96, 28) };
    var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(204, 158), Size = new Size(96, 28) };
    form.Controls.AddRange(new Control[] { heading, body, dontAskToggle, use, cancel });
    // Cancel is the default (Esc and Enter), so a stray key never switches to the credits model
    form.AcceptButton = cancel;
    form.CancelButton = cancel;
    DialogTheme.Apply(form, primary: use);
    heading.Font = Theme.Current.CreateFont(FontStyle.Bold, Theme.Current.FontSize + 2);
    form.Shown += (_, _) => cancel.Focus();

    if (form.ShowDialog(owner) != DialogResult.OK) return false;
    dontAsk = dontAskToggle.Checked;
    return true;
  }

  private static ToolStripMenuItem Heading(string text, Font font) =>
    new(text) { Enabled = false, Font = new Font(font, FontStyle.Bold) };

  private static ToolStripMenuItem Note(string text) =>
    new(text) { Enabled = false, Font = new Font("Segoe UI", 8f, FontStyle.Italic) };

  private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

  // ---- Persistence -----------------------------------------------------------

  private static string SettingsPath => Path.Combine(ClaudePaths.WorkDir, SettingsFile);

  private void Load()
  {
    try
    {
      if (!File.Exists(SettingsPath) || JsonNode.Parse(File.ReadAllText(SettingsPath)) is not JsonObject root) return;
      var model = root["model"]?.ToString();
      var effort = root["effort"]?.ToString();
      // Ignore values this version doesn't offer (e.g. edited by hand)
      _model = Models.Any(m => m.Alias == model) ? model : null;
      _effort = Efforts.Contains(effort) ? effort : null;
      _fableConfirmed = root["fableConfirmed"] is JsonValue c && c.TryGetValue<bool>(out var confirmed) && confirmed;
      if (root["autoCompact"] is JsonValue a && a.TryGetValue<int>(out var window) && window > 0) _autoCompact = window;
    }
    catch
    {
      // A damaged settings file just means Claude Code's defaults
    }
  }

  private void Save()
  {
    try
    {
      JsonObject root;
      lock (_gate) root = new JsonObject { ["model"] = _model, ["effort"] = _effort, ["fableConfirmed"] = _fableConfirmed, ["autoCompact"] = _autoCompact };
      File.WriteAllText(SettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    catch
    {
      // Not fatal: the choice still applies for this Civil 3D session
    }
  }
}

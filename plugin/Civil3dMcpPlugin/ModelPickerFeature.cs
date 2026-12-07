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
    ("fable", "Fable", "Most capable and most expensive: hardest problems"),
  };

  // claude --effort levels
  private static readonly string?[] Efforts = { null, "low", "medium", "high", "xhigh", "max" };

  private readonly object _gate = new();
  private string? _model;
  private string? _effort;
  private ToolStripDropDownButton? _button;

  public int Order => 30;

  public ModelPickerFeature() => Load();

  public void Attach(ClaudePaletteControl palette)
  {
    var menu = new ContextMenuStrip { ShowItemToolTips = true };
    _button = new ToolStripDropDownButton { DropDown = menu, ToolTipText = "Model and effort for Claude in this palette" };
    menu.Opening += (_, _) => Rebuild(menu);
    menu.ItemClicked += (_, e) =>
    {
      switch (e.ClickedItem?.Tag)
      {
        case ModelChoice m: lock (_gate) _model = m.Alias; break;
        case EffortChoice ef: lock (_gate) _effort = ef.Level; break;
        default: return;
      }
      Save();
      UpdateButton();
    };
    UpdateButton();
    palette.AddToolbarItem(_button);
  }

  public void BeforeLaunch(LaunchContext launch)
  {
    string? model, effort;
    lock (_gate) { model = _model; effort = _effort; }
    if (model != null) launch.Args.AddRange(new[] { "--model", model });
    if (effort != null) launch.Args.AddRange(new[] { "--effort", effort });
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
    modelBox.SelectedIndexChanged += (_, _) => modelHint.Text = Models[Math.Max(0, modelBox.SelectedIndex)].Hint;
    modelHint.Text = Models[modelBox.SelectedIndex].Hint;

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
    panel.Controls.Add(note, 0, 4);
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
      items.Add(new ToolStripMenuItem(label) { Tag = new ModelChoice(alias), Checked = alias == model, ToolTipText = hint });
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
    _button.Text = (label, effort) switch
    {
      (null, null) => "Model",
      (null, _) => $"Model · {effort}",
      (_, null) => label,
      _ => $"{label} · {effort}",
    };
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
      lock (_gate) root = new JsonObject { ["model"] = _model, ["effort"] = _effort };
      File.WriteAllText(SettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    catch
    {
      // Not fatal: the choice still applies for this Civil 3D session
    }
  }
}

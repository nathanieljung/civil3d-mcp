using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>A saved prompt: a short title for the menu and the text that goes into the input box.</summary>
internal sealed record SavedPrompt(string Title, string Text);

/// <summary>
/// The user's saved prompts, kept in palette-prompts.json. The first time the list is
/// read it is seeded with a few read-only Civil 3D prompts.
/// </summary>
internal static class PromptLibrary
{
  private const string SettingsFile = "palette-prompts.json";

  private static readonly object Gate = new();
  private static List<SavedPrompt>? _prompts;

  /// <summary>Starter prompts: all read-only, so trying one never changes the drawing.</summary>
  public static IReadOnlyList<SavedPrompt> Defaults { get; } = new[]
  {
    new SavedPrompt("QC the alignments",
      "Check every alignment against its design criteria. List short tangents, curves below the minimum radius, " +
      "and alignments with no station labels. Don't change anything."),
    new SavedPrompt("List corridors",
      "List the corridors with their baselines, regions (start and end stations) and assemblies."),
    new SavedPrompt("Summarize surfaces",
      "Summarize the surfaces: type, minimum and maximum elevation, and 2D area."),
    new SavedPrompt("List profiles per alignment",
      "For each alignment, list its profiles with their type (existing ground, layout, etc.) and station range."),
    new SavedPrompt("Find objects on layer 0",
      "Count the objects on layer 0 by type, and list the Civil 3D objects among them with their names."),
    new SavedPrompt("Report pipe networks",
      "Report each pipe network: pipes with size, length and slope, and structures with rim and invert elevations."),
  };

  public static IReadOnlyList<SavedPrompt> All
  {
    get { lock (Gate) return Load().ToList(); }
  }

  public static void Add(SavedPrompt prompt)
  {
    lock (Gate)
    {
      Load().Add(prompt);
      Save();
    }
  }

  /// <summary>Replace the whole list (from the Manage prompts dialog).</summary>
  public static void ReplaceAll(IEnumerable<SavedPrompt> prompts)
  {
    lock (Gate)
    {
      _prompts = prompts.ToList();
      Save();
    }
  }

  private static string SettingsPath => Path.Combine(ClaudePaths.WorkDir, SettingsFile);

  private static List<SavedPrompt> Load()
  {
    if (_prompts != null) return _prompts;
    try
    {
      if (File.Exists(SettingsPath) && JsonNode.Parse(File.ReadAllText(SettingsPath)) is JsonObject root)
      {
        _prompts = (root["prompts"] as JsonArray ?? new JsonArray())
          .OfType<JsonObject>()
          .Select(o => new SavedPrompt(o["title"]?.ToString() ?? "", o["text"]?.ToString() ?? ""))
          .Where(p => p.Text.Trim().Length > 0)
          .ToList();
        return _prompts;
      }
    }
    catch
    {
      // A damaged file falls back to the starter prompts (and is rewritten on the next save)
    }
    _prompts = Defaults.ToList();
    Save();
    return _prompts;
  }

  private static void Save()
  {
    try
    {
      var root = new JsonObject
      {
        ["prompts"] = new JsonArray((_prompts ?? new List<SavedPrompt>())
          .Select(p => (JsonNode)new JsonObject { ["title"] = p.Title, ["text"] = p.Text }).ToArray()),
      };
      File.WriteAllText(SettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    catch
    {
      // Not fatal: the list still applies for this Civil 3D session
    }
  }

  /// <summary>A menu title from a prompt's first few words.</summary>
  public static string TitleFrom(string text, int maxWords = 6)
  {
    var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    var title = string.Join(" ", words.Take(maxWords));
    return words.Length > maxWords ? title + "…" : title;
  }
}

/// <summary>
/// "Prompts" toolbar menu: click a saved prompt to put it in the input box (to adjust
/// before sending), save the current text as a prompt, or manage the list.
/// </summary>
internal sealed class PromptLibraryFeature : IPaletteFeature
{
  public int Order => 30;

  private ClaudePaletteControl? _palette;
  private readonly ContextMenuStrip _menu = new() { ShowItemToolTips = true };

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    var button = new ToolStripDropDownButton("Prompts")
    {
      DropDown = _menu,
      ToolTipText = "Saved prompts: pick one to put it in the input box",
    };
    _menu.Opening += (_, _) => Rebuild();
    palette.AddToolbarItem(button, ToolbarSlot.Prompts);
  }

  private void Rebuild()
  {
    var items = _menu.Items;
    items.Clear();

    var prompts = PromptLibrary.All;
    if (prompts.Count == 0)
    {
      items.Add(new ToolStripMenuItem("No saved prompts") { Enabled = false });
    }
    foreach (var p in prompts)
    {
      var item = new ToolStripMenuItem(Shorten(p.Title.Length > 0 ? p.Title : PromptLibrary.TitleFrom(p.Text), 50))
      {
        ToolTipText = Wrap(p.Text),
      };
      item.Click += (_, _) =>
      {
        if (_palette == null) return;
        _palette.InputText = p.Text;
        _palette.FocusInput();
      };
      items.Add(item);
    }

    items.Add(new ToolStripSeparator());
    var current = _palette?.InputText.Trim() ?? "";
    var save = new ToolStripMenuItem("Save current text as prompt…") { Enabled = current.Length > 0 };
    save.Click += (_, _) => SaveCurrent(current);
    items.Add(save);
    var manage = new ToolStripMenuItem("Manage prompts…");
    manage.Click += (_, _) => Manage();
    items.Add(manage);
  }

  private static void SaveCurrent(string text)
  {
    using var dialog = new PromptTitleForm(PromptLibrary.TitleFrom(text));
    if (ShowModal(dialog) != DialogResult.OK) return;
    PromptLibrary.Add(new SavedPrompt(dialog.PromptTitle, text));
  }

  private static void Manage()
  {
    using var dialog = new ManagePromptsForm(PromptLibrary.All);
    if (ShowModal(dialog) != DialogResult.OK) return;
    PromptLibrary.ReplaceAll(dialog.Prompts);
  }

  // Owned by the AutoCAD main window, like the approval dialog
  private static DialogResult ShowModal(Form form)
  {
    try { return App.ShowModalDialog(form); }
    catch { return form.ShowDialog(); }
  }

  private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd() + "…";

  /// <summary>Tooltips don't wrap on their own; break long prompts into lines.</summary>
  private static string Wrap(string text, int width = 70)
  {
    var lines = new List<string>();
    foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
    {
      var line = new StringBuilder();
      foreach (var word in paragraph.Split(' '))
      {
        if (line.Length + word.Length + 1 > width && line.Length > 0) { lines.Add(line.ToString()); line.Clear(); }
        if (line.Length > 0) line.Append(' ');
        line.Append(word);
      }
      lines.Add(line.ToString());
    }
    return string.Join("\n", lines);
  }
}

/// <summary>Asks for the title of a prompt being saved.</summary>
internal sealed class PromptTitleForm : Form
{
  private readonly TextBox _title;

  public string PromptTitle => _title.Text.Trim();

  public PromptTitleForm(string suggested)
  {
    Text = "Save prompt";
    Font = new Font("Segoe UI", 9f);
    Load += (_, _) => DialogTheme.Apply(this);
    FormBorderStyle = FormBorderStyle.FixedDialog;
    MinimizeBox = MaximizeBox = false;
    ShowInTaskbar = false;
    StartPosition = FormStartPosition.CenterParent;
    ClientSize = new Size(380, 110);

    var label = new Label { Text = "Title shown in the Prompts menu:", Location = new Point(12, 12), AutoSize = true };
    _title = new TextBox { Text = suggested, Location = new Point(12, 34), Width = 356 };
    var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, Location = new Point(212, 72), Width = 75 };
    var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(293, 72), Width = 75 };
    _title.TextChanged += (_, _) => ok.Enabled = PromptTitle.Length > 0;

    Controls.AddRange(new Control[] { label, _title, ok, cancel });
    AcceptButton = ok;
    CancelButton = cancel;
  }
}

/// <summary>Edit, reorder and delete saved prompts. Changes apply only when Save is clicked.</summary>
internal sealed class ManagePromptsForm : Form
{
  private readonly List<SavedPrompt> _prompts;
  private readonly ListBox _list;
  private readonly TextBox _title;
  private readonly TextBox _text;
  private readonly Button _delete, _up, _down;
  private bool _loading;

  public IReadOnlyList<SavedPrompt> Prompts => _prompts.Where(p => p.Text.Trim().Length > 0).ToList();

  public ManagePromptsForm(IReadOnlyList<SavedPrompt> prompts)
  {
    _prompts = prompts.ToList();

    Text = "Manage prompts";
    Font = new Font("Segoe UI", 9f);
    Load += (_, _) => DialogTheme.Apply(this);
    ShowInTaskbar = false;
    MinimizeBox = false;
    StartPosition = FormStartPosition.CenterParent;
    Size = new Size(680, 440);
    MinimumSize = new Size(520, 340);

    _list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
    _list.SelectedIndexChanged += (_, _) => ShowSelected();

    var add = new Button { Text = "New", AutoSize = true };
    add.Click += (_, _) =>
    {
      _prompts.Add(new SavedPrompt("New prompt", ""));
      RefreshList(_prompts.Count - 1);
      _text!.Focus();   // assigned below, before any click can happen
    };
    _delete = new Button { Text = "Delete", AutoSize = true };
    _delete.Click += (_, _) =>
    {
      int i = _list.SelectedIndex;
      if (i < 0) return;
      _prompts.RemoveAt(i);
      RefreshList(Math.Min(i, _prompts.Count - 1));
    };
    _up = new Button { Text = "Up", AutoSize = true };
    _up.Click += (_, _) => MoveSelected(-1);
    _down = new Button { Text = "Down", AutoSize = true };
    _down.Click += (_, _) => MoveSelected(1);

    var listButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false };
    listButtons.Controls.AddRange(new Control[] { add, _delete, _up, _down });

    var left = new Panel { Dock = DockStyle.Left, Width = 250, Padding = new Padding(8, 8, 4, 0) };
    left.Controls.Add(_list);
    left.Controls.Add(listButtons);

    _title = new TextBox { Dock = DockStyle.Top };
    _title.TextChanged += (_, _) => UpdateSelected();
    _text = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
    _text.TextChanged += (_, _) => UpdateSelected();

    var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4, 8, 8, 0) };
    right.Controls.Add(_text);
    right.Controls.Add(new Label { Text = "Prompt text:", Dock = DockStyle.Top, Height = 22, TextAlign = ContentAlignment.BottomLeft });
    right.Controls.Add(_title);
    right.Controls.Add(new Label { Text = "Title:", Dock = DockStyle.Top, Height = 18 });

    var restore = new Button { Text = "Restore defaults", AutoSize = true };
    restore.Click += (_, _) =>
    {
      // Adds back any starter prompt that's missing; the user's own prompts stay
      foreach (var d in PromptLibrary.Defaults.Where(d => !_prompts.Any(p => p.Text == d.Text))) _prompts.Add(d);
      RefreshList(_list.SelectedIndex);
    };
    var save = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
    var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
    var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
    bottom.Controls.AddRange(new Control[] { cancel, save, restore });

    Controls.Add(right);
    Controls.Add(left);
    Controls.Add(bottom);
    CancelButton = cancel;

    RefreshList(_prompts.Count > 0 ? 0 : -1);
  }

  private void MoveSelected(int direction)
  {
    int i = _list.SelectedIndex, j = i + direction;
    if (i < 0 || j < 0 || j >= _prompts.Count) return;
    (_prompts[i], _prompts[j]) = (_prompts[j], _prompts[i]);
    RefreshList(j);
  }

  private void RefreshList(int select)
  {
    _loading = true;
    try
    {
      _list.Items.Clear();
      foreach (var p in _prompts) _list.Items.Add(ListText(p));
      _list.SelectedIndex = select >= 0 && select < _prompts.Count ? select : -1;
    }
    finally
    {
      _loading = false;
    }
    ShowSelected();
  }

  private static string ListText(SavedPrompt p) =>
    p.Title.Trim().Length > 0 ? p.Title : p.Text.Trim().Length > 0 ? PromptLibrary.TitleFrom(p.Text) : "(empty)";

  private void ShowSelected()
  {
    if (_loading) return;
    int i = _list.SelectedIndex;
    _loading = true;
    try
    {
      _title.Text = i >= 0 ? _prompts[i].Title : "";
      _text.Text = i >= 0 ? _prompts[i].Text.Replace("\r\n", "\n").Replace("\n", "\r\n") : "";
    }
    finally
    {
      _loading = false;
    }
    _title.Enabled = _text.Enabled = _delete.Enabled = i >= 0;
    _up.Enabled = i > 0;
    _down.Enabled = i >= 0 && i < _prompts.Count - 1;
  }

  private void UpdateSelected()
  {
    if (_loading) return;
    int i = _list.SelectedIndex;
    if (i < 0) return;
    _prompts[i] = new SavedPrompt(_title.Text.Trim(), _text.Text.Replace("\r\n", "\n").Trim());
    _loading = true;
    try { _list.Items[i] = ListText(_prompts[i]); }
    finally { _loading = false; }
  }
}

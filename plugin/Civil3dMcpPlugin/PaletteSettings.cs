using System.Drawing;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// A feature with settings implements this to add a section to the palette's Settings dialog.
/// The section's controls are built each time the dialog opens.
/// </summary>
internal interface ISettingsProvider
{
  /// <summary>Position in the dialog (lower first).</summary>
  int SettingsOrder => 100;

  SettingsSection CreateSettings();
}

/// <summary>One titled group in the Settings dialog.</summary>
internal sealed class SettingsSection
{
  public required string Title { get; init; }

  /// <summary>The controls; laid out top to bottom, full width.</summary>
  public required Control Content { get; init; }

  /// <summary>Called when the user clicks OK (UI thread).</summary>
  public Action? Apply { get; init; }

  /// <summary>Returns a problem to show (keeps the dialog open), or null when the values are fine.</summary>
  public Func<string?>? Validate { get; init; }
}

/// <summary>The "Settings" toolbar button and dialog.</summary>
internal sealed class SettingsFeature : IPaletteFeature
{
  private static ClaudePaletteControl? _palette;

  /// <summary>Last on the toolbar.</summary>
  public int Order => 1000;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    var button = new ToolStripButton("Settings") { ToolTipText = "Settings for the Claude palette" };
    button.Click += (_, _) => Open();
    palette.AddToolbarItem(button, ToolbarSlot.Settings);
  }

  /// <summary>Open the dialog, scrolled to the section titled <paramref name="focus"/> when given.</summary>
  public static void Open(string? focus = null)
  {
    if (_palette == null) return;
    var providers = PaletteFeatures.All.OfType<ISettingsProvider>().OrderBy(p => p.SettingsOrder).ToList();
    var sections = new List<SettingsSection>();
    foreach (var provider in providers)
    {
      try { sections.Add(provider.CreateSettings()); }
      catch (Exception ex) { _palette.AppendError($"{provider.GetType().Name} settings: {ex.Message}"); }
    }
    if (sections.Count == 0)
    {
      MessageBox.Show(_palette, "Nothing to set up yet.", "Claude settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
      return;
    }

    using var dialog = new SettingsDialog(sections, focus);
    dialog.ShowDialog(_palette);
  }

  private sealed class SettingsDialog : Form
  {
    private readonly List<SettingsSection> _sections;

    private const int ContentWidth = 400;
    private const int MaxClientHeight = 640;
    private readonly Panel _scroll;
    private readonly TableLayoutPanel _table;
    private readonly FlowLayoutPanel _buttons;
    private readonly Label _footerRule;
    private readonly Control? _focused;

    public SettingsDialog(List<SettingsSection> sections, string? focus)
    {
      _sections = sections;
      // Scale with the monitor's DPI, sizes below are at 96 DPI
      AutoScaleDimensions = new SizeF(96f, 96f);
      AutoScaleMode = AutoScaleMode.Dpi;
      Text = "Claude settings";
      Font = new Font("Segoe UI", 9f);
      FormBorderStyle = FormBorderStyle.FixedDialog;
      StartPosition = FormStartPosition.CenterParent;
      MinimizeBox = false;
      MaximizeBox = false;
      ShowInTaskbar = false;
      ClientSize = new Size(ContentWidth + 24 + SystemInformation.VerticalScrollBarWidth, 300);

      // Footer like Autodesk's dialogs: a rule, then Cancel and the primary button on the right
      _buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8, 8, 8, 8) };
      var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 80, Height = 26 };
      var ok = new Button { Text = "OK", Width = 80, Height = 26 };
      ok.Click += (_, _) => Accept();
      _buttons.Controls.Add(ok);
      _buttons.Controls.Add(cancel);
      AcceptButton = ok;
      CancelButton = cancel;
      _footerRule = new Label { Dock = DockStyle.Bottom, AutoSize = false, Height = 1 };

      // One column: heading, rule, controls, for each section
      _table = new TableLayoutPanel
      {
        ColumnCount = 1,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Location = new Point(0, 0),
        Padding = new Padding(12, 10, 12, 4),
        GrowStyle = TableLayoutPanelGrowStyle.AddRows,
      };
      _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ContentWidth));
      var headingFont = new Font(Font, FontStyle.Bold);
      bool first = true;
      foreach (var section in sections)
      {
        var heading = new Label
        {
          Text = section.Title,
          AutoSize = true,
          Font = headingFont,
          Margin = new Padding(0, first ? 0 : 16, 0, 4),
        };
        var rule = new Label { AutoSize = false, Height = 1, Width = ContentWidth, Margin = new Padding(0, 0, 0, 8) };
        section.Content.Margin = new Padding(0);
        _table.Controls.Add(heading);
        _table.Controls.Add(rule);
        _table.Controls.Add(section.Content);
        if (focus != null && string.Equals(section.Title, focus, StringComparison.OrdinalIgnoreCase)) _focused = heading;
        first = false;
      }

      _scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
      _scroll.Controls.Add(_table);
      Controls.Add(_scroll);
      Controls.Add(_footerRule);
      Controls.Add(_buttons);
      DialogTheme.Apply(this);
      // Bold section headings in the theme's font
      foreach (Control c in _table.Controls)
        if (c is Label { Font.Bold: true } label) label.Font = Theme.Current.CreateFont(FontStyle.Bold);
    }

    /// <summary>Fit the dialog to its contents (after DPI scaling), scrolling only when it gets tall.</summary>
    protected override void OnLoad(EventArgs e)
    {
      base.OnLoad(e);
      var content = _table.GetPreferredSize(Size.Empty);
      int maxHeight = (int)(MaxClientHeight * DeviceDpi / 96.0);
      int footer = _buttons.Height + _footerRule.Height;
      int height = Math.Min(content.Height + footer, maxHeight);
      int width = content.Width + (content.Height + footer > maxHeight ? SystemInformation.VerticalScrollBarWidth : 0);
      ClientSize = new Size(width, height);
      if (_focused != null) _scroll.ScrollControlIntoView(_focused);
    }

    private void Accept()
    {
      foreach (var section in _sections)
      {
        string? problem = null;
        try { problem = section.Validate?.Invoke(); }
        catch (Exception ex) { problem = ex.Message; }
        if (problem != null)
        {
          MessageBox.Show(this, problem, section.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
          return;
        }
      }
      foreach (var section in _sections)
      {
        try { section.Apply?.Invoke(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, section.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
      }
      DialogResult = DialogResult.OK;
      Close();
    }
  }
}

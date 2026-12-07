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
    palette.AddToolbarItem(button);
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

    public SettingsDialog(List<SettingsSection> sections, string? focus)
    {
      _sections = sections;
      Text = "Claude settings";
      Font = new Font("Segoe UI", 9f);
      FormBorderStyle = FormBorderStyle.FixedDialog;
      StartPosition = FormStartPosition.CenterParent;
      MinimizeBox = false;
      MaximizeBox = false;
      ShowInTaskbar = false;
      AutoScaleMode = AutoScaleMode.Font;
      ClientSize = new Size(440, 420);

      var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 40, Padding = new Padding(8, 6, 8, 6) };
      var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 80 };
      var ok = new Button { Text = "OK", Width = 80 };
      ok.Click += (_, _) => Accept();
      buttons.Controls.Add(cancel);
      buttons.Controls.Add(ok);
      AcceptButton = ok;
      CancelButton = cancel;

      var body = new FlowLayoutPanel
      {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = true,
        Padding = new Padding(10, 8, 10, 4),
      };
      int width = ClientSize.Width - 20 - SystemInformation.VerticalScrollBarWidth;
      GroupBox? focused = null;
      foreach (var section in sections)
      {
        var group = new GroupBox
        {
          Text = section.Title,
          Width = width,
          AutoSize = true,
          AutoSizeMode = AutoSizeMode.GrowAndShrink,
          Padding = new Padding(8, 6, 8, 8),
          Margin = new Padding(0, 0, 0, 10),
        };
        section.Content.Location = new Point(8, 22);
        section.Content.Width = width - 16;
        group.Controls.Add(section.Content);
        body.Controls.Add(group);
        if (focus != null && string.Equals(section.Title, focus, StringComparison.OrdinalIgnoreCase)) focused = group;
      }

      Controls.Add(body);
      Controls.Add(buttons);
      if (focused != null) Shown += (_, _) => body.ScrollControlIntoView(focused);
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

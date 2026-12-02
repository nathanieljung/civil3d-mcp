using System.Drawing;
using System.Windows.Forms;
using Autodesk.AutoCAD.Windows;

namespace Civil3DMcpPlugin;

/// <summary>Dockable "Claude" palette that shows the conversation.</summary>
internal static class ClaudePalette
{
  private static readonly Guid PaletteId = new("6f0c2a8e-3f4b-4d6a-9a51-2b7c1d9e4c30");
  private static PaletteSet? _paletteSet;
  private static ClaudePaletteControl? _control;

  /// <summary>Create (first time) and show the palette. Main thread only.</summary>
  public static void Show()
  {
    if (_paletteSet == null)
    {
      _control = new ClaudePaletteControl();
      _paletteSet = new PaletteSet("Claude", PaletteId)
      {
        Style = PaletteSetStyles.ShowCloseButton | PaletteSetStyles.ShowAutoHideButton | PaletteSetStyles.ShowPropertiesMenu,
        MinimumSize = new Size(320, 300),
        KeepFocus = true,
      };
      _paletteSet.Add("Claude", _control);
      _paletteSet.Visible = true;
      try { _paletteSet.Dock = DockSides.Right; } catch { /* keep saved position */ }
    }
    else
    {
      _paletteSet.Visible = true;
    }
  }

  /// <summary>Update the palette from any thread (no-op if it was never created).</summary>
  public static void Post(Action<ClaudePaletteControl> action)
  {
    UiThread.Post(() =>
    {
      if (_control != null && !_control.IsDisposed) action(_control);
    });
  }
}

/// <summary>Palette content: conversation log plus an input box.</summary>
internal sealed class ClaudePaletteControl : UserControl
{
  private readonly RichTextBox _log;
  private readonly TextBox _input;
  private readonly Button _send;
  private readonly Button _stop;
  private readonly Button _new;
  private readonly Label _status;

  private static readonly Color UserColor = Color.FromArgb(0x1F, 0x4E, 0x8C);
  private static readonly Color ToolColor = Color.FromArgb(0x6B, 0x6B, 0x6B);
  private static readonly Color InfoColor = Color.FromArgb(0x2E, 0x7D, 0x32);
  private static readonly Color ErrorColor = Color.FromArgb(0xC6, 0x28, 0x28);

  public ClaudePaletteControl()
  {
    Font = new Font("Segoe UI", 9f);

    _log = new RichTextBox
    {
      Dock = DockStyle.Fill,
      ReadOnly = true,
      BorderStyle = BorderStyle.None,
      BackColor = SystemColors.Window,
      DetectUrls = true,
      HideSelection = false,
    };

    _status = new Label { Dock = DockStyle.Top, Height = 20, Padding = new Padding(4, 3, 4, 0), ForeColor = ToolColor, Text = "Ready" };

    _input = new TextBox { Dock = DockStyle.Fill };
    _input.KeyDown += (_, e) =>
    {
      if (e.KeyCode == Keys.Enter)
      {
        e.SuppressKeyPress = true;
        Submit(newConversation: false);
      }
    };

    _send = new Button { Text = "Send", AutoSize = true };
    _send.Click += (_, _) => Submit(newConversation: false);
    _stop = new Button { Text = "Stop", AutoSize = true, Enabled = false };
    _stop.Click += (_, _) => ClaudeSession.Stop();
    _new = new Button { Text = "New", AutoSize = true };
    _new.Click += (_, _) => ClaudeSession.ResetConversation();

    var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0) };
    buttons.Controls.AddRange(new Control[] { _send, _stop, _new });

    var bottom = new Panel { Dock = DockStyle.Bottom, Height = 34, Padding = new Padding(4) };
    bottom.Controls.Add(_input);
    bottom.Controls.Add(buttons);

    Controls.Add(_log);
    Controls.Add(_status);
    Controls.Add(bottom);

    AppendInfo("Ask Claude about the active drawing. Type below or use the CLAUDE command. Changes to the drawing need your approval.");
  }

  private void Submit(bool newConversation)
  {
    var text = _input.Text.Trim();
    if (text.Length == 0) return;
    _input.Clear();
    ClaudeSession.Start(text, newConversation);
  }

  public void SetBusy(bool busy, string? status = null)
  {
    _send.Enabled = !busy;
    _new.Enabled = !busy;
    _stop.Enabled = busy;
    _status.Text = status ?? (busy ? "Claude is working…" : "Ready");
  }

  public void AppendUser(string text) => Append("\nYou: " + text + "\n", UserColor, bold: true);
  public void AppendAssistant(string text) => Append(text + "\n", ForeColor);
  public void AppendTool(string text) => Append("  " + text + "\n", ToolColor, italic: true);
  public void AppendInfo(string text) => Append(text + "\n", InfoColor);
  public void AppendError(string text) => Append(text + "\n", ErrorColor);

  private void Append(string text, Color color, bool bold = false, bool italic = false)
  {
    var style = (bold ? FontStyle.Bold : FontStyle.Regular) | (italic ? FontStyle.Italic : FontStyle.Regular);
    _log.SelectionStart = _log.TextLength;
    _log.SelectionLength = 0;
    _log.SelectionColor = color;
    _log.SelectionFont = new Font(_log.Font, style);
    _log.SelectedText = text.Replace("\r\n", "\n");
    _log.SelectionColor = _log.ForeColor;
    _log.ScrollToCaret();
  }
}

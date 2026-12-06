using System.Diagnostics;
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
  private readonly Button _connectors;
  private readonly ContextMenuStrip _connectorMenu = new() { ShowItemToolTips = true };
  private bool _keepMenuOpen;

  private static readonly Color UserColor = Color.FromArgb(0x1F, 0x4E, 0x8C);
  private static readonly Color ToolColor = Color.FromArgb(0x6B, 0x6B, 0x6B);
  private static readonly Color ThinkingColor = Color.FromArgb(0x8A, 0x8A, 0x8A);
  private static readonly Color SpinnerColor = Color.FromArgb(0xD9, 0x77, 0x57);
  private static readonly Color InfoColor = Color.FromArgb(0x2E, 0x7D, 0x32);
  private static readonly Color ErrorColor = Color.FromArgb(0xC6, 0x28, 0x28);

  // Spinner like Claude Code's: a star that grows and shrinks, plus a verb, elapsed time and tokens
  private static readonly string[] SpinnerFrames = { "·", "✢", "✳", "✶", "✻", "✽", "✻", "✶", "✳", "✢" };
  private static readonly string[] Verbs =
  {
    "Working", "Pondering", "Surveying", "Grading", "Triangulating", "Computing",
    "Drafting", "Calculating", "Leveling", "Staking", "Benchmarking", "Profiling",
  };

  private readonly System.Windows.Forms.Timer _spinnerTimer = new() { Interval = 120 };
  private readonly Stopwatch _turnClock = new();
  private int _spinnerFrame;
  private string _turnVerb = "Working";
  private string? _activity;
  private int _tokens;

  // Live thinking block: header position (rewritten to "Thought for Ns" when it ends)
  private readonly Stopwatch _thinkingClock = new();
  private int _thinkingHeaderStart = -1;
  private int _thinkingHeaderLength;
  private bool _thinkingHasText;

  // Live text block: hold back whitespace so blocks don't start or end with blank lines
  private bool _textStarted;
  private string _pendingWhitespace = "";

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

    _status = new Label { Dock = DockStyle.Fill, Padding = new Padding(4, 5, 4, 0), ForeColor = ToolColor, Text = "Ready", AutoEllipsis = true };

    _connectors = new Button
    {
      Dock = DockStyle.Right,
      AutoSize = true,
      AutoSizeMode = AutoSizeMode.GrowAndShrink,
      FlatStyle = FlatStyle.Flat,
      ForeColor = ToolColor,
      Cursor = Cursors.Hand,
    };
    _connectors.FlatAppearance.BorderSize = 0;
    _connectors.Click += (_, _) =>
    {
      RebuildConnectorMenu();
      _connectorMenu.Show(_connectors, new Point(0, _connectors.Height));
    };
    _connectorMenu.ItemClicked += OnConnectorMenuItemClicked;
    _connectorMenu.Closing += (_, e) =>
    {
      // Keep the menu open while ticking connectors on and off
      if (_keepMenuOpen && e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true;
      _keepMenuOpen = false;
    };
    ConnectorCatalog.Changed += OnConnectorCatalogChanged;
    UpdateConnectorButton();

    var top = new Panel { Dock = DockStyle.Top, Height = 26 };
    top.Controls.Add(_status);
    top.Controls.Add(_connectors);
    _spinnerTimer.Tick += (_, _) => { _spinnerFrame = (_spinnerFrame + 1) % SpinnerFrames.Length; RefreshStatus(); };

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
    Controls.Add(top);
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

  public void SetBusy(bool busy)
  {
    _send.Enabled = !busy;
    _new.Enabled = !busy;
    _stop.Enabled = busy;

    if (busy)
    {
      _turnVerb = Verbs[Random.Shared.Next(Verbs.Length)];
      _activity = null;
      _tokens = 0;
      _spinnerFrame = 0;
      _turnClock.Restart();
      _spinnerTimer.Start();
      _status.ForeColor = SpinnerColor;
    }
    else
    {
      // Close any block a stopped or failed turn left open
      EndThinking();
      EndText();
      _spinnerTimer.Stop();
      _turnClock.Stop();
      _status.ForeColor = ToolColor;
    }
    RefreshStatus();
  }

  /// <summary>What Claude is doing right now, shown in the status line (null = generic verb).</summary>
  public void SetActivity(string? activity)
  {
    _activity = activity;
    RefreshStatus();
  }

  /// <summary>Output tokens so far this turn (estimated while streaming).</summary>
  public void SetTokens(int tokens)
  {
    _tokens = tokens;
    RefreshStatus();
  }

  private void RefreshStatus()
  {
    if (!_spinnerTimer.Enabled)
    {
      _status.Text = "Ready";
      return;
    }

    string verb = _thinkingHeaderStart >= 0 ? "Thinking" : _activity ?? _turnVerb;
    var details = new List<string> { FormatSeconds(_turnClock.Elapsed) };
    if (_tokens > 0) details.Add($"↓ {FormatTokens(_tokens)} tokens");
    _status.Text = $"{SpinnerFrames[_spinnerFrame]} {verb}… ({string.Join(" · ", details)})";
  }

  // ---- Connectors menu -------------------------------------------------

  private void UpdateConnectorButton()
  {
    int n = ConnectorCatalog.Enabled.Count;
    _connectors.Text = n == 0 ? "Connectors ▾" : $"Connectors ({n}) ▾";
  }

  private void OnConnectorCatalogChanged() => UiThread.Post(() =>
  {
    if (IsDisposed) return;
    UpdateConnectorButton();
    if (_connectorMenu.Visible) RebuildConnectorMenu();
  });

  private void RebuildConnectorMenu()
  {
    var items = _connectorMenu.Items;
    items.Clear();

    if (!ConnectorCatalog.HasList)
    {
      if (!ConnectorCatalog.IsRefreshing) ConnectorCatalog.Refresh();
      items.Add(Note(ConnectorCatalog.IsRefreshing
        ? "Loading connectors… (can take a minute)"
        : ConnectorCatalog.LastError ?? "No connectors found."));
    }
    else
    {
      var known = ConnectorCatalog.Known;
      AddConnectorGroup("claude.ai connectors", known.Where(c => c.IsClaudeAi));
      AddConnectorGroup("Local MCP servers", known.Where(c => !c.IsClaudeAi));
    }

    items.Add(new ToolStripSeparator());
    items.Add(new ToolStripMenuItem("Turn all off") { Tag = MenuAction.DisableAll, Enabled = ConnectorCatalog.Enabled.Count > 0 });
    items.Add(ConnectorCatalog.IsRefreshing
      ? new ToolStripMenuItem("Refreshing…") { Enabled = false }
      : new ToolStripMenuItem("Refresh list") { Tag = MenuAction.Refresh });
    items.Add(Note("Changes apply to your next message.\nEach connector action asks for your approval."));
  }

  private void AddConnectorGroup(string title, IEnumerable<ConnectorInfo> connectors)
  {
    var list = connectors.ToList();
    if (list.Count == 0) return;

    if (_connectorMenu.Items.Count > 0) _connectorMenu.Items.Add(new ToolStripSeparator());
    _connectorMenu.Items.Add(new ToolStripMenuItem(title) { Enabled = false, Font = new Font(Font, FontStyle.Bold) });

    foreach (var c in list)
    {
      bool on = ConnectorCatalog.IsEnabled(c.Name);
      string suffix = c.IsConnected ? "" : c.NeedsAuth ? "  (sign-in needed)" : "  (unavailable)";
      _connectorMenu.Items.Add(new ToolStripMenuItem(c.DisplayName + suffix)
      {
        Tag = c,
        Checked = on,
        // Can always be turned off; only turned on when it can actually connect
        Enabled = on || c.IsConnected,
        ToolTipText = c.NeedsAuth
          ? "Connect it in Claude Desktop or claude.ai, then click Refresh list."
          : c.IsConnected ? c.Target : "Claude Code could not connect to this server.",
      });
    }
  }

  private static ToolStripMenuItem Note(string text) =>
    new(text) { Enabled = false, Font = new Font("Segoe UI", 8f, FontStyle.Italic) };

  private enum MenuAction { Refresh, DisableAll }

  private void OnConnectorMenuItemClicked(object? sender, ToolStripItemClickedEventArgs e)
  {
    switch (e.ClickedItem?.Tag)
    {
      case ConnectorInfo c when e.ClickedItem is ToolStripMenuItem item:
        item.Checked = !item.Checked;
        ConnectorCatalog.SetEnabled(c.Name, item.Checked);
        UpdateConnectorButton();
        _keepMenuOpen = true;
        break;
      case MenuAction.DisableAll:
        ConnectorCatalog.DisableAll();
        UpdateConnectorButton();
        break;
      case MenuAction.Refresh:
        ConnectorCatalog.Refresh();
        _keepMenuOpen = true;
        BeginInvoke((Action)RebuildConnectorMenu); // shows "Refreshing…" until the list comes back
        break;
    }
  }

  // ---- Thinking blocks -------------------------------------------------

  /// <summary>Start a thinking block: a "✻ Thinking…" header, rewritten when the block ends.</summary>
  public void BeginThinking()
  {
    EndThinking();
    EndText();
    _thinkingHeaderStart = _log.TextLength;
    const string header = "✻ Thinking…";
    _thinkingHeaderLength = header.Length;
    _thinkingHasText = false;
    _thinkingClock.Restart();
    Append(header, ThinkingColor, italic: true);
    RefreshStatus();
  }

  /// <summary>Stream thinking text (only sent by models that return thinking summaries).</summary>
  public void AppendThinking(string delta)
  {
    if (_thinkingHeaderStart < 0) BeginThinking();
    if (string.IsNullOrEmpty(delta)) return;
    if (!_thinkingHasText)
    {
      delta = delta.TrimStart();
      if (delta.Length == 0) return;
      _thinkingHasText = true;
      delta = "\n" + delta;
    }
    // Indent continuation lines so the thinking reads as one quoted block
    Append(delta.Replace("\r\n", "\n").Replace("\n", "\n    "), ThinkingColor, italic: true);
  }

  /// <summary>Finish the thinking block: header becomes "∴ Thought for Ns".</summary>
  public void EndThinking()
  {
    if (_thinkingHeaderStart < 0) return;
    _thinkingClock.Stop();

    var header = $"∴ Thought for {FormatSeconds(_thinkingClock.Elapsed)}";
    if (_thinkingHeaderStart + _thinkingHeaderLength <= _log.TextLength)
    {
      _log.Select(_thinkingHeaderStart, _thinkingHeaderLength);
      _log.SelectionColor = ThinkingColor;
      _log.SelectionFont = new Font(_log.Font, FontStyle.Italic);
      _log.SelectedText = header;
    }
    _thinkingHeaderStart = -1;
    Append("\n", ThinkingColor);
    RefreshStatus();
  }

  // ---- Streamed assistant text -----------------------------------------

  public void AppendTextDelta(string delta)
  {
    if (_thinkingHeaderStart >= 0) EndThinking();
    if (string.IsNullOrEmpty(delta)) return;
    delta = delta.Replace("\r\n", "\n");

    if (!_textStarted)
    {
      delta = delta.TrimStart();
      if (delta.Length == 0) return;
      _textStarted = true;
    }

    // Hold trailing whitespace until more text arrives
    var trimmed = delta.TrimEnd();
    if (trimmed.Length == 0)
    {
      _pendingWhitespace += delta;
      return;
    }
    Append(_pendingWhitespace + trimmed, ForeColor);
    _pendingWhitespace = delta[trimmed.Length..];
  }

  public void EndText()
  {
    if (!_textStarted) return;
    _textStarted = false;
    _pendingWhitespace = "";
    Append("\n", ForeColor);
  }

  // ---- Whole entries ---------------------------------------------------

  public void AppendUser(string text) { CloseBlocks(); Append("\nYou: " + text + "\n", UserColor, bold: true); }
  public void AppendAssistant(string text) { CloseBlocks(); Append(text + "\n", ForeColor); }
  public void AppendTool(string text) { CloseBlocks(); Append("  " + text + "\n", ToolColor, italic: true); }
  public void AppendInfo(string text) { CloseBlocks(); Append(text + "\n", InfoColor); }
  public void AppendError(string text) { CloseBlocks(); Append(text + "\n", ErrorColor); }

  /// <summary>Show a complete (non-streamed) thinking block.</summary>
  public void AppendThinkingBlock(string text)
  {
    BeginThinking();
    AppendThinking(text);
    EndThinking();
  }

  private void CloseBlocks()
  {
    EndThinking();
    EndText();
  }

  private static string FormatSeconds(TimeSpan t) =>
    t.TotalSeconds < 60 ? $"{Math.Max(1, (int)Math.Round(t.TotalSeconds))}s" : $"{(int)t.TotalMinutes}m {t.Seconds}s";

  private static string FormatTokens(int n) => n < 1000 ? n.ToString() : $"{n / 1000.0:0.0}k";

  protected override void Dispose(bool disposing)
  {
    if (disposing)
    {
      ConnectorCatalog.Changed -= OnConnectorCatalogChanged;
      _spinnerTimer.Dispose();
      _connectorMenu.Dispose();
    }
    base.Dispose(disposing);
  }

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

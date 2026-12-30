using System.Diagnostics;
using System.Drawing;
using System.Text;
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

  /// <summary>The message row's layout (see CLAUDELAYOUT), or null before the palette is created.</summary>
  public static string? LayoutReport() => _control is { IsDisposed: false } c ? c.LayoutReport() : null;

  /// <summary>Update the palette from any thread (no-op if it was never created).</summary>
  public static void Post(Action<ClaudePaletteControl> action)
  {
    UiThread.Post(() =>
    {
      if (_control != null && !_control.IsDisposed) action(_control);
    });
  }
}

/// <summary>
/// Palette content: status line, conversation log, a toolbar (Skills, Connectors and
/// whatever optional features add), input accessories and the input box.
/// Partial so features can add to it in their own files; most only need the public
/// API below and <see cref="IPaletteFeature.Attach"/>.
/// </summary>
internal sealed partial class ClaudePaletteControl : UserControl
{
  private ConversationBox? _log;            // the classic (RichTextBox) view, when the page isn't used
  private readonly ContextMenuStrip _logMenu = new();
  private string _pageSelection = "";        // text selected in the page when its menu was asked for
  private readonly PromptBox _input;
  private readonly PaletteButton _send;
  private readonly PaletteButton _stop;
  private readonly PaletteButton _new;
  private readonly Label _status;
  private readonly ToolStrip _toolbar;
  private readonly FlowLayoutPanel _accessories;
  private readonly ToolStripDropDownButton _connectors;
  private readonly ContextMenuStrip _connectorMenu = new() { ShowItemToolTips = true };
  private bool _keepMenuOpen;
  private readonly ToolStripDropDownButton _skills;
  private readonly ContextMenuStrip _skillMenu = new() { ShowItemToolTips = true };
  private bool _keepSkillMenuOpen;

  private static Color ToolColor => Theme.Current.TextMuted;
  private static Color SpinnerColor => Theme.Current.Spinner;

  private readonly Panel _top;
  private readonly Panel _bottom;
  private readonly FlowLayoutPanel _buttons;
  private int _row, _pad;                 // input row metrics (ApplyMetrics)
  private const int MaxPromptLines = 6;
  private readonly Panel _logHost;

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

  // Turns, collapsible work lines and the recap (see ConversationLog)
  private readonly ConversationLog _conversation;

  public ClaudePaletteControl()
  {
    var theme = Theme.Current;
    Font = theme.CreateFont();

    // The conversation: a WebView2 page (docs/features/faster-palette-ui.md, phase 2), or the classic
    // RichTextBox view when the page is turned off in Settings > Appearance or WebView2 can't start
    ConversationLog.Log ??= PluginLog.Write;
    IConversationPage? page = null;
    if (AppearanceFeature.ClassicConversation) PluginLog.Write("Conversation: classic view (Settings > Appearance).");
    else
    {
      string? why;
      try { page = CreatePage(reason => BeginInvoke(new Action(() => FallBackToClassic(reason))), out why); }
      catch (Exception ex) { why = ex.GetType().Name + ": " + ex.Message; }   // WebView2 assemblies missing
      if (page == null) PluginLog.Write("Conversation: WebView2 not used, classic view instead: " + why);
    }
    if (page != null)
    {
      _conversation = new ConversationLog(page);
      // After a click on a line or link the cursor goes back to the message box, unless the click
      // opened a window (the step viewer has the focus then)
      _conversation.PageClicked += () => BeginInvoke(new Action(() => { if (page.Control.ContainsFocus) FocusInput(); }));
      _conversation.MenuRequested += (point, selection) => { _pageSelection = selection; _logMenu.Show(page.Control, point); };
    }
    else
    {
      var box = CreateClassicView();
      _conversation = new ConversationLog(box);
      box.CodeSpans = _conversation.InlineCodeSpans;
      box.CodeBlocks = _conversation.CodeBlockSpans;
    }

    _conversation.StepClicked += (turn, step) => StepViewer.ShowStep(_conversation, turn, step);
    _conversation.StepsChanged += turn => StepViewer.TurnChanged(turn);

    var logMenu = _logMenu;
    var viewer = new ToolStripMenuItem("Open step viewer", null, (_, _) => StepViewer.ShowStep(_conversation, null, null));
    var expandAll = new ToolStripMenuItem("Expand all steps", null, (_, _) => _conversation.SetAll(expanded: true));
    var collapseAll = new ToolStripMenuItem("Collapse all steps", null, (_, _) => _conversation.SetAll(expanded: false));
    var copy = new ToolStripMenuItem("Copy", null, (_, _) =>
    {
      if (_log != null) _log.Copy();
      else if (_pageSelection.Length > 0) Clipboard.SetText(_pageSelection);
    });
    logMenu.Items.AddRange(new ToolStripItem[] { viewer, new ToolStripSeparator(), expandAll, collapseAll, new ToolStripSeparator(), copy });
    logMenu.Opening += (_, _) =>
    {
      viewer.Enabled = _conversation.Turns.Any(t => t.ToolSteps.Any());
      expandAll.Enabled = _conversation.AnyCollapsed;
      collapseAll.Enabled = _conversation.AnyExpanded;
      copy.Enabled = _log != null ? _log.SelectionLength > 0 : _pageSelection.Length > 0;
    };
    PaletteRenderer.Attach(logMenu);

    _status = new Label { Dock = DockStyle.Fill, Padding = new Padding(4, 5, 4, 0), ForeColor = ToolColor, Text = "Ready", AutoEllipsis = true };

    _connectors = new ToolStripDropDownButton { DropDown = _connectorMenu };
    _connectorMenu.Opening += (_, _) => RebuildConnectorMenu();
    _connectorMenu.ItemClicked += OnConnectorMenuItemClicked;
    _connectorMenu.Closing += (_, e) =>
    {
      // Keep the menu open while ticking connectors on and off
      if (_keepMenuOpen && e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true;
      _keepMenuOpen = false;
    };
    ConnectorCatalog.Changed += OnConnectorCatalogChanged;
    UpdateConnectorButton();

    _skills = new ToolStripDropDownButton { DropDown = _skillMenu };
    _skillMenu.Opening += (_, _) => RebuildSkillMenu();
    _skillMenu.ItemClicked += OnSkillMenuItemClicked;
    _skillMenu.Closing += (_, e) =>
    {
      // Keep the menu open while ticking skills on and off
      if (_keepSkillMenuOpen && e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true;
      _keepSkillMenuOpen = false;
    };
    SkillCatalog.Changed += OnSkillCatalogChanged;
    UpdateSkillButton();

    _top = new Panel { Dock = DockStyle.Top, Height = 26 };
    _top.Controls.Add(_status);
    _spinnerTimer.Tick += (_, _) => { _spinnerFrame = (_spinnerFrame + 1) % SpinnerFrames.Length; RefreshStatus(); };

    _input = new PromptBox { Dock = DockStyle.Fill };
    _input.Submitted += () => Submit(newConversation: false);
    _input.TextChanged += (_, _) => InputTextChanged?.Invoke();

    // One line of the input row: as tall as a standard bordered text box (the box itself is multiline)
    int rowHeight = Font.Height + 8;
    _input.LinesChanged += UpdateInputHeight;
    // The box sits in a frame whose border turns the accent color while typing
    var inputFrame = new FieldFrame(_input) { Dock = DockStyle.Fill };
    // Square icon buttons; hovering shows what each does
    var tips = new ToolTip();
    PaletteButton RowButton(string text, ButtonIcon icon, string tip)
    {
      var button = new PaletteButton { Text = text, Icon = icon, AutoSize = false, Size = new Size(rowHeight, rowHeight), Margin = new Padding(4, 0, 0, 0) };
      tips.SetToolTip(button, tip);
      return button;
    }
    _send = RowButton("Send", ButtonIcon.Send, "Send (Enter)\nShift+Enter for a new line");
    _send.Primary = true;
    _send.Click += (_, _) => Submit(newConversation: false);
    _stop = RowButton("Stop", ButtonIcon.Stop, "Stop");
    _stop.Enabled = false;
    _stop.Click += (_, _) => ClaudeSession.Stop();
    _new = RowButton("New", ButtonIcon.New, "New conversation");
    _new.Click += (_, _) => ClaudeSession.ResetConversation();

    _buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = Padding.Empty, Margin = Padding.Empty };
    var buttons = _buttons;
    buttons.Controls.AddRange(new Control[] { _send, _stop, _new });

    _bottom = new Panel { Dock = DockStyle.Bottom, Height = rowHeight + 8, Padding = new Padding(4) };
    _bottom.Controls.Add(inputFrame);
    _bottom.Controls.Add(buttons);

    // Toolbar above the input, in ToolbarSlot order.
    // Items that don't fit wrap onto another row.
    _toolbar = new ToolStrip
    {
      Dock = DockStyle.Bottom,
      GripStyle = ToolStripGripStyle.Hidden,
      Renderer = PaletteRenderer.Instance,
      // Wrap onto more rows instead of an overflow (») menu: WinForms always lays that menu out as a clipped grid,
      // and the items behind it (Skills, Connectors, Model, Settings...) were easy to miss
      LayoutStyle = ToolStripLayoutStyle.Flow,
      CanOverflow = false,
      ShowItemToolTips = true,
      Padding = new Padding(2, 1, 2, 1),
    };
    // Every toolbar menu (features' too, and the overflow menu) is drawn in the theme
    _toolbar.ItemAdded += (_, e) => { if (e.Item != null) PaletteRenderer.AttachItem(e.Item); };
    PaletteRenderer.Attach(_toolbar.OverflowButton.DropDown);
    _toolbar.OverflowButton.Padding = new Padding(4, 0, 4, 0);
    _toolbar.OverflowButton.ToolTipText = "More";
    AddToolbarItem(_skills, ToolbarSlot.Skills);
    AddToolbarItem(_connectors, ToolbarSlot.Connectors);

    // Input accessories: chips such as "3 objects selected ✕". The row stays Visible and
    // collapses to zero height when empty: inside a hidden panel every chip reports
    // Visible == false, so a hidden row could never notice a chip being shown.
    _accessories = new FlowLayoutPanel
    {
      Dock = DockStyle.Bottom,
      AutoSize = true,
      AutoSizeMode = AutoSizeMode.GrowAndShrink,
      WrapContents = true,
      Padding = Padding.Empty,
      MinimumSize = Size.Empty,
    };
    _accessories.ControlAdded += (_, e) => { e.Control!.VisibleChanged += (_, _) => UpdateAccessories(); UpdateAccessories(); };
    _accessories.ControlRemoved += (_, _) => UpdateAccessories();

    // Inset like Autodesk's panels; the host takes the palette's background color
    _logHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 2, 0) };
    _logHost.Controls.Add(_conversation.View);
    Controls.Add(_logHost);
    Controls.Add(_top);
    Controls.Add(_toolbar);
    Controls.Add(_accessories);
    Controls.Add(_bottom);

    ApplyColors(theme);
    ApplyMetrics(theme);
    Theme.Changed += OnThemeChanged;
    Disposed += (_, _) => Theme.Changed -= OnThemeChanged;

    AppendInfo("Ask Claude about the active drawing. Type below. Changes to the drawing need your approval.");

    // Civil 3D closed while a script ran last session (see ScriptCrashMarker): say which one, once
    if (ScriptCrashMarker.Pending is { } crash)
    {
      ScriptCrashMarker.Pending = null;
      AppendError(
        $"Civil 3D closed while running \"{crash.Title}\" ({(crash.ReadOnly ? "query" : "change")}, {crash.Started:g}). " +
        $"The script is saved for review in {crash.SavedTo}. If it's a repeatable crash, ask Claude to add a lesson about it.");
    }

    // Files dropped on the palette or pasted into the message box (see ClaudePalette.Files.cs)
    EnableFileDrops();

    // Optional features add their toolbar items and hooks
    PaletteFeatures.ForEach(f => f.Attach(this));

    // Keep AutoCAD's MFC dialog-key handling out of the palette (see DialogKeyGuard)
    DialogKeyGuard.Protect(this);
  }

  // ---- Theme -------------------------------------------------------------

  private void OnThemeChanged(PaletteTheme old, PaletteTheme now)
  {
    // The conversation first: it sets its own font, so the palette's new font can't reset it
    _conversation.ApplyTheme(old, now);
    if (Font.Name != now.CreateFont().Name || Math.Abs(Font.Size - now.FontSize) > 0.01f) Font = now.CreateFont();
    ApplyColors(now);
    ApplyMetrics(now);
    RefreshStatus();
  }

  /// <summary>Sizes that follow the font and density: the input row, its buttons, the status strip, the conversation inset.</summary>
  private void ApplyMetrics(PaletteTheme theme)
  {
    bool compact = theme.Compact;
    // As tall as a standard bordered text box in this font
    int row = Font.Height + (compact ? 5 : 8);
    int pad = compact ? 2 : 4;
    _row = row;
    _pad = pad;
    foreach (var button in new[] { _send, _stop, _new }) button.Size = new Size(row, row);
    _bottom.Padding = new Padding(pad);
    UpdateInputHeight();
    _top.Height = Font.Height + (compact ? 6 : 11);
    _status.Padding = new Padding(compact ? 6 : 8, compact ? 3 : 5, 4, 0);
    _logHost.Padding = compact ? new Padding(4, 2, 2, 0) : new Padding(8, 6, 2, 0);
    PerformLayout();
  }

  /// <summary>The input row grows with the prompt, up to <see cref="MaxPromptLines"/> lines, then scrolls; the buttons stay at the bottom.</summary>
  private bool _scrollBarsPending;

  private void UpdateInputHeight()
  {
    if (_row == 0) return;
    int needed = _input.LinesNeeded;
    int lines = Math.Clamp(needed, 1, MaxPromptLines);
    int height = _row + (lines - 1) * _input.Font.Height;
    var scroll = needed > MaxPromptLines ? ScrollBars.Vertical : ScrollBars.None;
    if (_input.ScrollBars != scroll && !_input.IsHandleCreated) _input.ScrollBars = scroll;
    else if (_input.ScrollBars != scroll && !_scrollBarsPending)
    {
      // Setting ScrollBars recreates the box's window handle. This runs from the box's own text-changed
      // message (inside its WndProc), so changing it here destroys the window mid-message: Win32Exception
      // 1400 "Error creating window handle". Change it after the message is done.
      _scrollBarsPending = true;
      _input.BeginInvoke(() =>
      {
        _scrollBarsPending = false;
        if (_input.IsDisposed) return;
        var now = _input.LinesNeeded > MaxPromptLines ? ScrollBars.Vertical : ScrollBars.None;
        if (_input.ScrollBars != now) _input.ScrollBars = now;
      });
    }
    if (_bottom.Height != height + _pad * 2) _bottom.Height = height + _pad * 2;
    _buttons.Padding = new Padding(0, height - _row, 0, 0);
  }

  /// <summary>Colors of the palette's own controls (chips and features theme themselves).</summary>
  private void ApplyColors(PaletteTheme theme)
  {
    BackColor = theme.Background;
    _logHost.BackColor = theme.Background;
    _top.BackColor = theme.Header;
    _status.ForeColor = IsBusy ? theme.Spinner : theme.TextMuted;
    _toolbar.BackColor = theme.Panel;
    _toolbar.ForeColor = theme.Text;
    _accessories.BackColor = theme.Panel;
    _bottom.BackColor = theme.Panel;
    foreach (Control c in _bottom.Controls) if (c is FlowLayoutPanel row) row.BackColor = theme.Panel;
    foreach (var button in new[] { _send, _stop, _new }) button.Invalidate();
    Invalidate(true);
  }

  // ---- For features ------------------------------------------------------

  /// <summary>The conversation: turns, steps, turn events, footer lines and links.</summary>
  public ConversationLog Conversation => _conversation;

  private readonly Dictionary<ToolStripItem, int> _toolbarSlots = new();

  /// <summary>Add an item to the toolbar above the input, placed by its <see cref="ToolbarSlot"/>.</summary>
  public void AddToolbarItem(ToolStripItem item, int slot)
  {
    _toolbarSlots[item] = slot;
    int index = 0;
    while (index < _toolbar.Items.Count
           && _toolbarSlots.TryGetValue(_toolbar.Items[index], out int other) && other <= slot)
      index++;
    _toolbar.Items.Insert(index, item);
  }

  /// <summary>The control the conversation is drawn in, for hover effects (see <see cref="ConversationLog.PromptAt"/>).</summary>
  public Control ConversationView => _conversation.View;

  /// <summary>Add a control (e.g. a chip) to the row just above the input. The row hides when nothing in it is visible.</summary>
  public void AddInputAccessory(Control control) => _accessories.Controls.Add(control);

  /// <summary>The text in the input box.</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public string InputText
  {
    get => _input.Text;
    set { _input.Text = value; _input.SelectionStart = _input.TextLength; }
  }

  public void FocusInput() => _input.Focus();

  /// <summary>The text in the input box changed (typing, or set from code).</summary>
  public event Action? InputTextChanged;

  /// <summary>Gets first pick of Up, Down, Tab, Enter and Esc in the input box (see <see cref="PromptBox.KeyIntercept"/>).</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public Func<System.Windows.Forms.Keys, bool>? InputKeyHandler
  {
    get => _input.KeyIntercept;
    set => _input.KeyIntercept = value;
  }

  /// <summary>
  /// Sees the text before it is sent. Return true when it was handled (such as a slash command); the
  /// handler then decides whether the box is cleared.
  /// </summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public Func<string, bool>? BeforeSubmit { get; set; }

  /// <summary>Add a panel directly above the input row (below the accessories); it takes space only while visible.</summary>
  public void AddInputPanel(Control panel)
  {
    Controls.Add(panel);
    Controls.SetChildIndex(_bottom, Controls.Count - 1);   // the input row stays outermost
  }

  /// <summary>Send a Claude Code slash command as it is (it answers without a model turn).</summary>
  public void SendCommand(string text) => ClaudeSession.Start(text, newConversation: false, displayText: text, passThrough: true);

  /// <summary>Send a prompt as if typed (ignored while Claude is busy, with a message).</summary>
  public void Send(string prompt, string? displayText = null) => ClaudeSession.Start(prompt, newConversation: false, displayText);

  /// <summary>True while a Claude turn is running.</summary>
  public bool IsBusy { get; private set; }

  /// <summary>Raised when a turn starts (true) or ends (false).</summary>
  public event Action<bool>? BusyChanged;

  private void UpdateAccessories()
  {
    bool any = _accessories.Controls.Cast<Control>().Any(c => c.Visible);
    var padding = any ? new Padding(4, 2, 4, 0) : Padding.Empty;
    if (_accessories.Padding != padding) _accessories.Padding = padding;
    _accessories.PerformLayout();
    PerformLayout();
  }

  private void Submit(bool newConversation)
  {
    var text = _input.Text.Trim();
    if (text.Length == 0) return;
    // While Claude's question is open, what's typed is the answer to it
    if (!newConversation && AnswerQuestion(text, out bool accepted)) { if (accepted) _input.Clear(); return; }
    // Slash commands first: some (like /stop) run while Claude works, and they keep their text when they can't
    if (!newConversation && BeforeSubmit?.Invoke(text) == true) return;
    if (IsBusy || ClaudeSession.IsRunning)
    {
      // Don't send, and don't clear: the message stays in the box to send when the turn is over
      AppendInfo("Claude is still working, so your message wasn't sent. It's still in the box: send it when Claude is done, or click Stop.");
      return;
    }
    _input.Clear();
    ClaudeSession.Start(text, newConversation);
  }

  public void SetBusy(bool busy)
  {
    _send.Enabled = !busy;
    _new.Enabled = !busy;
    _stop.Enabled = busy;
    IsBusy = busy;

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
      // The turn is over (or was stopped): a question still open can't be answered any more
      CloseQuestions();
      // Draw the turn with its recap and footer
      _conversation.EndTurn();
      _spinnerTimer.Stop();
      _turnClock.Stop();
      _status.ForeColor = ToolColor;
    }
    RefreshStatus();
    BusyChanged?.Invoke(busy);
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

    string verb = _conversation.IsThinking ? "Thinking" : _activity ?? _turnVerb;
    var details = new List<string> { FormatSeconds(_turnClock.Elapsed) };
    if (_tokens > 0) details.Add($"↓ {FormatTokens(_tokens)} tokens");
    _status.Text = $"{SpinnerFrames[_spinnerFrame]} {verb}… ({string.Join(" · ", details)})";
  }

  // ---- Skills menu -----------------------------------------------------

  private void UpdateSkillButton()
  {
    int n = SkillCatalog.Enabled.Count;
    _skills.Text = n == 0 ? "Skills" : $"Skills ({n})";
  }

  private void OnSkillCatalogChanged() => UiThread.Post(() =>
  {
    if (IsDisposed) return;
    UpdateSkillButton();
    if (_skillMenu.Visible) RebuildSkillMenu();
  });

  private enum SkillAction { Refresh, DisableAll }

  private void RebuildSkillMenu()
  {
    var items = _skillMenu.Items;
    items.Clear();

    var known = SkillCatalog.Known;
    if (known.Count == 0)
    {
      items.Add(Note("No skills found in %USERPROFILE%\\.claude\\skills.\nBuilt-in skills appear after your first message."));
    }

    AddSkillGroup(items, "Your skills", known.Where(s => s.Source == SkillInfo.User));
    AddSkillGroup(items, "claude.ai skills", known.Where(s => s.Source == SkillInfo.ClaudeAi));

    // Built-in Claude Code skills are mostly about coding, so keep them out of the way in a submenu
    var builtIn = known.Where(s => s.Source == SkillInfo.BuiltIn).ToList();
    if (builtIn.Count > 0)
    {
      if (items.Count > 0) items.Add(new ToolStripSeparator());
      int on = builtIn.Count(s => SkillCatalog.IsEnabled(s.Name));
      var sub = new ToolStripMenuItem(on > 0 ? $"Built-in Claude Code skills ({on} on)" : "Built-in Claude Code skills");
      sub.DropDown = new ToolStripDropDownMenu { ShowItemToolTips = true };
      sub.DropDownItemClicked += OnSkillMenuItemClicked;
      AddSkillItems(sub.DropDownItems, builtIn);
      items.Add(sub);
    }

    items.Add(new ToolStripSeparator());
    items.Add(new ToolStripMenuItem("Turn all off") { Tag = SkillAction.DisableAll, Enabled = SkillCatalog.Enabled.Count > 0 });
    items.Add(new ToolStripMenuItem("Refresh list") { Tag = SkillAction.Refresh });
    items.Add(Note("Changes apply to your next message.\nClaude here has no file or shell tools, so skills\nmarked \"limited\" may only partly work."));
  }

  private void AddSkillGroup(ToolStripItemCollection items, string title, IEnumerable<SkillInfo> skills)
  {
    var list = skills.ToList();
    if (list.Count == 0) return;
    if (items.Count > 0) items.Add(new ToolStripSeparator());
    items.Add(new ToolStripMenuItem(title) { Enabled = false, Font = new Font(Font, FontStyle.Bold) });
    AddSkillItems(items, list);
  }

  private static void AddSkillItems(ToolStripItemCollection items, IEnumerable<SkillInfo> skills)
  {
    foreach (var s in skills)
    {
      var tip = s.Description ?? s.Name;
      if (tip.Length > 300) tip = tip[..300].TrimEnd() + "…";
      if (s.IsLimited) tip += "\n\n" + LimitedReason(s);
      items.Add(new ToolStripMenuItem(s.DisplayName + (s.IsLimited ? "  (limited)" : ""))
      {
        Tag = s,
        Checked = SkillCatalog.IsEnabled(s.Name),
        ToolTipText = WrapTip(tip),
      });
    }
  }

  private static string LimitedReason(SkillInfo s) => s.HasExtraFiles
    ? "Limited: this skill comes with scripts or other files, which Claude can't use from the palette."
    : "Limited: a built-in Claude Code skill. Most need file or shell tools, which the palette doesn't give Claude.";

  /// <summary>Tooltips don't wrap on their own; break long descriptions into lines.</summary>
  private static string WrapTip(string text, int width = 70)
  {
    var lines = new List<string>();
    foreach (var paragraph in text.Split('\n'))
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

  private void OnSkillMenuItemClicked(object? sender, ToolStripItemClickedEventArgs e)
  {
    switch (e.ClickedItem?.Tag)
    {
      case SkillInfo s when e.ClickedItem is ToolStripMenuItem item:
        // A limited skill can start and then stop partway: say so before turning it on
        if (!item.Checked && s.IsLimited && MessageBox.Show(this,
              $"{LimitedReason(s)}\n\nClaude may start {s.DisplayName}, then skip steps or stop partway. Turn it on anyway?",
              "Limited skill", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
          break;
        item.Checked = !item.Checked;
        SkillCatalog.SetEnabled(s.Name, item.Checked);
        UpdateSkillButton();
        _keepSkillMenuOpen = true;
        // Keep a submenu open too
        if (sender is ToolStripMenuItem parent) BeginInvoke(() => parent.ShowDropDown());
        break;
      case SkillAction.DisableAll:
        SkillCatalog.DisableAll();
        UpdateSkillButton();
        break;
      case SkillAction.Refresh:
        _keepSkillMenuOpen = true;
        SkillCatalog.Refresh();
        BeginInvoke((Action)RebuildSkillMenu);
        break;
    }
  }

  // ---- Connectors menu -------------------------------------------------

  private void UpdateConnectorButton()
  {
    int n = ConnectorCatalog.Enabled.Count;
    _connectors.Text = n == 0 ? "Connectors" : $"Connectors ({n})";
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
    items.Add(Note("Connectors stay on until you turn them off. Their tools load only when Claude\nlooks one up. Changes apply to your next message.\nConnector actions follow your approval settings."));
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
      var cost = ConnectorInfo.CostText(ConnectorCatalog.ToolCount(c.Name));
      string suffix = c.IsConnected ? (cost.Length > 0 ? "  " + cost + " when used" : "") : c.NeedsAuth ? "  (sign-in needed)" : "  (unavailable)";
      _connectorMenu.Items.Add(new ToolStripMenuItem(c.DisplayName + suffix)
      {
        Tag = c,
        Checked = on,
        // Can always be turned off; only turned on when it can actually connect
        Enabled = on || c.IsConnected,
        ToolTipText = c.NeedsAuth
          ? "Connect it in Claude Desktop or claude.ai, then click Refresh list."
          : c.IsConnected
            ? c.Target + "\n\nIts tools load only when Claude looks one up, so turning it on costs little until then." +
              (cost.Length > 0 ? " Once loaded, they add " + cost + " to the conversation." : " Its size shows here after it has been on once.")
            : "Claude Code could not connect to this server.",
      });
    }
  }

  private static ToolStripItem Note(string text) => new MenuNote(text);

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

  // ---- Conversation (drawn by ConversationLog) ---------------------------

  public void AppendUser(string text) => _conversation.BeginTurn(text);
  public void AppendAssistant(string text) => _conversation.AppendAssistant(text);
  public void AppendInfo(string text) => _conversation.AppendInfo(text);

  /// <summary>Empty the on-screen log (not while Claude is working).</summary>
  public void ClearLog()
  {
    if (IsBusy) return;
    _conversation.Clear();
  }
  public void AppendError(string text) => _conversation.AppendError(text);

  /// <summary>Something the palette didn't do and why (e.g. a file it won't attach): plain text with a mark, not an error.</summary>
  public void AppendNotice(string text) => _conversation.AppendNotice(text);

  /// <summary>A tool call, filed under its work line ("Read the drawing", "Used Microsoft 365"…).</summary>
  public void AppendToolCall(string toolName, string summary, string? toolUseId = null, System.Text.Json.Nodes.JsonObject? input = null) =>
    _conversation.AppendToolCall(toolName, summary, toolUseId, input);

  /// <summary>What a tool call returned (or its error), matched to the step by id.</summary>
  public void AppendToolResult(string? toolUseId, string result, bool isError) =>
    _conversation.AppendToolResult(toolUseId, result, isError);

  /// <summary>The user's answer in the approval dialog.</summary>
  public void NoteApproval(bool approved, string what, bool automatic = false) => _conversation.NoteApproval(approved, what, automatic);

  /// <summary>A quiet line at the end of the turn, e.g. "done in 4.2s".</summary>
  public void AppendFooter(string text) => _conversation.AppendFooter(text);

  public void BeginThinking() { _conversation.BeginThinking(); RefreshStatus(); }
  public void AppendThinking(string delta) => _conversation.AppendThinking(delta);
  public void EndThinking() { _conversation.EndThinking(); RefreshStatus(); }

  /// <summary>A complete (non-streamed) thinking block.</summary>
  public void AppendThinkingBlock(string text)
  {
    _conversation.BeginThinking();
    _conversation.AppendThinking(text);
    _conversation.EndThinking();
  }

  public void AppendTextDelta(string delta) { _conversation.AppendTextDelta(delta); RefreshStatus(); }

  /// <summary>End of a streamed text block. Nothing to do: the turn decides at the end what is recap.</summary>
  public void EndText() { }

  private static string FormatSeconds(TimeSpan t) => ConversationLog.FormatSeconds(t);

  private static string FormatTokens(int n) => n < 1000 ? n.ToString() : $"{n / 1000.0:0.0}k";

  protected override void Dispose(bool disposing)
  {
    if (disposing)
    {
      ConnectorCatalog.Changed -= OnConnectorCatalogChanged;
      SkillCatalog.Changed -= OnSkillCatalogChanged;
      _skillMenu.Dispose();
      _spinnerTimer.Dispose();
      _connectorMenu.Dispose();
    }
    base.Dispose(disposing);
  }
}

/// <summary>Left-to-right order of the palette toolbar. Items that don't fit overflow from the right.</summary>
internal static class ToolbarSlot
{
  public const int AttachView = 10;
  public const int AttachFile = 11;
  public const int PlanFirst = 20;
  public const int Prompts = 30;
  public const int Commands = 40;
  public const int Notes = 50;
  public const int History = 60;
  public const int Skills = 70;
  public const int Connectors = 80;
  public const int Model = 90;
  public const int Usage = 100;
  public const int Settings = 110;
}

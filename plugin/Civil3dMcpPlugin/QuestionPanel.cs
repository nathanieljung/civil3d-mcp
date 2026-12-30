using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// Claude's questions (AskUserQuestion), shown above the message box one at a time: the question,
/// step dots when there are several, a full-width row per choice (click to answer; with several
/// allowed, click to pick and then Submit), Back (to the previous question, its answer shown picked),
/// Skip (this question; the others still come) and Skip
/// all. An answer of the user's own goes in the message box (<see cref="AnswerWithText"/>). Not a
/// dialog, so the conversation can be scrolled and the drawing used while answering.
/// </summary>
internal sealed class QuestionPanel : Panel
{
  private readonly TableLayoutPanel _stack = new()
  {
    ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = Padding.Empty, Padding = Padding.Empty,
  };
  // A thin accent strip along the top (the conversation needs you here), then the content, padded
  private readonly Panel _strip = new() { Dock = DockStyle.Top, Height = 2 };
  private readonly Panel _body = new() { Dock = DockStyle.Fill, Padding = new Padding(12, 9, 12, 8) };
  private List<AskQuestion> _questions = new();
  private readonly Dictionary<string, string> _answers = new();
  private readonly HashSet<string> _picked = new();
  private int _index;
  private Action<Dictionary<string, string>?>? _done;

  public QuestionPanel()
  {
    Visible = false;
    Dock = DockStyle.Bottom;
    DoubleBuffered = true;
    _body.Controls.Add(_stack);
    Controls.Add(_body);
    Controls.Add(_strip);   // added last, so it docks first: on top
    Resize += (_, _) => Fit();
    Theme.Changed += OnThemeChanged;
  }

  private void OnThemeChanged(PaletteTheme old, PaletteTheme now) { if (IsOpen) Build(); }

  protected override void Dispose(bool disposing)
  {
    if (disposing) Theme.Changed -= OnThemeChanged;
    base.Dispose(disposing);
  }

  /// <summary>True while questions wait for an answer.</summary>
  public bool IsOpen => _done != null;

  /// <summary>Show <paramref name="questions"/>; <paramref name="done"/> gets the answers, or null when skipped or closed.</summary>
  public void Open(List<AskQuestion> questions, Action<Dictionary<string, string>?> done)
  {
    Finish(null);   // an older set still open: it's over
    _questions = questions;
    _answers.Clear();
    _picked.Clear();
    _index = 0;
    _done = done;
    Build();
    Visible = true;
  }

  /// <summary>Close without answers (Stop, the turn ended, a timeout).</summary>
  public void Close() => Finish(null);

  /// <summary>The user's own answer to the current question, typed in the message box.</summary>
  public void AnswerWithText(string text)
  {
    if (!IsOpen || text.Trim().Length == 0) return;
    Answer(text.Trim());
  }

  private void Answer(string answer)
  {
    _answers[_questions[_index].Text] = answer;
    if (++_index < _questions.Count) { ShowCurrent(); return; }
    // Every question skipped: the whole set was skipped
    bool allSkipped = _questions.All(q => _answers.GetValueOrDefault(q.Text) == AskQuestions.Skipped);
    Finish(allSkipped ? null : new Dictionary<string, string>(_answers));
  }

  /// <summary>Skip this question, or (<paramref name="rest"/>) it and every one after it.</summary>
  private void Skip(bool rest)
  {
    do Answer(AskQuestions.Skipped);
    while (rest && IsOpen);
  }

  /// <summary>Back to the previous question, with its earlier answer shown picked.</summary>
  private void Back()
  {
    if (_index == 0) return;
    _index--;
    ShowCurrent();
  }

  /// <summary>Draw the current question, with any earlier answer to it (after Back) shown picked.</summary>
  private void ShowCurrent()
  {
    _picked.Clear();
    var q = _questions[_index];
    if (_answers.TryGetValue(q.Text, out var earlier) && earlier != AskQuestions.Skipped)
    {
      var labels = q.Options.Select(o => o.Label).ToHashSet();
      foreach (var choice in q.MultiSelect ? earlier.Split(", ") : new[] { earlier })
        if (labels.Contains(choice)) _picked.Add(choice);
    }
    Build();
  }

  private void Finish(Dictionary<string, string>? answers)
  {
    var done = _done;
    _done = null;
    Visible = false;
    Clear();
    done?.Invoke(answers);
  }

  private void Clear()
  {
    var old = _stack.Controls.Cast<Control>().ToList();
    _stack.Controls.Clear();
    foreach (var c in old) c.Dispose();
  }

  private void Build()
  {
    var t = Theme.Current;
    BackColor = _body.BackColor = t.Background;
    _strip.BackColor = t.Accent;
    _stack.SuspendLayout();
    Clear();
    var q = _questions[_index];

    // The question, with step dots on the right when there are several
    var head = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 0, 0, 8), Padding = Padding.Empty };
    head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
    head.Controls.Add(new Label
    {
      Text = q.Text, AutoSize = true, UseMnemonic = false, ForeColor = t.Text, Font = new Font(Font, FontStyle.Bold), Margin = Padding.Empty,
    }, 0, 0);
    if (_questions.Count > 1) head.Controls.Add(new StepDots(_questions.Count, _index) { Margin = new Padding(10, 4, 0, 0) }, 1, 0);
    _stack.Controls.Add(head);

    PaletteButton? submit = null;
    foreach (var option in q.Options)
    {
      var row = new OptionRow(option, q.MultiSelect) { Font = Font, Picked = _picked.Contains(option.Label), Margin = new Padding(0, 0, 0, 5) };
      row.Click += (_, _) =>
      {
        if (!q.MultiSelect) { Answer(option.Label); return; }
        if (!_picked.Remove(option.Label)) _picked.Add(option.Label);
        row.Picked = _picked.Contains(option.Label);
        if (submit != null) submit.Enabled = _picked.Count > 0;
      };
      _stack.Controls.Add(row);
    }

    // Submit (several allowed) and the hint for an answer of one's own; Skip and Skip all on the right
    var foot = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 3, 0, 0), Padding = Padding.Empty };
    foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
    var left = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = Padding.Empty };
    int textTop = q.MultiSelect ? 6 : 2;
    if (q.MultiSelect)
    {
      submit = new PaletteButton
      {
        Text = "Submit", Primary = true, Enabled = _picked.Count > 0, AutoSize = true, MinimumSize = new Size(0, Font.Height + 10),
        Padding = new Padding(12, 2, 12, 2), Margin = new Padding(0, 0, 10, 0),
      };
      submit.Click += (_, _) => { if (_picked.Count > 0) Answer(AskQuestions.Join(q.Options.Select(o => o.Label).Where(_picked.Contains))); };
      left.Controls.Add(submit);
    }
    left.Controls.Add(new Label
    {
      Text = q.Options.Count > 0 ? "or type your own answer below" : "Type your answer in the box below and press Enter",
      AutoSize = true, UseMnemonic = false, ForeColor = t.TextDetail, Margin = new Padding(0, textTop, 0, 0),
    });
    foot.Controls.Add(left, 0, 0);

    var right = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
    var tips = new ToolTip();
    foot.Disposed += (_, _) => tips.Dispose();
    var underline = new Font(Font, FontStyle.Underline);
    foot.Disposed += (_, _) => underline.Dispose();
    void Quiet(string text, string tip, Action click)
    {
      var link = new Label { Text = text, AutoSize = true, ForeColor = t.TextMuted, Cursor = Cursors.Hand, Margin = new Padding(12, textTop, 0, 0) };
      link.MouseEnter += (_, _) => { link.ForeColor = t.Text; link.Font = underline; };
      link.MouseLeave += (_, _) => { link.ForeColor = t.TextMuted; link.Font = Font; };
      link.Click += (_, _) => click();
      tips.SetToolTip(link, tip);
      right.Controls.Add(link);
    }
    bool more = _index < _questions.Count - 1;
    if (_index > 0) Quiet("Back", "Go back to the previous question", Back);
    Quiet("Skip", more ? "Don't answer this one and go to the next question" : "Don't answer: Claude carries on with its best judgment", () => Skip(rest: false));
    if (more) Quiet("Skip all", "Don't answer this or the remaining questions", () => Skip(rest: true));
    foot.Controls.Add(right, 1, 0);
    _stack.Controls.Add(foot);

    _stack.ResumeLayout();
    Fit();
  }

  /// <summary>Wrap text to the palette's width and fit the panel's height to what it holds.</summary>
  private void Fit()
  {
    int width = Math.Max(160, ClientSize.Width - _body.Padding.Horizontal);
    foreach (Control c in _stack.Controls)
    {
      if (c is OptionRow row) { row.FitTo(width); continue; }
      if (c is not TableLayoutPanel table) continue;
      table.MinimumSize = table.MaximumSize = new Size(width, 0);
      int side = table.GetControlFromPosition(1, 0) is { } r ? r.PreferredSize.Width + r.Margin.Horizontal : 0;
      var first = table.GetControlFromPosition(0, 0);
      if (first != null) first.MaximumSize = new Size(Math.Max(80, width - side), 0);
    }
    Height = _strip.Height + _stack.GetPreferredSize(new Size(width, 0)).Height + _body.Padding.Vertical;
    Invalidate();
  }

  /// <summary>One choice: its label, and its description under it, as one large click target.</summary>
  private sealed class OptionRow : Control
  {
    private readonly AskOption _option;
    private readonly bool _multi;
    private bool _hover, _picked;
    private Font? _bold;
    private const int PadX = 10, PadY = 6, Gap = 1, Check = 20;
    private const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

    public OptionRow(AskOption option, bool multi)
    {
      _option = option;
      _multi = multi;
      SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
               ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
      Cursor = Cursors.Hand;
      AccessibleRole = multi ? AccessibleRole.CheckButton : AccessibleRole.PushButton;
      AccessibleName = option.Label;
      AccessibleDescription = option.Description;
      TabStop = true;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Picked { get => _picked; set { _picked = value; Invalidate(); } }

    private Font Bold => _bold ??= new Font(Font, FontStyle.Bold);

    protected override void OnFontChanged(EventArgs e) { _bold?.Dispose(); _bold = null; base.OnFontChanged(e); }

    protected override void Dispose(bool disposing)
    {
      if (disposing) _bold?.Dispose();
      base.Dispose(disposing);
    }

    private int TextWidth(int width) => Math.Max(40, width - 2 * PadX - (_multi ? Check : 0));

    public void FitTo(int width)
    {
      int h = TextRenderer.MeasureText(_option.Label, Bold, new Size(TextWidth(width), 0), Flags).Height;
      if (_option.Description.Length > 0) h += Gap + TextRenderer.MeasureText(_option.Description, Font, new Size(TextWidth(width), 0), Flags).Height;
      Size = new Size(width, h + 2 * PadY);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override bool IsInputKey(Keys key) => key is Keys.Enter or Keys.Space || base.IsInputKey(key);
    protected override void OnKeyDown(KeyEventArgs e)
    {
      if (e.KeyCode is Keys.Enter or Keys.Space) { OnClick(EventArgs.Empty); e.Handled = true; }
      base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
      var g = e.Graphics;
      var t = Theme.Current;
      g.Clear(Parent?.BackColor ?? t.Background);
      g.SmoothingMode = SmoothingMode.AntiAlias;

      var back = _picked ? Blend(t.Accent, t.Background, 0.16) : _hover ? t.ButtonHover : t.Button;
      var edge = _picked || _hover || Focused ? t.Accent : t.ButtonBorder;
      using (var path = Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 6))
      {
        using var fill = new SolidBrush(back);
        g.FillPath(fill, path);
        using var pen = new Pen(edge, _picked ? 1.5f : 1f);
        g.DrawPath(pen, path);
      }

      int w = TextWidth(Width);
      var labelSize = TextRenderer.MeasureText(_option.Label, Bold, new Size(w, 0), Flags);
      TextRenderer.DrawText(g, _option.Label, Bold, new Rectangle(PadX, PadY, w, labelSize.Height), t.Text, Flags);
      if (_option.Description.Length > 0)
        TextRenderer.DrawText(g, _option.Description, Font,
          new Rectangle(PadX, PadY + labelSize.Height + Gap, w, Math.Max(1, Height - 2 * PadY - labelSize.Height)), t.TextDetail, Flags);

      if (_multi && _picked)
      {
        // A check mark on the right of a picked choice
        float cx = Width - PadX - 6, cy = PadY + labelSize.Height / 2f;
        using var pen = new Pen(t.Accent, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, new[] { new PointF(cx - 6, cy), new PointF(cx - 2, cy + 4), new PointF(cx + 5, cy - 4) });
      }
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
      var path = new GraphicsPath();
      float d = radius * 2;
      path.AddArc(r.Left, r.Top, d, d, 180, 90);
      path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
      path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
      path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
      path.CloseFigure();
      return path;
    }

    private static Color Blend(Color a, Color b, double amount) =>
      Color.FromArgb((int)(a.R * amount + b.R * (1 - amount)), (int)(a.G * amount + b.G * (1 - amount)), (int)(a.B * amount + b.B * (1 - amount)));
  }

  /// <summary>Where the user is in a set of questions: answered, current (accent), still to come.</summary>
  private sealed class StepDots : Control
  {
    private readonly int _count, _current;
    private const int Dot = 7, Space = 5;

    public StepDots(int count, int current)
    {
      _count = count;
      _current = current;
      SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
      Size = new Size(count * Dot + (count - 1) * Space + 2, Dot + 2);
      AccessibleName = $"Question {current + 1} of {count}";
    }

    public override Size GetPreferredSize(Size proposedSize) => Size;

    protected override void OnPaint(PaintEventArgs e)
    {
      var g = e.Graphics;
      var t = Theme.Current;
      g.Clear(Parent?.BackColor ?? t.Background);
      g.SmoothingMode = SmoothingMode.AntiAlias;
      for (int i = 0; i < _count; i++)
      {
        var r = new RectangleF(1 + i * (Dot + Space), 1, Dot, Dot);
        if (i < _current) { using var b = new SolidBrush(t.TextDetail); g.FillEllipse(b, r); }
        else if (i == _current) { using var b = new SolidBrush(t.Accent); g.FillEllipse(b, r); }
        else { using var p = new Pen(t.TextDetail); g.DrawEllipse(p, r); }
      }
    }
  }
}

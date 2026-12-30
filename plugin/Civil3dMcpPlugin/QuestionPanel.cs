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

  /// <summary>
  /// The user's own answer to the current question, typed in the message box. False (with the problem
  /// shown) when it isn't a valid answer to a typed question, so the text stays in the box.
  /// </summary>
  public bool AnswerWithText(string text)
  {
    if (!IsOpen || text.Trim().Length == 0) return false;
    var (answer, problem) = Check(_questions[_index], text.Trim(), null, null);
    if (problem != null) { ShowProblem(problem); return false; }
    Answer(answer!);
    return true;
  }

  /// <summary>Picks an object in the drawing for a pick question: the answer, or why there is none. Null: picking isn't available.</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public Func<AskQuestion, (string? Answer, string? Problem)>? Picker { get; set; }

  /// <summary>
  /// Picks a station range in the drawing (the alignment or profile view, then the start and end points):
  /// both stations and the alignment's name, or why there are none. Null: picking isn't available.
  /// </summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public Func<(double? Start, double? End, string? Alignment, string? Problem)>? StationPicker { get; set; }

  /// <summary>Put the keyboard in the current question's field, if it has one. False when it has none.</summary>
  public bool FocusField()
  {
    if (_field is not { } field || !field.CanFocus) return false;
    field.Focus();
    return true;
  }

  private TextBox? _field;          // the current typed question's (first) box
  private Label? _problem;          // the hint under the field, or (red) why the last typed answer wasn't accepted
  private string _hint = "";        // what _problem says while nothing is wrong
  private readonly List<FieldBox> _boxes = new();
  private string? _rangeAlignment;  // the alignment the current station range was picked on

  private void ShowProblem(string text)
  {
    if (_problem == null) return;
    _problem.Text = text;
    _problem.ForeColor = Theme.Current.Error;
    _problem.Visible = true;
    foreach (var box in _boxes) box.Error = true;
    Fit();
  }

  /// <summary>Typing again: back to the hint, and the fields lose their red border.</summary>
  private void ClearProblem()
  {
    if (_problem == null || _problem.ForeColor != Theme.Current.Error) return;
    _problem.Text = _hint;
    _problem.ForeColor = Theme.Current.TextDetail;
    _problem.Visible = _hint.Length > 0;
    foreach (var box in _boxes) box.Error = false;
    Fit();
  }

  private static readonly System.Text.RegularExpressions.Regex RangeSplit = new(@"\s+to\s+|\s*[\u2013\u2014]\s*|\s+-\s+");
  private const string OnAlignment = " on alignment ";

  /// <summary>
  /// A typed answer checked for its question's kind: the answer text Claude gets, or the problem. For a
  /// station range, <paramref name="to"/> is the second box (null: both stations in <paramref name="text"/>,
  /// "10+00 to 25+00"), and <paramref name="alignment"/> the alignment they were picked on, if they were.
  /// </summary>
  private static (string? Answer, string? Problem) Check(AskQuestion q, string text, string? to, string? alignment)
  {
    switch (q.Kind)
    {
      case AskKind.Number:
        var (value, problem) = AskQuestions.CheckNumber(text, q);
        return value is { } v ? (AskQuestions.NumberAnswer(v, q), null) : (null, problem);
      case AskKind.StationRange:
        if (to == null)
        {
          var parts = RangeSplit.Split(text.Trim(), 2);
          if (parts.Length < 2) return (null, "Enter both stations, like 10+00 to 25+00.");
          (text, to) = (parts[0], parts[1]);
        }
        var (range, why) = AskQuestions.CheckStationRange(text, to);
        return range != null && alignment != null ? (range + OnAlignment + "\"" + alignment + "\"", null) : (range, why);
      default:
        return text.Trim().Length > 0 ? (text.Trim(), null) : (null, "Type an answer first.");
    }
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

    _field = null;
    _problem = null;
    _hint = "";
    _boxes.Clear();
    bool last = _index == _questions.Count - 1;
    if (q.Kind != AskKind.Choice) BuildField(q, t, last ? "Submit" : "Next");

    PaletteButton? submit = null;
    foreach (var option in q.Kind == AskKind.Choice ? q.Options : Array.Empty<AskOption>())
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
    bool multi = q.Kind == AskKind.Choice && q.MultiSelect;
    int textTop = multi ? 6 : 2;
    if (multi)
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
      Text = q.Kind switch
      {
        AskKind.Choice => "or type your own answer below",
        AskKind.Pick => "or type its name below",
        _ => "",
      },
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

  /// <summary>
  /// The input for a typed question: a box (a number with its unit; free text full width), From and To boxes
  /// with Pick in drawing (a station range), or Pick in drawing (an object); then <paramref name="action"/>
  /// (Next or Submit), and a line for what's wrong with the answer. Enter in a box does the same as the
  /// button. An earlier answer (after Back) is filled in.
  /// </summary>
  private void BuildField(AskQuestion q, PaletteTheme t, string action)
  {
    _answers.TryGetValue(q.Text, out var earlier);
    if (earlier == AskQuestions.Skipped) earlier = null;
    _rangeAlignment = null;
    var row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 4) };
    // Boxes and buttons the same height, so a row reads as one line
    int boxHeight = Font.Height + 10;

    TextBox Box(int width, string text, string placeholder, string suffix = "")
    {
      var box = new FieldBox(Font, boxHeight, suffix) { Width = width, Margin = new Padding(0, 0, 8, 0) };
      box.Text.Text = text;
      box.Placeholder = placeholder;
      box.Text.TextChanged += (_, _) => { if (box.Text.Focused) ClearProblem(); };
      _boxes.Add(box);
      row.Controls.Add(box);
      return box.Text;
    }
    Label Caption(string text, Color? color = null) => new()
    {
      Text = text, AutoSize = true, ForeColor = color ?? t.TextMuted, UseMnemonic = false, Margin = new Padding(0, (boxHeight - Font.Height) / 2, 8, 0),
    };
    PaletteButton Button(string text, bool primary) => new()
    {
      Text = text, Primary = primary, AutoSize = false, Font = Font, Margin = new Padding(0, 0, 8, 0),
      Size = new Size(TextRenderer.MeasureText(text, Font).Width + 26, boxHeight),
    };

    TextBox? second = null;
    PaletteButton? go = null;
    switch (q.Kind)
    {
      case AskKind.Number:
        // The unit inside the box, the limits on the line under it (where a refused value says why)
        var unit = q.Unit.Length > 0 ? " " + q.Unit : "";
        if (earlier != null && unit.Length > 0 && earlier.EndsWith(unit, StringComparison.Ordinal)) earlier = earlier[..^unit.Length];
        _field = Box(130, earlier ?? "", "", q.Unit);
        _hint = q.Min is { } min && q.Max is { } max ? $"Between {AskQuestions.Format(min)} and {AskQuestions.Format(max)}{unit}"
          : q.Min is { } lo ? $"At least {AskQuestions.Format(lo)}{unit}" : q.Max is { } hi ? $"At most {AskQuestions.Format(hi)}{unit}" : "";
        go = Button(action, true);
        row.Controls.Add(go);
        break;

      case AskKind.StationRange:
        string from = "", to = "";
        if (earlier != null)
        {
          var text = earlier;
          int on = text.IndexOf(OnAlignment, StringComparison.Ordinal);
          if (on >= 0) { _rangeAlignment = text[(on + OnAlignment.Length)..].Trim('"'); text = text[..on]; }
          if (RangeSplit.Split(text, 2) is { Length: 2 } parts) (from, to) = (parts[0], parts[1]);
        }
        row.Controls.Add(Caption("From"));
        _field = Box(96, from, "10+00");
        row.Controls.Add(Caption("to"));
        second = Box(96, to, "25+00");
        var secondBox = _boxes[^1];
        row.SetFlowBreak(secondBox, true);   // the stations on one line, Pick in drawing and Next under them
        secondBox.Margin = new Padding(0, 0, 8, 8);
        go = Button(action, true);
        var pickStations = Button("Pick in drawing", false);
        pickStations.Enabled = StationPicker != null;
        var start = _field;
        var end = second;
        var onLine = Caption(_rangeAlignment != null ? "on " + _rangeAlignment : "", t.TextDetail);
        pickStations.Click += (_, _) =>
        {
          if (StationPicker == null) return;
          // The alignment or profile view, then the start and end points (see DrawingPicker.PickStationRange)
          var (a, b, alignment, why) = StationPicker();
          if (a == null || b == null) { if (why != null) ShowProblem(why); return; }
          if (b < a) (a, b) = (b, a);
          start.Text = AskQuestions.FormatStation(a.Value);
          end.Text = AskQuestions.FormatStation(b.Value);
          _rangeAlignment = alignment;
          onLine.Text = alignment != null ? "on " + alignment : "";
          ClearProblem();
          Fit();
          go?.Focus();
        };
        // Typing a station by hand means it's no longer the picked range's
        void Typed(object? sender, EventArgs e) { if (((TextBox)sender!).Focused) { _rangeAlignment = null; onLine.Text = ""; } }
        start.TextChanged += Typed;
        end.TextChanged += Typed;
        row.Controls.Add(pickStations);
        row.Controls.Add(go);
        row.Controls.Add(onLine);
        break;

      case AskKind.Pick:
        var kind = q.ObjectType.Length > 0 ? q.ObjectType switch { "FeatureLine" => "feature line", "CogoPoint" => "COGO point", "BlockReference" => "block", var k => k.ToLowerInvariant() } : "";
        var pick = Button(kind.Length > 0 ? $"Pick {kind} in drawing" : "Pick in drawing", true);
        pick.Enabled = Picker != null;
        pick.Click += (_, _) =>
        {
          if (Picker == null) return;
          var (answer, problem) = Picker(q);
          if (answer != null) Answer(answer);
          else if (problem != null) ShowProblem(problem);
        };
        row.Controls.Add(pick);
        if (earlier != null) row.Controls.Add(Caption("Picked: " + earlier, t.TextDetail));
        break;

      default:   // text: the box takes the width (Fit), the button goes after it
        _field = Box(200, earlier ?? "", "Type your answer");
        _boxes[^1].Tag = "wide";
        go = Button(action, true);
        row.Controls.Add(go);
        break;
    }

    void Submit()
    {
      var (answer, problem) = Check(q, _field?.Text ?? "", second?.Text, _rangeAlignment);
      if (problem != null) { ShowProblem(problem); return; }
      Answer(answer!);
    }
    if (go != null) go.Click += (_, _) => Submit();
    foreach (var box in new[] { _field, second }.OfType<TextBox>())
      box.KeyDown += (_, e) =>
      {
        if (e.KeyCode != Keys.Enter) return;
        e.SuppressKeyPress = true;
        if (box == _field && second != null && second.Text.Trim().Length == 0) second.Focus();   // From, then To
        else Submit();
      };
    _stack.Controls.Add(row);

    _problem = new Label
    {
      Text = _hint, AutoSize = true, Visible = _hint.Length > 0, ForeColor = t.TextDetail, UseMnemonic = false, Margin = new Padding(1, 0, 0, 4),
    };
    _stack.Controls.Add(_problem);
    if (IsOpen && _field != null && IsHandleCreated) BeginInvoke(new Action(() => { if (_field?.CanFocus == true) _field.Focus(); }));
  }

  /// <summary>Wrap text to the palette's width and fit the panel's height to what it holds.</summary>
  private void Fit()
  {
    int width = Math.Max(160, ClientSize.Width - _body.Padding.Horizontal);
    foreach (Control c in _stack.Controls)
    {
      if (c is OptionRow row) { row.FitTo(width); continue; }
      if (c is Label label) { label.MaximumSize = new Size(width, 0); continue; }
      if (c is FlowLayoutPanel flow)
      {
        flow.MaximumSize = new Size(width, 0);
        // A free-text box takes the row's width, less its button
        if (flow.Controls.OfType<FieldBox>().FirstOrDefault(b => "wide".Equals(b.Tag)) is { } wide)
        {
          int others = flow.Controls.Cast<Control>().Where(x => x != wide).Sum(x => x.PreferredSize.Width + x.Margin.Horizontal);
          wide.Width = Math.Max(120, width - others - wide.Margin.Horizontal - 2);
        }
        continue;
      }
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

  /// <summary>
  /// A text field drawn like the option rows: rounded, in the theme's field color, the border in the accent color
  /// while it has the focus and red while its answer is refused. A borderless TextBox inside does the typing; a
  /// unit (ft) can sit inside on the right, and a placeholder shows while it is empty.
  /// </summary>
  private sealed class FieldBox : Control
  {
    private const int PadX = 8;
    private readonly string _suffix;
    private bool _error, _hover;

    public new TextBox Text { get; }

    public FieldBox(Font font, int height, string suffix)
    {
      _suffix = suffix;
      SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
      var t = Theme.Current;
      // The box first: setting Font and Height lays the control out, which places the box
      Text = new TextBox { BorderStyle = BorderStyle.None, BackColor = t.Field, ForeColor = t.Text, Font = font };
      Font = font;
      Height = height;
      Cursor = Cursors.IBeam;
      Text.GotFocus += (_, _) => Invalidate();
      Text.LostFocus += (_, _) => Invalidate();
      Text.MouseEnter += (_, _) => Hover(true);
      Text.MouseLeave += (_, _) => Hover(ClientRectangle.Contains(PointToClient(MousePosition)));
      Text.HandleCreated += (_, _) => SetCue();
      Controls.Add(Text);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Error { get => _error; set { _error = value; Invalidate(); } }

    private string _placeholder = "";

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Placeholder { get => _placeholder; set { _placeholder = value; SetCue(); } }

    // Windows draws the placeholder (a cue banner) in the box while it is empty, even with the focus (wParam 1)
    private const int EM_SETCUEBANNER = 0x1501;
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
    private void SetCue() { if (Text.IsHandleCreated) SendMessage(Text.Handle, EM_SETCUEBANNER, (IntPtr)1, _placeholder); }

    private void Hover(bool on) { if (_hover == on) return; _hover = on; Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { Hover(true); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Hover(Text.ClientRectangle.Contains(Text.PointToClient(MousePosition))); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Text.Focus(); Text.SelectionStart = Text.TextLength; base.OnMouseDown(e); }

    private int SuffixWidth => _suffix.Length == 0 ? 0 : TextRenderer.MeasureText(_suffix, Font, Size.Empty, TextFormatFlags.NoPadding).Width;

    protected override void OnLayout(LayoutEventArgs e)
    {
      base.OnLayout(e);
      int h = Text.PreferredHeight;
      int gap = SuffixWidth > 0 ? SuffixWidth + 6 : 0;
      Text.SetBounds(PadX, Math.Max(0, (Height - h) / 2 + 1), Math.Max(10, Width - 2 * PadX - gap), h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
      var g = e.Graphics;
      var t = Theme.Current;
      g.Clear(Parent?.BackColor ?? t.Background);
      g.SmoothingMode = SmoothingMode.AntiAlias;
      bool focused = Text.Focused;
      var edge = _error ? t.Error : focused ? t.Accent : _hover ? Blend(t.Text, t.ButtonBorder, 0.25) : t.ButtonBorder;
      using (var path = Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 5))
      {
        using var fill = new SolidBrush(t.Field);
        g.FillPath(fill, path);
        using var pen = new Pen(edge, focused || _error ? 1.5f : 1f);
        g.DrawPath(pen, path);
      }
      if (_suffix.Length > 0)
        TextRenderer.DrawText(g, _suffix, Font, new Rectangle(Width - PadX - SuffixWidth, 0, SuffixWidth + 2, Height), t.TextMuted,
          TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }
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

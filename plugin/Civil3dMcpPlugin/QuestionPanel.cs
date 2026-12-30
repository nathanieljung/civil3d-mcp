using System.Drawing;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// Claude's questions (AskUserQuestion), shown above the message box one at a time: the question,
/// a button per option (click to answer; with several allowed, click to pick and then Submit), and
/// Skip (this question; the others still come) and Skip all. An answer of the user's own goes in the message box (<see cref="AnswerWithText"/>). Not a
/// dialog, so the conversation can be scrolled and the drawing used while answering.
/// </summary>
internal sealed class QuestionPanel : Panel
{
  private readonly TableLayoutPanel _stack = new()
  {
    ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = Padding.Empty, Padding = Padding.Empty,
  };
  private readonly ToolTip _tips = new();
  private List<AskQuestion> _questions = new();
  private readonly Dictionary<string, string> _answers = new();
  private readonly HashSet<string> _picked = new();
  private int _index;
  private int _skipped;   // questions skipped so far: all of them means the whole set was skipped
  private Action<Dictionary<string, string>?>? _done;

  public QuestionPanel()
  {
    Visible = false;
    Dock = DockStyle.Bottom;
    Padding = new Padding(10, 8, 10, 8);
    Controls.Add(_stack);
    Resize += (_, _) => Layout_();
    Theme.Changed += OnThemeChanged;
  }

  private void OnThemeChanged(PaletteTheme old, PaletteTheme now) { if (IsOpen) Build(); }

  protected override void Dispose(bool disposing)
  {
    if (disposing) { Theme.Changed -= OnThemeChanged; _tips.Dispose(); }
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
    _skipped = 0;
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
    _picked.Clear();
    if (++_index < _questions.Count) { Build(); return; }
    Finish(_skipped == _questions.Count ? null : new Dictionary<string, string>(_answers));
  }

  /// <summary>Skip this question, or (<paramref name="rest"/>) it and every one after it.</summary>
  private void Skip(bool rest)
  {
    do { _skipped++; Answer(AskQuestions.Skipped); }
    while (rest && IsOpen);
  }

  private void Finish(Dictionary<string, string>? answers)
  {
    var done = _done;
    _done = null;
    Visible = false;
    _stack.Controls.Clear();
    done?.Invoke(answers);
  }

  private void Build()
  {
    var t = Theme.Current;
    BackColor = t.Panel;
    _stack.SuspendLayout();
    _stack.Controls.Clear();
    var q = _questions[_index];

    Label Text_(string text, Color color, Font? font = null, Padding? margin = null) => new()
    {
      Text = text, AutoSize = true, ForeColor = color, UseMnemonic = false, Font = font ?? Font, Margin = margin ?? new Padding(0, 0, 0, 4),
    };

    var lead = _questions.Count > 1 ? $"Claude asks ({_index + 1} of {_questions.Count})" : "Claude asks";
    _stack.Controls.Add(Text_(lead, t.TextMuted, margin: new Padding(0, 0, 0, 2)));
    _stack.Controls.Add(Text_(q.Text, t.Text, new Font(Font, FontStyle.Bold), new Padding(0, 0, 0, 6)));

    var options = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
    PaletteButton? submit = null;
    foreach (var option in q.Options)
    {
      var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
      var button = new PaletteButton
      {
        Text = option.Label, AutoSize = true, MinimumSize = new Size(0, Font.Height + 10), Padding = new Padding(8, 2, 8, 2),
        Margin = new Padding(0, 0, 8, 0), Primary = _picked.Contains(option.Label),
      };
      if (option.Description.Length > 0) _tips.SetToolTip(button, option.Description);
      button.Click += (_, _) =>
      {
        if (!q.MultiSelect) { Answer(option.Label); return; }
        if (!_picked.Remove(option.Label)) _picked.Add(option.Label);
        button.Primary = _picked.Contains(option.Label);
        button.Invalidate();
        if (submit != null) submit.Enabled = _picked.Count > 0;
      };
      row.Controls.Add(button);
      if (option.Description.Length > 0) row.Controls.Add(Text_(option.Description, t.TextDetail, margin: new Padding(0, 5, 0, 0)));
      options.Controls.Add(row);
    }
    _stack.Controls.Add(options);

    var actions = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0, 2, 0, 0) };
    if (q.MultiSelect)
    {
      submit = new PaletteButton
      {
        Text = "Submit", Primary = true, Enabled = _picked.Count > 0, AutoSize = true, MinimumSize = new Size(0, Font.Height + 10),
        Padding = new Padding(10, 2, 10, 2), Margin = new Padding(0, 0, 12, 0),
      };
      submit.Click += (_, _) => { if (_picked.Count > 0) Answer(AskQuestions.Join(q.Options.Select(o => o.Label).Where(_picked.Contains))); };
      actions.Controls.Add(submit);
    }
    LinkLabel Link(string text, string tip, Action click)
    {
      var link = new LinkLabel { Text = text, AutoSize = true, LinkColor = t.Link, ActiveLinkColor = t.Link, Margin = new Padding(0, 5, 12, 0) };
      link.LinkClicked += (_, _) => click();
      _tips.SetToolTip(link, tip);
      actions.Controls.Add(link);
      return link;
    }
    bool more = _index < _questions.Count - 1;
    Link("Skip", more ? "Don't answer this one and go to the next question" : "Don't answer: Claude carries on with its best judgment", () => Skip(rest: false));
    if (more) Link("Skip all", "Don't answer this or the remaining questions", () => Skip(rest: true));
    actions.Controls.Add(Text_(q.Options.Count > 0 ? "or type your own answer below and press Enter" : "Type your answer below and press Enter",
      t.TextDetail, margin: new Padding(0, 5, 0, 0)));
    _stack.Controls.Add(actions);

    _stack.ResumeLayout();
    Layout_();
  }

  /// <summary>Wrap long text to the palette's width and fit the panel's height to what it holds.</summary>
  private void Layout_()
  {
    int width = Math.Max(120, ClientSize.Width - Padding.Horizontal);
    foreach (Control c in _stack.Controls) Wrap(c, width);
    Height = _stack.GetPreferredSize(new Size(width, 0)).Height + Padding.Vertical;
    Invalidate();
  }

  private static void Wrap(Control control, int width)
  {
    if (control is Label label) label.MaximumSize = new Size(width, 0);
    if (control is FlowLayoutPanel flow) flow.MaximumSize = new Size(width, 0);
    foreach (Control child in control.Controls)
      Wrap(child, child is Label && control is FlowLayoutPanel { FlowDirection: FlowDirection.LeftToRight } row && row.Controls.Count > 1
        ? Math.Max(80, width - row.Controls[0].Width - 10)
        : width);
  }

  protected override void OnPaint(PaintEventArgs e)
  {
    base.OnPaint(e);
    // An accent bar on the left, like a note that needs an answer
    using var bar = new SolidBrush(Theme.Current.Accent);
    e.Graphics.FillRectangle(bar, 0, 0, 3, Height);
  }
}

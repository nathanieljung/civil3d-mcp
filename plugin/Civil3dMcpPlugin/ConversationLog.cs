using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// The palette's conversation, drawn into a RichTextBox. Each turn ends up as:
///
///   You: how much fill is needed?
///   ▸ ∴ Thought for 14s
///   ▸ Read the drawing (4)
///   ▸ Changed the drawing (1)
///   ▸ Progress notes (2)
///   The recap: the last thing Claude wrote.
///   done in 31.0s
///
/// The work lines are collapsed; click one to list its steps, and click a step's
/// ‹code› link to open it in the step viewer. While the turn runs, the lines update
/// in place and Claude's text streams in below them. Text that is followed by more
/// work moves into "Progress notes", so what remains at the end is the recap.
/// Turns are kept as data and re-drawn when their structure changes. Features can
/// add footer lines and links ("Undo turn") to a finished turn.
/// </summary>
internal sealed partial class ConversationLog
{
  // From the current theme; text already drawn is recolored by ApplyTheme
  private static Color UserColor => Theme.Current.User;
  private static Color WorkColor => Theme.Current.TextMuted;
  private static Color DetailColor => Theme.Current.TextDetail;
  private static Color LinkColor => Theme.Current.Link;
  private static Color InfoColor => Theme.Current.Info;
  private static Color ErrorColor => Theme.Current.Error;

  private const string ThinkingKey = "∴thinking";
  private const string NotesKey = "∴notes";
  private const string CodeLink = "‹code›";

  // The RichTextBox view, or null while the conversation is drawn in a page (_page, see ConversationLog.Web.cs)
  private RichTextBox _box = null!;
  private readonly List<Turn> _turns = new();
  private Turn? _live;

  public ConversationLog(RichTextBox box)
  {
    _recapTimer.Tick += (_, _) => OnRecapTimer();
    // Tables are drawn as a grid or as cards depending on the width: re-draw them when the
    // palette is resized, once the resizing pauses
    _resizeTimer.Tick += (_, _) => { _resizeTimer.Stop(); RedrawTablesForWidth(); };
    AttachBox(box);
  }

  private void AttachBox(RichTextBox box)
  {
    _box = box;
    _box.SizeChanged += (_, _) => { _resizeTimer.Stop(); _resizeTimer.Start(); };
    _box.Disposed += (_, _) => { _resizeTimer.Dispose(); _recapTimer.Dispose(); };
    _box.MouseMove += (_, e) => PromptHover?.Invoke(PromptAt(e.Location));
    _box.MouseLeave += (_, _) => PromptHover?.Invoke(null);
    _box.MouseWheel += (_, _) => PromptHover?.Invoke(null);
  }

  /// <summary>
  /// The prompt under the mouse changed: the turn, the character index within its prompt and the
  /// hovered line (client coordinates of <see cref="View"/>), or null when off every prompt.
  /// </summary>
  public event Action<(Turn Turn, int Index, Rectangle Line)?>? PromptHover;

  /// <summary>The control the conversation is drawn in (the page's host, or the RichTextBox).</summary>
  public Control View => _page?.Control ?? _box;

  private readonly System.Windows.Forms.Timer _resizeTimer = new() { Interval = 250 };
  private int _tableWidth = -1;   // the width (in code-font characters) tables were last drawn for

  private void RedrawTablesForWidth()
  {
    if (_page != null || _box.IsDisposed) return;
    int width = TableWidthInChars();
    if (width == _tableWidth) return;
    _tableWidth = width;
    foreach (var turn in _turns.Where(t => MarkdownRenderer.DependsOnWidth(t.TextShown)).ToList())
      Render(turn, keepView: true);
  }

  /// <summary>Raised when a turn's tool steps change (a call starts, finishes or is approved).</summary>
  public event Action<Turn>? StepsChanged;

  /// <summary>Raised when the user clicks a step's ‹code› link.</summary>
  public event Action<Turn, ToolStep>? StepClicked;

  /// <summary>Raised when a turn starts (UI thread).</summary>
  public event Action<Turn>? TurnStarted;

  /// <summary>Raised when a turn is over and drawn with its recap (UI thread).</summary>
  public event Action<Turn>? TurnEnded;

  public bool IsThinking => _live?.ThinkingClock.IsRunning == true;

  public IReadOnlyList<Turn> Turns => _turns;

  /// <summary>The running turn, if any.</summary>
  public Turn? LiveTurn => _live;

  // ---- Model -------------------------------------------------------------

  internal sealed class Turn
  {
    public int Number;                // 1-based, for "Turn 3" in the step viewer
    public int Start;                 // position of the turn's first character in the log
    public int Length;                // characters the turn currently occupies
    public required string Prompt;
    public readonly List<Group> Groups = new();
    public readonly List<string> Errors = new();
    public readonly List<(string Text, Color Color)> Footer = new();
    public readonly StringBuilder Text = new();   // Claude's current text: the recap, if no work follows it
    public string TextShown = "";                 // recap text as currently drawn
    public int RecapOffset = -1;                  // where the recap starts, relative to the turn start
    public bool Live = true;

    public readonly Stopwatch ThinkingClock = new();
    public readonly StringBuilder ThinkingText = new();

    /// <summary>Links drawn under a finished turn, e.g. "Undo turn" (see <see cref="AddAction"/>).</summary>
    public readonly List<TurnAction> Actions = new();

    /// <summary>Markdown links in Claude's text, re-made each time the turn is drawn.</summary>
    public readonly List<TurnAction> TextLinks = new();

    /// <summary>Inline `code` spans (with their padding), relative to the turn start, for the rounded borders.</summary>
    public readonly List<(int Offset, int Length, bool Bold)> CodeSpans = new();

    /// <summary>Code blocks (first character of the first line to the end of the last), relative to the turn start.</summary>
    public readonly List<(int Offset, int Length)> CodeBlocks = new();

    /// <summary>Somewhere for features to keep per-turn state.</summary>
    public readonly Dictionary<string, object> Data = new();

    /// <summary>Tool calls in the order they happened (groups hold them by kind).</summary>
    public IEnumerable<ToolStep> ToolSteps =>
      Groups.Where(g => g.Key is not (ThinkingKey or NotesKey))
            .SelectMany(g => g.Steps).OfType<ToolStep>().OrderBy(s => s.Order);
  }

  /// <summary>A link under a finished turn. Disabled links are drawn gray and can't be clicked.</summary>
  internal sealed class TurnAction
  {
    public required string Text;
    public required Action<Turn> Run;
    public bool Enabled = true;
    public bool Button;               // drawn as a padded, shaded button instead of an underlined link
    public int Offset = -1;           // where the link was drawn, relative to the turn start
    public int Length;
  }

  internal sealed class Group
  {
    public required string Key;
    public required string Label;
    public readonly List<Step> Steps = new();
    public bool Expanded;
    public int HeaderOffset;          // where the header was drawn, relative to the turn start
    public int HeaderLength;
    public bool CanExpand => Steps.Count > 0;
  }

  internal class Step
  {
    private static int _next;
    public readonly int Order = Interlocked.Increment(ref _next);   // when it happened, across groups
    public required string Text;
    public int LineOffset = -1;       // where the step was drawn (when expanded), relative to the turn start
    public int LineLength;
  }

  /// <summary>One tool call: what was asked, what came back and how long it took.</summary>
  internal sealed class ToolStep : Step
  {
    public required string ToolName;
    public string? ToolUseId;
    public JsonObject? Input;
    public string? Result;
    public bool IsError;
    public bool? Approved;            // null when no approval was needed
    public bool AutoApproved;         // approved by the approval settings, without a dialog
    public readonly Stopwatch Clock = Stopwatch.StartNew();
    public bool Done => Result != null;
    public bool Pending => !Done && Clock.IsRunning;   // false once the turn ended without a result

    public string ShortName => ToolNames.Short(ToolName);
    public string? Code => Input?["code"]?.ToString();
    public bool IsCivil3dCode => ShortName is "civil3d_query" or "civil3d_execute" && Code != null;
  }

  // ---- Plain entries (outside a turn) --------------------------------------

  public void AppendInfo(string text)
  {
    if (_live != null) { _live.Footer.Add((text, InfoColor)); Render(_live); return; }
    AppendPlain(text + "\n", InfoColor);
  }

  public void AppendError(string text)
  {
    if (_live != null) { _live.Errors.Add(text); Render(_live); return; }
    AppendPlain(text + "\n", ErrorColor);
  }

  /// <summary>Starts a notice's text (the classic view shows it; the page draws a round mark instead).</summary>
  internal const string NoticePrefix = "! ";

  /// <summary>
  /// Something the palette didn't do and why, such as a file it won't attach: plain text with a small mark,
  /// not red like an error (nothing failed).
  /// </summary>
  public void AppendNotice(string text)
  {
    if (_live != null) { _live.Footer.Add((NoticePrefix + text, TextColor)); Render(_live); return; }
    if (_page != null) { PagePost(new { t = "line", cls = "notice", html = NoticeHtml(text) }); return; }
    AppendPlain(NoticePrefix + text + "\n", TextColor);
  }

  private static Color TextColor => Theme.Current.Text;

  /// <summary>A quiet gray line at the end of the turn, e.g. "done in 4.2s".</summary>
  public void AppendFooter(string text)
  {
    if (_live != null) { _live.Footer.Add((text, DetailColor)); Render(_live); return; }
    AppendPlain(text + "\n", DetailColor, italic: true);
  }

  /// <summary>Remove everything from the log (nothing while a turn is running). Turn numbers start again at 1.</summary>
  public void Clear()
  {
    if (_live != null) return;
    _turns.Clear();
    if (_page != null) { PagePost(new { t = "clear" }); return; }
    _box.Clear();
    (_box as ConversationBox)?.InvalidateOverlay();
  }

  // ---- Turn lifecycle ------------------------------------------------------

  public void BeginTurn(string prompt)
  {
    if (_live != null) EndTurn();
    var turn = new Turn { Prompt = prompt, Start = _page != null ? 0 : _box.TextLength, Number = _turns.Count + 1 };
    _turns.Add(turn);
    _live = turn;
    Render(turn);
    StepsChanged?.Invoke(turn);
    TurnStarted?.Invoke(turn);
  }

  public void EndTurn()
  {
    var turn = _live;
    if (turn == null) return;
    EndThinking();
    // Calls that never got a result (stopped turn, tools Claude Code ran internally) stop timing
    foreach (var step in turn.ToolSteps.Where(s => !s.Done)) step.Clock.Stop();
    turn.Live = false;
    _live = null;
    Render(turn);
    StepsChanged?.Invoke(turn);
    TurnEnded?.Invoke(turn);
  }

  // ---- Feature additions to a turn -------------------------------------------

  /// <summary>Add a quiet line to a turn's footer (shown once the turn is over).</summary>
  public void AddFooter(Turn turn, string text)
  {
    turn.Footer.Add((text, DetailColor));
    Render(turn, keepView: !turn.Live);
  }

  /// <summary>Add a link under a turn (shown once the turn is over).</summary>
  public TurnAction AddAction(Turn turn, string text, Action<Turn> run, bool button = false)
  {
    var action = new TurnAction { Text = text, Run = run, Button = button };
    turn.Actions.Add(action);
    Render(turn, keepView: !turn.Live);
    return action;
  }

  public void RemoveAction(Turn turn, TurnAction action)
  {
    if (turn.Actions.Remove(action)) Render(turn, keepView: true);
  }

  /// <summary>Re-draw a turn after a feature changed it (e.g. an action's text or Enabled).</summary>
  public void Refresh(Turn turn) => Render(turn, keepView: true);

  // ---- Thinking --------------------------------------------------------------

  public void BeginThinking()
  {
    var turn = EnsureLive();
    if (turn.ThinkingClock.IsRunning) EndThinking();
    MoveTextToNotes(turn);
    GetGroup(turn, ThinkingKey, "Thinking");
    turn.ThinkingText.Clear();
    turn.ThinkingClock.Start();
    Render(turn);
  }

  /// <summary>Thinking text, when the model sends it. Shown in the group when the block ends.</summary>
  public void AppendThinking(string delta)
  {
    var turn = EnsureLive();
    if (!turn.ThinkingClock.IsRunning) BeginThinking();
    turn.ThinkingText.Append(delta);
  }

  public void EndThinking()
  {
    var turn = _live;
    if (turn == null || !turn.ThinkingClock.IsRunning) return;
    turn.ThinkingClock.Stop();
    var text = turn.ThinkingText.ToString().Trim();
    if (text.Length > 0) GetGroup(turn, ThinkingKey, "Thinking").Steps.Add(new Step { Text = text });
    turn.ThinkingText.Clear();
    Render(turn);
  }

  // ---- Claude's text ---------------------------------------------------------

  public void AppendTextDelta(string delta)
  {
    var turn = EnsureLive();
    if (turn.ThinkingClock.IsRunning) EndThinking();
    turn.Text.Append(delta.Replace("\r\n", "\n"));

    // The page re-draws the recap a few dozen times a second at most, whatever the text holds
    if (_page != null) { ScheduleRecap(); return; }

    // Fast path: streamed text usually just extends what's drawn, at the end of the log
    var shown = turn.Text.ToString().Trim();
    if (turn.TextShown.Length > 0 && shown.StartsWith(turn.TextShown, StringComparison.Ordinal) && IsLast(turn) &&
        IsPlainAddition(shown, turn.TextShown.Length))
    {
      var added = shown[turn.TextShown.Length..];
      if (added.Length == 0) return;
      InsertRuns(_box.TextLength, new[] { new Run(added, _box.ForeColor) });
      turn.Length += added.Length;
      turn.TextShown = shown;
      _box.ScrollToCaret();
    }
    else if (shown.Length > 0)
    {
      if (turn.TextShown.Length > 0 && shown.StartsWith(turn.TextShown, StringComparison.Ordinal) && IsLast(turn)) ScheduleRecap();
      else Render(turn);
    }
  }

  /// <summary>A whole (non-streamed) message from Claude.</summary>
  public void AppendAssistant(string text)
  {
    var turn = EnsureLive();
    if (turn.Text.Length > 0) turn.Text.Append("\n\n");
    AppendTextDelta(text);
  }

  // ---- Tools -----------------------------------------------------------------

  public void AppendToolCall(string toolName, string summary, string? toolUseId = null, JsonObject? input = null)
  {
    var turn = EnsureLive();
    if (turn.ThinkingClock.IsRunning) EndThinking();
    var shortName = ToolNames.Short(toolName);
    // The plan is written just before civil3d_propose_plan: it must stay in the chat (not fold into the
    // collapsed progress notes like text before other tool calls), with the text after it following on
    if (shortName == "civil3d_propose_plan") { if (turn.Text.Length > 0) turn.Text.Append("\n\n"); }
    else MoveTextToNotes(turn);

    var (key, label) = shortName switch
    {
      "civil3d_propose_plan" => ("civil3d_propose_plan", "Proposed a plan"),
      "civil3d_query" => ("civil3d_query", "Read the drawing"),
      "civil3d_execute" => ("civil3d_execute", "Changed the drawing"),
      "civil3d_skills" => ("civil3d_skills", "Looked up code skills"),
      AskQuestions.ToolName or AskQuestions.TypedToolName => (AskQuestions.ToolName, "Asked you"),
      _ when shortName.Contains(": ") => ("server:" + shortName[..shortName.IndexOf(": ")], "Used " + shortName[..shortName.IndexOf(": ")]),
      _ => (shortName, shortName),
    };

    // summary looks like "→ civil3d_query: List surfaces"; keep the part after the tool name
    var prefix = $"→ {shortName}";
    var text = summary.StartsWith(prefix, StringComparison.Ordinal) ? summary[prefix.Length..].TrimStart(':', ' ') : summary;
    if (text.Length == 0) text = shortName.Contains(": ") ? shortName[(shortName.IndexOf(": ") + 2)..] : shortName;
    // A question shows what was asked, then (once answered) the answer
    if ((shortName == AskQuestions.ToolName ? AskQuestions.Parse(input)
         : shortName == AskQuestions.TypedToolName ? AskQuestions.ParseTyped(input) : null) is { Count: > 0 } asked)
      text = string.Join(" / ", asked.Select(q => q.Text));

    GetGroup(turn, key, label).Steps.Add(new ToolStep { Text = text, ToolName = toolName, ToolUseId = toolUseId, Input = input });
    Render(turn);
    StepsChanged?.Invoke(turn);
  }

  /// <summary>What a tool call returned. Matched to its step by tool_use id.</summary>
  public void AppendToolResult(string? toolUseId, string result, bool isError)
  {
    var (turn, step) = FindStep(toolUseId);
    if (turn == null || step == null)
    {
      if (isError) AppendError("Tool error: " + FirstLine(result));
      return;
    }
    step.Clock.Stop();
    step.Result = result;
    step.IsError = isError;
    if (step.ShortName is AskQuestions.ToolName or AskQuestions.TypedToolName && !isError) step.Text = AskQuestions.Summary(result);
    Render(turn, keepView: !turn.Live);
    StepsChanged?.Invoke(turn);
  }

  /// <summary>Record the user's answer in the approval dialog against the matching step.</summary>
  public void NoteApproval(bool approved, string what, bool automatic = false)
  {
    var turn = _live;
    if (turn == null) { AppendInfo((automatic ? "✔ Auto-approved: " : approved ? "✔ Approved: " : "✖ Denied: ") + what); return; }

    var waiting = turn.ToolSteps.Where(s => s.Approved == null && !s.Done).ToList();
    var step = waiting.LastOrDefault(s => s.Text == what) ?? waiting.LastOrDefault();
    if (step == null) return;
    step.Approved = approved;
    step.AutoApproved = automatic;
    Render(turn);
    StepsChanged?.Invoke(turn);
  }

  private (Turn? Turn, ToolStep? Step) FindStep(string? toolUseId)
  {
    // Newest turns first: results almost always belong to the live turn
    for (int i = _turns.Count - 1; i >= 0; i--)
    {
      var turn = _turns[i];
      var step = toolUseId != null
        ? turn.ToolSteps.FirstOrDefault(s => s.ToolUseId == toolUseId)
        : turn.ToolSteps.LastOrDefault(s => !s.Done);
      if (step != null) return (turn, step);
      if (toolUseId == null) break;
    }
    return (null, null);
  }

  // ---- Clicks: expand / collapse, open a step ------------------------------------

  /// <summary>Handle a click: toggle a work line or open a step. Returns false if nothing was hit.</summary>
  public bool ClickAt(Point location)
  {
    if (_page != null) return false;   // the page reports its own clicks (OnPageMessage)
    switch (HitTest(location))
    {
      case (Turn turn, _, _, TurnAction action):
        action.Run(turn);
        return true;
      case (Turn turn, Group group, null, null):
        group.Expanded = !group.Expanded;
        Render(turn, keepView: true);
        return true;
      case (Turn turn, _, ToolStep step, _):
        StepClicked?.Invoke(turn, step);
        return true;
      default:
        return false;
    }
  }

  public bool IsOverClickable(Point location) => HitTest(location) != null;

  /// <summary>Text before the prompt on a turn's first line.</summary>
  private const string PromptPrefix = "\nYou: ";

  /// <summary>
  /// The prompt under the mouse: the turn, the character index within <see cref="Turn.Prompt"/>,
  /// and the hovered line (client coordinates, from the start of the prompt). Null when the
  /// mouse isn't over a prompt. For features that show something on hover.
  /// </summary>
  public (Turn Turn, int Index, Rectangle Line)? PromptAt(Point location)
  {
    if (_page != null || _turns.Count == 0 || _box.TextLength == 0) return null;
    int index = _box.GetCharIndexFromPosition(location);
    var pos = _box.GetPositionFromCharIndex(index);
    int lineHeight = _box.Font.Height + 4;
    if (location.Y < pos.Y || location.Y > pos.Y + lineHeight) return null;

    foreach (var turn in _turns)
    {
      if (turn.Prompt.Length == 0) continue;
      int start = turn.Start + PromptPrefix.Length;
      if (index < start || index >= start + turn.Prompt.Length) continue;
      var first = _box.GetPositionFromCharIndex(start);
      int left = first.Y == pos.Y ? first.X : 0;
      return (turn, index - start, new Rectangle(left, pos.Y, Math.Max(1, _box.ClientSize.Width - left), lineHeight));
    }
    return null;
  }

  public bool AnyCollapsed => _turns.Any(t => t.Groups.Any(g => g.CanExpand && !g.Expanded));
  public bool AnyExpanded => _turns.Any(t => t.Groups.Any(g => g.Expanded));

  public void SetAll(bool expanded)
  {
    var turns = _turns.Where(t => t.Groups.Any(g => g.CanExpand && g.Expanded != expanded)).ToList();
    if (turns.Count == 0) return;
    if (_page != null)
    {
      foreach (var turn in turns)
      {
        foreach (var g in turn.Groups.Where(g => g.CanExpand)) g.Expanded = expanded;
        Render(turn, keepView: true);
      }
      return;
    }

    // One frozen redraw for all the turns: freezing, keeping the view and repainting per turn
    // made this take about a minute in a 150-task conversation (PaletteBench)
    var scroll = GetScroll();
    SetRedraw(false);
    _batch++;
    try
    {
      foreach (var turn in turns)
      {
        foreach (var g in turn.Groups.Where(g => g.CanExpand)) g.Expanded = expanded;
        Render(turn, keepView: true);
      }
    }
    finally
    {
      _batch--;
      _box.Select(Math.Min(_box.TextLength, turns[0].Start), 0);
      SetScroll(scroll);
      SetRedraw(true);
      _box.Invalidate();
    }
  }

  private int _batch;   // above 0: Render leaves freezing, the view and repainting to the caller

  private (Turn Turn, Group? Group, ToolStep? Step, TurnAction? Action)? HitTest(Point location)
  {
    if (_page != null || _turns.Count == 0) return null;
    int index = _box.GetCharIndexFromPosition(location);

    // GetCharIndexFromPosition snaps to the nearest character: make sure the
    // mouse is actually on that character's line
    var pos = _box.GetPositionFromCharIndex(index);
    if (location.Y < pos.Y || location.Y > pos.Y + _box.Font.Height + 4) return null;

    foreach (var turn in _turns)
    {
      if (index < turn.Start || index > turn.Start + turn.Length) continue;
      foreach (var action in turn.Actions)
      {
        int start = turn.Start + action.Offset;
        if (action.Enabled && action.Offset >= 0 && index >= start && index < start + action.Length) return (turn, null, null, action);
      }
      foreach (var link in turn.TextLinks)
      {
        int start = turn.Start + link.Offset;
        if (index >= start && index < start + link.Length) return (turn, null, null, link);
      }
      foreach (var group in turn.Groups)
      {
        int start = turn.Start + group.HeaderOffset;
        if (group.CanExpand && index >= start && index <= start + group.HeaderLength) return (turn, group, null, null);
        if (!group.Expanded) continue;

        foreach (var step in group.Steps.OfType<ToolStep>())
        {
          int lineStart = turn.Start + step.LineOffset;
          if (step.LineOffset >= 0 && index >= lineStart && index < lineStart + step.LineLength) return (turn, group, step, null);
        }
      }
    }
    return null;
  }

  // ---- Helpers ---------------------------------------------------------------

  /// <summary>The running turn. Output that arrives without one starts an untitled turn rather than throwing on the UI thread.</summary>
  private Turn EnsureLive()
  {
    if (_live == null) BeginTurn("");
    return _live!;
  }

  private bool IsLast(Turn turn) => _page != null ? _turns.Count > 0 && _turns[^1] == turn : turn.Start + turn.Length == _box.TextLength;

  private static Group GetGroup(Turn turn, string key, string label)
  {
    var group = turn.Groups.FirstOrDefault(g => g.Key == key);
    if (group == null)
    {
      group = new Group { Key = key, Label = label };
      turn.Groups.Add(group);
    }
    return group;
  }

  /// <summary>Text followed by more work isn't the recap: file it under "Progress notes".</summary>
  private static void MoveTextToNotes(Turn turn)
  {
    var text = turn.Text.ToString().Trim();
    turn.Text.Clear();
    if (text.Length > 0) GetGroup(turn, NotesKey, "Progress notes").Steps.Add(new Step { Text = text });
  }

  internal static string FirstLine(string text, int max = 90)
  {
    var line = text.Trim().Split('\n')[0].Trim();
    return line.Length <= max ? line : line[..max] + "…";
  }

  /// <summary>
  /// The informative line of an error: for "C# compilation failed:\n(1,8): error CS0103: …"
  /// that's "CS0103: …", not the generic first line.
  /// </summary>
  internal static string ErrorSummary(string error, int max = 90)
  {
    var lines = error.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
    var line = lines.FirstOrDefault(l => l.Contains("error CS", StringComparison.Ordinal))
               ?? lines.FirstOrDefault(l => !l.EndsWith(':'))
               ?? lines.FirstOrDefault()
               ?? "";
    int cs = line.IndexOf("error CS", StringComparison.Ordinal);
    if (cs >= 0) line = line[(cs + "error ".Length)..];
    return line.Length <= max ? line : line[..max] + "…";
  }

  internal static string FormatDuration(TimeSpan t) =>
    t.TotalSeconds < 10 ? $"{t.TotalSeconds:0.0}s" : FormatSeconds(t);

  private string HeaderText(Turn turn, Group group)
  {
    string arrow = group.CanExpand ? (group.Expanded ? "▾ " : "▸ ") : "";

    if (group.Key == ThinkingKey)
    {
      return arrow + (turn.ThinkingClock.IsRunning
        ? "✻ Thinking…"
        : $"∴ Thought for {FormatSeconds(turn.ThinkingClock.Elapsed)}");
    }

    var text = $"{arrow}{group.Label} ({group.Steps.Count})";
    var tools = group.Steps.OfType<ToolStep>().ToList();
    int denied = tools.Count(s => s.Approved == false);
    int errors = tools.Count(s => s.IsError && s.Approved != false);
    if (denied > 0) text += $" · {denied} denied";
    if (errors > 0) text += $" · {errors} failed";
    return text;
  }

  /// <summary>"0.4s", "approved, 2.1s", "denied", "error: CS0103 …", "running…"</summary>
  internal static string StepStatus(ToolStep step, bool live)
  {
    var parts = new List<string>();
    if (step.Approved == true) parts.Add(step.AutoApproved ? "auto-approved" : "approved");
    if (step.Approved == false) parts.Add("denied");
    else if (step.IsError) parts.Add("error: " + ErrorSummary(step.Result ?? "", 60));
    if (step.Done && step.Approved != false) parts.Add(FormatDuration(step.Clock.Elapsed));
    if (!step.Done && live && step.Approved != false) parts.Add("running…");
    return string.Join(", ", parts);
  }

  // ---- Drawing ---------------------------------------------------------------

  /// <param name="Indent">Left indent of the run's paragraph, in pixels.</param>
  /// <param name="Hang">How much further wrapped lines of the paragraph are indented (past a "• " marker).</param>
  private readonly record struct Run(string Text, Color Color, bool Bold = false, bool Italic = false, bool Underline = false,
    bool Mono = false, Color? Back = null, float Scale = 1f, bool Strike = false, bool Symbol = false, int Indent = 0, int Hang = 0);

  /// <summary>A rendered Markdown piece in the theme's colors.</summary>
  private Run ToRun(MdRun md)
  {
    var color = md.Kind switch
    {
      MdKind.Link => LinkColor,
      MdKind.Quote or MdKind.Label => WorkColor,
      MdKind.TaskDone => InfoColor,
      MdKind.QuoteBar or MdKind.Rule or MdKind.Border or MdKind.Muted or MdKind.TaskOpen => DetailColor,
      _ => _box.ForeColor,
    };
    color = md.Syntax switch
    {
      Syntax.Keyword => Theme.Current.SyntaxKeyword,
      Syntax.String => Theme.Current.SyntaxString,
      Syntax.Comment => Theme.Current.SyntaxComment,
      Syntax.Number => Theme.Current.SyntaxNumber,
      Syntax.Type => Theme.Current.SyntaxType,
      _ => color,
    };
    // Paragraph indents: one line-height per list level (a little for code blocks), and wrapped
    // lines indented past the marker so they line up with the item's text
    int unit = _box.Font.Height;
    int indent = md.Kind == MdKind.Code && md.Level > 0 ? unit / 3 : md.Level * unit;
    int hang = string.IsNullOrEmpty(md.Hang) ? 0
      : TextRenderer.MeasureText(md.Hang, _box.Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
    return new Run(md.Text, color, md.Bold, md.Italic, Underline: md.Kind == MdKind.Link, Mono: md.Mono,
      Back: md.Shaded ? Theme.Current.Code : null, Scale: md.Scale, Strike: md.Strike, Symbol: md.Symbol, Indent: indent, Hang: hang);
  }

  /// <summary>How many code-font characters fit across the conversation (wider tables become cards).</summary>
  private int TableWidthInChars()
  {
    using var code = Theme.Current.CreateCodeFont();
    int charWidth = Math.Max(1, TextRenderer.MeasureText(new string('0', 20), code, Size.Empty, TextFormatFlags.NoPadding).Width / 20);
    // Always leave room for the scroll bar: a re-draw that adds or removes it must not change the answer
    return Math.Max(20, (_box.Width - SystemInformation.VerticalScrollBarWidth - 24) / charWidth);
  }

  /// <summary>
  /// Whether streamed text can just be appended: no Markdown markup in it and not inside a code
  /// block, so the drawn result is the same as re-rendering the whole reply.
  /// </summary>
  private static bool IsPlainAddition(string text, int from)
  {
    for (int i = from; i < text.Length; i++)
      if (text[i] is '*' or '_' or '`' or '[' or ']' or '(' or ')' or '|' or '#' or '>' or '~' or '\n' or '-' or '+') return false;
    int fences = 0;
    foreach (var line in text.AsSpan(0, from).ToString().Split('\n'))
      if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) fences++;
    return fences % 2 == 0;
  }

  private static bool IsWebLink(string url) =>
    Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

  private static void OpenLink(string url)
  {
    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
    catch { /* no browser: nothing to do */ }
  }

  private List<Run> BuildRuns(Turn turn)
  {
    var runs = new List<Run> { new(turn.Prompt.Length > 0 ? PromptPrefix + turn.Prompt + "\n" : "\n", UserColor, Bold: true) };
    int offset = runs[0].Text.Length;
    void Add(Run run) { runs.Add(run); offset += run.Text.Length; }

    // Work lines in the order they first happened, with progress notes last, just above the recap
    foreach (var group in turn.Groups.OrderBy(g => g.Key == NotesKey ? 1 : 0))
    {
      var header = HeaderText(turn, group);
      group.HeaderOffset = offset;
      group.HeaderLength = header.Length;
      Add(new Run(header + "\n", WorkColor, Italic: true));

      foreach (var step in group.Steps) step.LineOffset = -1;
      if (!group.Expanded) continue;

      foreach (var step in group.Steps)
      {
        int lineStart = offset;
        if (step is ToolStep tool)
        {
          bool bad = tool.Approved == false || tool.IsError;
          Add(new Run("    • " + tool.Text, bad ? ErrorColor : DetailColor));
          var status = StepStatus(tool, turn.Live);
          if (status.Length > 0) Add(new Run($"  ({status})", bad ? ErrorColor : DetailColor));
          Add(new Run("  ", DetailColor));
          Add(new Run(CodeLink, LinkColor, Underline: true));
          tool.LineOffset = lineStart;
          tool.LineLength = offset - lineStart;
          Add(new Run("\n", DetailColor));
        }
        else
        {
          Add(new Run("    • " + MarkdownRenderer.ToPlain(step.Text).Replace("\n", "\n      ") + "\n", DetailColor));
        }
      }
    }

    foreach (var error in turn.Errors) Add(new Run(error + "\n", ErrorColor));

    // The recap goes last while the turn is live, so streamed text can be appended at the end
    turn.RecapOffset = offset;
    foreach (var run in RecapRuns(turn, offset)) Add(run);

    foreach (var action in turn.Actions) action.Offset = -1;
    if (!turn.Live)
    {
      foreach (var (text, color) in turn.Footer) Add(new Run(text + "\n", color, Italic: color == DetailColor));

      // Feature links on one line: "Undo turn   Save as command"
      for (int i = 0; i < turn.Actions.Count; i++)
      {
        var action = turn.Actions[i];
        if (i > 0) Add(new Run(action.Button ? "  " : "   ", DetailColor));
        if (action.Button)
        {
          // A shaded, padded, bold block that's easy to hit; the padding is part of the click target
          var label = "  " + action.Text + "  ";
          action.Offset = offset;
          action.Length = label.Length;
          Add(action.Enabled
            ? new Run(label, Theme.Current.AccentText, Bold: true, Back: Theme.Current.Accent)
            : new Run(label, DetailColor, Back: Theme.Current.Button));
          continue;
        }
        action.Offset = offset;
        action.Length = action.Text.Length;
        Add(action.Enabled ? new Run(action.Text, LinkColor, Underline: true) : new Run(action.Text, DetailColor));
      }
      if (turn.Actions.Count > 0) Add(new Run("\n", DetailColor));
    }
    return runs;
  }

  /// <summary>Claude's text (the recap) as Markdown runs, starting at <paramref name="offset"/> within the turn.</summary>
  private List<Run> RecapRuns(Turn turn, int offset)
  {
    var runs = new List<Run>();
    turn.TextShown = turn.Text.ToString().Trim();
    turn.TextLinks.Clear();
    turn.CodeSpans.Clear();
    turn.CodeBlocks.Clear();
    if (turn.TextShown.Length == 0) return runs;
    int spanStart = -1;
    int blockStart = -1, blockEnd = -1;
    bool spanBold = false;
    if (_tableWidth < 0) _tableWidth = TableWidthInChars();
    foreach (var md in MarkdownRenderer.Render(turn.TextShown, TableWidthInChars()))
    {
      if (md.Url != null && IsWebLink(md.Url))
      {
        var url = md.Url;
        turn.TextLinks.Add(new TurnAction { Text = md.Text, Offset = offset, Length = md.Text.Length, Run = _ => OpenLink(url) });
      }
      var run = ToRun(md);
      // A span runs from its first padding run to its last
      if (md.Kind == MdKind.CodePad && spanStart < 0) spanStart = offset;
      else if (md.Kind == MdKind.CodePad) { turn.CodeSpans.Add((spanStart, offset + run.Text.Length - spanStart, spanBold)); spanStart = -1; }
      else if (md.Kind == MdKind.InlineCode) spanBold = md.Bold;
      // A block is its code lines and the newlines between them; anything else ends it
      if (md.Kind == MdKind.Code && md.Level > 0) { if (blockStart < 0) blockStart = offset; blockEnd = offset + run.Text.Length; }
      else if (blockStart >= 0 && md.Text != "\n") { turn.CodeBlocks.Add((blockStart, blockEnd - blockStart)); blockStart = -1; }
      runs.Add(run);
      offset += run.Text.Length;
    }
    if (blockStart >= 0) turn.CodeBlocks.Add((blockStart, blockEnd - blockStart));
    if (!turn.Live) runs.Add(new Run("\n", _box.ForeColor));
    return runs;
  }

  // While Claude's text streams in, Markdown in it means re-drawing it (the plain fast path only
  // appends). Re-drawing on every chunk made the palette jump up and down, so it's coalesced to
  // a few times a second, and only the recap (at the end of the log) is replaced.
  private readonly System.Windows.Forms.Timer _recapTimer = new() { Interval = 120 };
  private bool _recapPending;

  private void ScheduleRecap()
  {
    _recapPending = true;
    if (!_recapTimer.Enabled) _recapTimer.Start();
  }

  private void OnRecapTimer()
  {
    _recapTimer.Stop();
    if (!_recapPending || _live == null || View.IsDisposed) return;
    _recapPending = false;
    RenderRecap(_live);
  }

  /// <summary>Re-draw only a live turn's recap, which is the end of the log (falls back to the whole turn).</summary>
  private void RenderRecap(Turn turn)
  {
    if (_page != null) { PageRecap(turn); return; }
    if (turn.RecapOffset < 0 || !turn.Live || !IsLast(turn)) { Render(turn); return; }
    var runs = RecapRuns(turn, turn.RecapOffset);
    int start = turn.Start + turn.RecapOffset;
    SetRedraw(false);
    try
    {
      Replace(start, turn.Length - turn.RecapOffset, runs);
      turn.Length = turn.RecapOffset + runs.Sum(r => r.Text.Length);
      _box.Select(_box.TextLength, 0);
      _box.ScrollToCaret();
    }
    finally
    {
      SetRedraw(true);
      _box.Invalidate();
    }
  }

  /// <summary>Where inline `code` spans are in the box now (absolute positions), for <see cref="ConversationBox"/>.</summary>
  public IEnumerable<(int Start, int Length, bool Bold)> InlineCodeSpans()
  {
    foreach (var turn in _turns)
      foreach (var (offset, length, bold) in turn.CodeSpans)
        if (offset + length <= turn.Length) yield return (turn.Start + offset, length, bold);
  }

  /// <summary>Where code blocks are in the box now (absolute positions), for <see cref="ConversationBox"/>.</summary>
  public IEnumerable<(int Start, int Length)> CodeBlockSpans()
  {
    foreach (var turn in _turns)
      foreach (var (offset, length) in turn.CodeBlocks)
        if (offset + length <= turn.Length) yield return (turn.Start + offset, length);
  }

  /// <summary>Re-draw a turn in place, moving the turns after it if its length changed.</summary>
  private void Render(Turn turn, bool keepView = false)
  {
    if (turn == _live) _recapPending = false;   // this draws the latest text too
    if (_page != null) { PageTurn(turn, keepView); return; }
    var runs = BuildRuns(turn);
    bool wasAtEnd = turn.Start + turn.Length >= _box.TextLength;

    bool batch = _batch > 0;   // SetAll freezes drawing and keeps the view once for all its turns
    var scroll = batch ? Point.Empty : GetScroll();
    if (!batch) SetRedraw(false);
    int newLength = runs.Sum(r => r.Text.Length);
    try
    {
      Replace(turn.Start, turn.Length, runs);
      // Replacing the text merges paragraphs, so what follows the turn can pick up the indent of
      // the turn's last paragraph (a code block, a list). It always starts at the margin.
      int after = turn.Start + newLength;
      if (after < _box.TextLength)
      {
        _box.Select(after, 0);
        if (_box.SelectionIndent != 0) _box.SelectionIndent = 0;
        if (_box.SelectionHangingIndent != 0) _box.SelectionHangingIndent = 0;
      }

      int delta = newLength - turn.Length;
      turn.Length = newLength;
      if (delta != 0)
      {
        foreach (var other in _turns)
        {
          if (other != turn && other.Start > turn.Start) other.Start += delta;
        }
      }

      // Restore the view before drawing resumes, so the jump never shows
      if (batch) { }
      else if (keepView || !wasAtEnd)
      {
        _box.Select(turn.Start, 0);
        SetScroll(scroll);
      }
      else
      {
        _box.Select(_box.TextLength, 0);
        _box.ScrollToCaret();
      }
    }
    finally
    {
      if (!batch)
      {
        SetRedraw(true);
        _box.Invalidate();
      }
    }
  }

  private void Replace(int start, int length, IReadOnlyList<Run> runs)
  {
    // Text before the end moves: the code overlay measures its shapes again
    (_box as ConversationBox)?.InvalidateOverlay();
    // A read-only RichTextBox ignores replacing a selection with "", so lift it for the edit
    _box.ReadOnly = false;
    try
    {
      if (length > 0)
      {
        _box.Select(start, Math.Min(length, _box.TextLength - start));
        _box.SelectedText = "";
      }
      InsertRunsCore(start, runs);
    }
    finally
    {
      _box.ReadOnly = true;
    }
  }

  private void InsertRuns(int position, IReadOnlyList<Run> runs)
  {
    _box.ReadOnly = false;
    try { InsertRunsCore(position, runs); }
    finally { _box.ReadOnly = true; }
  }

  private void InsertRunsCore(int position, IReadOnlyList<Run> runs)
  {
    if (runs.Count > 1 && TryInsertRtf(position, runs)) return;
    InsertRunsOneByOne(position, runs);
  }

  private static float? _screenDpi;
  private bool _rtfFailed;   // the one-call insert misbehaved once: stay on the per-run path

  /// <summary>False forces the per-run path (PaletteBench compares the two).</summary>
  internal static bool UseRtfInsert = true;

  /// <summary>
  /// Insert the runs as one RTF fragment (one RichEdit call instead of about seven per run).
  /// False, with nothing inserted, when the inserted length doesn't match the runs.
  /// </summary>
  private bool TryInsertRtf(int position, IReadOnlyList<Run> runs)
  {
    if (_rtfFailed || !UseRtfInsert) return false;
    try
    {
      _screenDpi ??= ScreenDpi();
      var code = Fonts.Resolve(Theme.Current.CodeFontFamily, "Consolas");
      var page = _box.BackColor;
      var rtfRuns = new List<RtfRun>(runs.Count);
      int expected = 0;
      foreach (var run in runs)
      {
        var family = run.Symbol ? "Segoe UI Symbol" : run.Mono ? code : _box.Font.FontFamily.Name;
        var size = (run.Mono ? Theme.Current.CodeFontSize * _box.Font.Size / Theme.Current.FontSize : _box.Font.Size) * run.Scale;
        rtfRuns.Add(new RtfRun(run.Text, run.Color, run.Back ?? page, family, size, run.Bold, run.Italic, run.Underline, run.Strike,
          RtfFragment.Twips(run.Indent, _screenDpi.Value), RtfFragment.Twips(run.Hang, _screenDpi.Value)));
        expected += run.Text.Replace("\r", "").Length;
      }

      int before = _box.TextLength;
      _box.Select(position, 0);
      _box.SelectedRtf = RtfFragment.Build(rtfRuns);
      int inserted = _box.TextLength - before;
      if (inserted == expected) return true;

      // Not what was asked for (an extra paragraph mark, say): take it out and use the per-run path
      PluginLogWrite($"Conversation: one-call insert gave {inserted} characters for {expected}; using the per-run path from now on.");
      if (inserted > 0) { _box.Select(position, inserted); _box.SelectedText = ""; }
      _rtfFailed = true;
      return false;
    }
    catch (Exception ex)
    {
      PluginLogWrite("Conversation: one-call insert failed, using the per-run path: " + ex.Message);
      _rtfFailed = true;
      return false;
    }
  }

  private static float ScreenDpi()
  {
    using var g = Graphics.FromHwnd(IntPtr.Zero);
    return g.DpiX;
  }

  /// <summary>Logging is the plugin's; the bench and tests compile this file without it.</summary>
  internal static Action<string>? Log;
  private static void PluginLogWrite(string message) => Log?.Invoke(message);

  private void InsertRunsOneByOne(int position, IReadOnlyList<Run> runs)
  {
    foreach (var run in runs)
    {
      _box.Select(position, 0);
      _box.SelectionColor = run.Color;
      _box.SelectionBackColor = run.Back ?? _box.BackColor;
      var style = (run.Bold ? FontStyle.Bold : 0) | (run.Italic ? FontStyle.Italic : 0) |
                  (run.Underline ? FontStyle.Underline : 0) | (run.Strike ? FontStyle.Strikeout : 0);
      var family = run.Symbol ? "Segoe UI Symbol"
        : run.Mono ? Fonts.Resolve(Theme.Current.CodeFontFamily, "Consolas")
        : _box.Font.FontFamily.Name;
      var size = (run.Mono ? Theme.Current.CodeFontSize * _box.Font.Size / Theme.Current.FontSize : _box.Font.Size) * run.Scale;
      _box.SelectionFont = new Font(family, size, style);
      _box.SelectedText = run.Text;

      // Every run sets its paragraph's indents (a new paragraph would otherwise inherit the
      // previous one's). Leading newlines end the previous paragraph, so they're left out.
      int lead = 0;
      while (lead < run.Text.Length && run.Text[lead] == '\n') lead++;
      if (lead < run.Text.Length)
      {
        _box.Select(position + lead, run.Text.Length - lead);
        if (_box.SelectionIndent != run.Indent) _box.SelectionIndent = run.Indent;
        if (_box.SelectionHangingIndent != run.Hang) _box.SelectionHangingIndent = run.Hang;
      }
      position += run.Text.Length;
    }
  }

  private void AppendPlain(string text, Color color, bool bold = false, bool italic = false)
  {
    if (_page != null) { PageLine(text, color); return; }
    InsertRuns(_box.TextLength, new[] { new Run(text.Replace("\r\n", "\n"), color, bold, italic) });
    _box.Select(_box.TextLength, 0);
    _box.ScrollToCaret();
  }

  internal static string FormatSeconds(TimeSpan t) =>
    t.TotalSeconds < 60 ? $"{Math.Max(1, (int)Math.Round(t.TotalSeconds))}s" : $"{(int)t.TotalMinutes}m {t.Seconds}s";

  // ---- Theme ---------------------------------------------------------------

  /// <summary>
  /// Recolor (and re-font) everything already in the conversation for a new theme. Each text
  /// color of the old theme maps to the same role in the new one, through the RTF color table,
  /// so turns don't need re-drawing and lines that aren't part of a turn change too.
  /// </summary>
  public void ApplyTheme(PaletteTheme old, PaletteTheme now)
  {
    if (View.IsDisposed) return;
    var map = new Dictionary<int, Color>();
    var from = old.ConversationRoles; var to = now.ConversationRoles;
    for (int i = 0; i < from.Length; i++) map.TryAdd(from[i].ToArgb() & 0xFFFFFF, to[i]);
    // Backgrounds behind text: the page first, then code spans (only when they differ from the page)
    map.TryAdd(old.Background.ToArgb() & 0xFFFFFF, now.Background);
    map.TryAdd(old.Code.ToArgb() & 0xFFFFFF, now.Code);

    foreach (var turn in _turns)
      for (int i = 0; i < turn.Footer.Count; i++)
        if (map.TryGetValue(turn.Footer[i].Color.ToArgb() & 0xFFFFFF, out var c)) turn.Footer[i] = (turn.Footer[i].Text, c);

    if (_page != null) { PageTheme(now); return; }

    var rtf = RtfTheme.Remap(_box.Rtf ?? "", map,
      Fonts.Resolve(old.FontFamily), Fonts.Resolve(now.FontFamily), old.FontSize, now.FontSize);

    var scroll = GetScroll();
    int selStart = _box.SelectionStart, selLength = _box.SelectionLength;
    SetRedraw(false);
    _box.ReadOnly = false;
    try
    {
      // Setting Font resets every run's formatting; the RTF below puts it back
      _box.Font = now.CreateFont();
      _box.BackColor = now.Background;
      _box.ForeColor = now.Text;
      _box.Rtf = rtf;
      (_box as ConversationBox)?.InvalidateOverlay();
      _box.Select(Math.Min(selStart, _box.TextLength), selLength);
    }
    finally
    {
      _box.ReadOnly = true;
      SetScroll(scroll);
      SetRedraw(true);
      _box.Invalidate();
    }
  }

  // ---- Win32: freeze drawing and keep the scroll position while re-drawing ----

  private const int WM_SETREDRAW = 0x000B;
  private const int EM_GETSCROLLPOS = 0x0400 + 221;
  private const int EM_SETSCROLLPOS = 0x0400 + 222;

  [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
  [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref Point lParam);

  private void SetRedraw(bool on)
  {
    if (_box.IsHandleCreated) SendMessage(_box.Handle, WM_SETREDRAW, (IntPtr)(on ? 1 : 0), IntPtr.Zero);
  }

  private Point GetScroll()
  {
    var p = Point.Empty;
    if (_box.IsHandleCreated) SendMessage(_box.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref p);
    return p;
  }

  private void SetScroll(Point p)
  {
    if (_box.IsHandleCreated) SendMessage(_box.Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref p);
  }
}

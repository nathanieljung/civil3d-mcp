using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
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
/// The work lines are collapsed; click one to list its steps. While the turn runs,
/// the lines update in place and Claude's text streams in below them. Text that is
/// followed by more work moves into "Progress notes", so what remains at the end is
/// the recap. Turns are kept as data and re-drawn when their structure changes.
/// </summary>
internal sealed class ConversationLog
{
  private static readonly Color UserColor = Color.FromArgb(0x1F, 0x4E, 0x8C);
  private static readonly Color WorkColor = Color.FromArgb(0x6B, 0x6B, 0x6B);
  private static readonly Color DetailColor = Color.FromArgb(0x8A, 0x8A, 0x8A);
  private static readonly Color InfoColor = Color.FromArgb(0x2E, 0x7D, 0x32);
  private static readonly Color ErrorColor = Color.FromArgb(0xC6, 0x28, 0x28);

  private const string ThinkingKey = "∴thinking";
  private const string NotesKey = "∴notes";

  private readonly RichTextBox _box;
  private readonly List<Turn> _turns = new();
  private Turn? _live;

  public ConversationLog(RichTextBox box)
  {
    _box = box;
  }

  public bool IsThinking => _live?.ThinkingClock.IsRunning == true;

  // ---- Model -------------------------------------------------------------

  private sealed class Turn
  {
    public int Start;                 // position of the turn's first character in the log
    public int Length;                // characters the turn currently occupies
    public required string Prompt;
    public readonly List<Group> Groups = new();
    public readonly List<string> Errors = new();
    public readonly List<(string Text, Color Color)> Footer = new();
    public readonly StringBuilder Text = new();   // Claude's current text: the recap, if no work follows it
    public string TextShown = "";                 // recap text as currently drawn
    public bool Live = true;

    public readonly Stopwatch ThinkingClock = new();
    public readonly StringBuilder ThinkingText = new();
  }

  private sealed class Group
  {
    public required string Key;
    public required string Label;
    public readonly List<Step> Steps = new();
    public bool Expanded;
    public int HeaderOffset;          // where the header was drawn, relative to the turn start
    public int HeaderLength;
    public bool CanExpand => Steps.Count > 0;
  }

  private sealed class Step
  {
    private static int _next;
    public readonly int Order = Interlocked.Increment(ref _next);   // when it happened, across groups
    public required string Text;
    public string? Detail;            // "approved", "denied", "error: …"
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

  /// <summary>A quiet gray line at the end of the turn, e.g. "done in 4.2s".</summary>
  public void AppendFooter(string text)
  {
    if (_live != null) { _live.Footer.Add((text, DetailColor)); Render(_live); return; }
    AppendPlain(text + "\n", DetailColor, italic: true);
  }

  // ---- Turn lifecycle ------------------------------------------------------

  public void BeginTurn(string prompt)
  {
    if (_live != null) EndTurn();
    var turn = new Turn { Prompt = prompt, Start = _box.TextLength };
    _turns.Add(turn);
    _live = turn;
    Render(turn);
  }

  public void EndTurn()
  {
    var turn = _live;
    if (turn == null) return;
    EndThinking();
    turn.Live = false;
    _live = null;
    Render(turn);
  }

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

    // Fast path: streamed text usually just extends what's drawn, at the end of the log
    var shown = turn.Text.ToString().Trim();
    if (turn.TextShown.Length > 0 && shown.StartsWith(turn.TextShown, StringComparison.Ordinal) && IsLast(turn))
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
      Render(turn);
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

  public void AppendToolCall(string toolName, string summary)
  {
    var turn = EnsureLive();
    if (turn.ThinkingClock.IsRunning) EndThinking();
    MoveTextToNotes(turn);

    var shortName = ToolNames.Short(toolName);
    var (key, label) = shortName switch
    {
      "civil3d_query" => ("civil3d_query", "Read the drawing"),
      "civil3d_execute" => ("civil3d_execute", "Changed the drawing"),
      "civil3d_skills" => ("civil3d_skills", "Looked up code skills"),
      _ when shortName.Contains(": ") => ("server:" + shortName[..shortName.IndexOf(": ")], "Used " + shortName[..shortName.IndexOf(": ")]),
      _ => (shortName, shortName),
    };

    // summary looks like "→ civil3d_query: List surfaces"; keep the part after the tool name
    var prefix = $"→ {shortName}";
    var text = summary.StartsWith(prefix, StringComparison.Ordinal) ? summary[prefix.Length..].TrimStart(':', ' ') : summary;
    if (text.Length == 0) text = shortName.Contains(": ") ? shortName[(shortName.IndexOf(": ") + 2)..] : shortName;

    GetGroup(turn, key, label).Steps.Add(new Step { Text = text });
    Render(turn);
  }

  public void AppendToolError(string message)
  {
    var turn = _live;
    var step = turn == null ? null : LastToolStep(turn);
    if (step == null) { AppendError("Tool error: " + message); return; }
    step.Detail = "error: " + message;
    Render(turn!);
  }

  /// <summary>Record the user's answer in the approval dialog against the matching step.</summary>
  public void NoteApproval(bool approved, string what)
  {
    var turn = _live;
    if (turn == null) { AppendInfo((approved ? "✔ Approved: " : "✖ Denied: ") + what); return; }

    var step = ToolSteps(turn).LastOrDefault(s => s.Detail == null && s.Text == what)
               ?? LastToolStep(turn);
    if (step == null) return;
    step.Detail = approved ? "approved" : "denied";
    Render(turn);
  }

  // ---- Expand / collapse -----------------------------------------------------

  /// <summary>Toggle the work line under the mouse. Returns false if there isn't one.</summary>
  public bool ToggleAt(Point location)
  {
    var hit = HitTest(location);
    if (hit == null) return false;
    hit.Value.Group.Expanded = !hit.Value.Group.Expanded;
    Render(hit.Value.Turn, keepView: true);
    return true;
  }

  public bool IsOverToggle(Point location) => HitTest(location) != null;

  public bool AnyCollapsed => _turns.Any(t => t.Groups.Any(g => g.CanExpand && !g.Expanded));
  public bool AnyExpanded => _turns.Any(t => t.Groups.Any(g => g.Expanded));

  public void SetAll(bool expanded)
  {
    foreach (var turn in _turns)
    {
      var changed = turn.Groups.Where(g => g.CanExpand && g.Expanded != expanded).ToList();
      if (changed.Count == 0) continue;
      foreach (var g in changed) g.Expanded = expanded;
      Render(turn, keepView: true);
    }
  }

  private (Turn Turn, Group Group)? HitTest(Point location)
  {
    if (_turns.Count == 0) return null;
    int index = _box.GetCharIndexFromPosition(location);

    // GetCharIndexFromPosition snaps to the nearest character: make sure the
    // mouse is actually on that character's line
    var pos = _box.GetPositionFromCharIndex(index);
    if (location.Y < pos.Y || location.Y > pos.Y + _box.Font.Height + 4) return null;

    foreach (var turn in _turns)
    {
      if (index < turn.Start || index > turn.Start + turn.Length) continue;
      foreach (var group in turn.Groups)
      {
        int start = turn.Start + group.HeaderOffset;
        if (group.CanExpand && index >= start && index <= start + group.HeaderLength) return (turn, group);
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

  private bool IsLast(Turn turn) => turn.Start + turn.Length == _box.TextLength;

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

  /// <summary>Tool steps in the order they happened (groups hold them by kind).</summary>
  private static IEnumerable<Step> ToolSteps(Turn turn) =>
    turn.Groups.Where(g => g.Key is not (ThinkingKey or NotesKey)).SelectMany(g => g.Steps).OrderBy(s => s.Order);

  private static Step? LastToolStep(Turn turn) => ToolSteps(turn).LastOrDefault();

  /// <summary>Text followed by more work isn't the recap: file it under "Progress notes".</summary>
  private static void MoveTextToNotes(Turn turn)
  {
    var text = turn.Text.ToString().Trim();
    turn.Text.Clear();
    if (text.Length > 0) GetGroup(turn, NotesKey, "Progress notes").Steps.Add(new Step { Text = text });
  }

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
    int denied = group.Steps.Count(s => s.Detail == "denied");
    int errors = group.Steps.Count(s => s.Detail?.StartsWith("error") == true);
    if (denied > 0) text += $" · {denied} denied";
    if (errors > 0) text += $" · {errors} failed";
    return text;
  }

  // ---- Drawing ---------------------------------------------------------------

  private readonly record struct Run(string Text, Color Color, bool Bold = false, bool Italic = false);

  private List<Run> BuildRuns(Turn turn)
  {
    var runs = new List<Run> { new(turn.Prompt.Length > 0 ? "\nYou: " + turn.Prompt + "\n" : "\n", UserColor, Bold: true) };
    int offset = runs[0].Text.Length;

    // Work lines in the order they first happened, with progress notes last, just above the recap
    foreach (var group in turn.Groups.OrderBy(g => g.Key == NotesKey ? 1 : 0))
    {
      var header = HeaderText(turn, group);
      group.HeaderOffset = offset;
      group.HeaderLength = header.Length;
      runs.Add(new Run(header + "\n", WorkColor, Italic: true));
      offset += header.Length + 1;

      if (!group.Expanded) continue;
      foreach (var step in group.Steps)
      {
        var line = "    • " + step.Text.Replace("\n", "\n      ") + (step.Detail != null ? $"  ({step.Detail})" : "") + "\n";
        runs.Add(new Run(line, step.Detail is "denied" || step.Detail?.StartsWith("error") == true ? ErrorColor : DetailColor));
        offset += line.Length;
      }
    }

    foreach (var error in turn.Errors)
    {
      runs.Add(new Run(error + "\n", ErrorColor));
      offset += error.Length + 1;
    }

    // The recap goes last while the turn is live, so streamed text can be appended at the end
    turn.TextShown = turn.Text.ToString().Trim();
    if (turn.TextShown.Length > 0)
    {
      runs.Add(new Run(turn.TextShown + (turn.Live ? "" : "\n"), _box.ForeColor));
    }

    if (!turn.Live)
    {
      foreach (var (text, color) in turn.Footer) runs.Add(new Run(text + "\n", color, Italic: color == DetailColor));
    }
    return runs;
  }

  /// <summary>Re-draw a turn in place, moving the turns after it if its length changed.</summary>
  private void Render(Turn turn, bool keepView = false)
  {
    var runs = BuildRuns(turn);
    bool wasAtEnd = turn.Start + turn.Length >= _box.TextLength;

    var scroll = GetScroll();
    SetRedraw(false);
    try
    {
      Replace(turn.Start, turn.Length, runs);
    }
    finally
    {
      SetRedraw(true);
    }

    int newLength = runs.Sum(r => r.Text.Length);
    int delta = newLength - turn.Length;
    turn.Length = newLength;
    if (delta != 0)
    {
      foreach (var other in _turns)
      {
        if (other != turn && other.Start > turn.Start) other.Start += delta;
      }
    }

    if (keepView || !wasAtEnd)
    {
      _box.Select(turn.Start, 0);
      SetScroll(scroll);
    }
    else
    {
      _box.Select(_box.TextLength, 0);
      _box.ScrollToCaret();
    }
    _box.Invalidate();
  }

  private void Replace(int start, int length, IReadOnlyList<Run> runs)
  {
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
    foreach (var run in runs)
    {
      _box.Select(position, 0);
      _box.SelectionColor = run.Color;
      _box.SelectionFont = new Font(_box.Font, (run.Bold ? FontStyle.Bold : 0) | (run.Italic ? FontStyle.Italic : 0));
      _box.SelectedText = run.Text;
      position += run.Text.Length;
    }
  }

  private void AppendPlain(string text, Color color, bool bold = false, bool italic = false)
  {
    InsertRuns(_box.TextLength, new[] { new Run(text.Replace("\r\n", "\n"), color, bold, italic) });
    _box.Select(_box.TextLength, 0);
    _box.ScrollToCaret();
  }

  internal static string FormatSeconds(TimeSpan t) =>
    t.TotalSeconds < 60 ? $"{Math.Max(1, (int)Math.Round(t.TotalSeconds))}s" : $"{(int)t.TotalMinutes}m {t.Seconds}s";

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

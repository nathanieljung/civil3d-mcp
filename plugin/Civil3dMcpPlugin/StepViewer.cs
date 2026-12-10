using System.Diagnostics;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using Turn = Civil3DMcpPlugin.ConversationLog.Turn;
using ToolStep = Civil3DMcpPlugin.ConversationLog.ToolStep;

namespace Civil3DMcpPlugin;

/// <summary>Opens and updates the single step viewer window.</summary>
internal static class StepViewer
{
  private static StepViewerForm? _form;

  /// <summary>Show the viewer, selecting a step (or the latest turn's steps when none is given).</summary>
  public static void ShowStep(ConversationLog log, Turn? turn, ToolStep? step)
  {
    if (_form == null || _form.IsDisposed)
    {
      _form = new StepViewerForm(log);
      ShowModeless(_form);
    }
    else
    {
      if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
      _form.Activate();
    }
    _form.ShowStep(turn, step);
  }

  /// <summary>Raised when a viewer window is created, so features can add buttons (see <see cref="StepViewerForm.AddAction"/>).</summary>
  public static event Action<StepViewerForm>? Created;

  /// <summary>
  /// Extra text shown under a step's result (e.g. the objects a change created). Each
  /// function returns null when it has nothing for that step.
  /// </summary>
  public static readonly List<Func<ToolStep, string?>> ResultExtras = new();

  internal static void RaiseCreated(StepViewerForm form)
  {
    foreach (var handler in Created?.GetInvocationList().Cast<Action<StepViewerForm>>() ?? Enumerable.Empty<Action<StepViewerForm>>())
    {
      try { handler(form); }
      catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[C3D-MCP] step viewer extension failed: {ex.Message}"); }
    }
  }

  /// <summary>Keep an open viewer in step with the conversation.</summary>
  public static void TurnChanged(Turn turn)
  {
    if (_form is { IsDisposed: false }) _form.OnTurnChanged(turn);
  }

  // Owned by the AutoCAD main window so it stays on top of the drawing.
  // Kept in its own method so the AutoCAD reference only loads when actually used.
  [MethodImpl(MethodImplOptions.NoInlining)]
  private static void ShowModeless(Form form)
  {
    try
    {
      Autodesk.AutoCAD.ApplicationServices.Application.ShowModelessDialog(form);
    }
    catch (Exception)
    {
      form.Show();
    }
  }
}

/// <summary>
/// A turn's tool calls as numbered steps: code, result, status and timing, with
/// copy/save, re-run and "ask Claude about this step". Partial so features can add to it
/// in their own files; most only need <see cref="StepViewer.Created"/> and <see cref="AddAction"/>.
/// </summary>
internal sealed partial class StepViewerForm : Form
{
  private static Color Muted => Theme.Current.TextMuted;
  private static Color Bad => Theme.Current.Error;
  private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

  private readonly ConversationLog _log;
  private readonly ComboBox _turnPicker;
  private readonly ListView _steps;
  private readonly Label _header;
  private readonly Label _meta;
  private readonly CodeView _code;
  private readonly Label _resultLabel;
  private readonly CodeView _result;
  private readonly Button _copy, _saveStep, _saveTurn, _rerun, _askButton;
  private readonly TextBox _ask;
  private readonly System.Windows.Forms.Timer _ticker = new() { Interval = 500 };
  private readonly FlowLayoutPanel _actions;

  private readonly List<Turn> _turnItems = new();
  private readonly Dictionary<ToolStep, string> _reruns = new();
  private Turn? _turn;
  private bool _rerunning;
  private bool _populating;

  public StepViewerForm(ConversationLog log)
  {
    _log = log;
    Text = "Claude: Civil 3D steps";
    Size = new Size(960, 620);
    MinimumSize = new Size(640, 400);
    StartPosition = FormStartPosition.CenterScreen;
    ShowInTaskbar = false;
    Font = new Font("Segoe UI", 9f);

    var mono = Theme.Current.CreateCodeFont();
    Load += (_, _) => DialogTheme.Apply(this);

    // ---- Top: which turn ----
    _turnPicker = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    _turnPicker.SelectedIndexChanged += (_, _) =>
    {
      if (_populating || _turnPicker.SelectedIndex < 0) return;
      ShowTurn(_turnItems[_turnPicker.SelectedIndex], null);
    };
    var top = new Panel { Dock = DockStyle.Top, Height = 32, Padding = new Padding(8, 6, 8, 2) };
    top.Controls.Add(_turnPicker);
    top.Controls.Add(new Label { Text = "Task:", Dock = DockStyle.Left, Width = 40, TextAlign = ContentAlignment.MiddleLeft });

    // ---- Left: numbered steps ----
    _steps = new ListView
    {
      Dock = DockStyle.Fill,
      View = View.Details,
      FullRowSelect = true,
      HideSelection = false,
      MultiSelect = false,
      HeaderStyle = ColumnHeaderStyle.Nonclickable,
      ShowItemToolTips = true,   // full step title on hover when the column cuts it off
    };
    _steps.Columns.Add("#", 34);
    _steps.Columns.Add("Step", 210);
    _steps.Columns.Add("Time", 60, HorizontalAlignment.Right);
    _steps.SelectedIndexChanged += (_, _) => ShowDetails();

    // ---- Right: code and result ----
    // Title (bold) and details (tool, status, error) wrap onto as many lines as they need
    _header = new Label { Dock = DockStyle.Top, Font = new Font(Font.FontFamily, 10f, FontStyle.Bold), Padding = new Padding(0, 4, 0, 2), UseMnemonic = false };
    _meta = new Label { Dock = DockStyle.Top, ForeColor = Muted, Padding = new Padding(0, 0, 0, 6), UseMnemonic = false };
    _header.Resize += (_, _) => FitHeight(_header);
    _meta.Resize += (_, _) => FitHeight(_meta);
    _code = new CodeView { Dock = DockStyle.Fill, Font = mono };
    _resultLabel = new Label { Dock = DockStyle.Top, Height = 22, TextAlign = ContentAlignment.BottomLeft, ForeColor = Muted };
    _result = new CodeView { Dock = DockStyle.Fill, Font = mono };

    var codeAndResult = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 300 };
    codeAndResult.Panel1.Controls.Add(_code);
    codeAndResult.Panel2.Controls.Add(_result);
    codeAndResult.Panel2.Controls.Add(_resultLabel);

    var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 0, 0, 0) };
    right.Controls.Add(codeAndResult);
    right.Controls.Add(_meta);
    right.Controls.Add(_header);

    var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 320, Padding = new Padding(8, 4, 8, 4) };
    split.Panel1.Controls.Add(_steps);
    split.Panel2.Controls.Add(right);

    // ---- Bottom: actions ----
    _copy = new Button { Text = "Copy code", AutoSize = true };
    _copy.Click += (_, _) => { if (CodeText(Current) is { Length: > 0 } code) Clipboard.SetText(code); };
    _saveStep = new Button { Text = "Save step…", AutoSize = true };
    _saveStep.Click += (_, _) => SaveStep();
    _saveTurn = new Button { Text = "Save task as script…", AutoSize = true };
    _saveTurn.Click += (_, _) => SaveTurn();
    _rerun = new Button { Text = "Re-run", AutoSize = true };
    _rerun.Click += async (_, _) => await RerunAsync();
    var tips = new ToolTip();
    tips.SetToolTip(_rerun, "Run this step's code again now. Changes to the drawing ask for approval first. Claude isn't told about re-runs.");
    tips.SetToolTip(_saveTurn, "Save every step in this task as one commented .cs file.");

    var actions = _actions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(6, 4, 6, 0), WrapContents = false };
    actions.Controls.AddRange(new Control[] { _copy, _saveStep, _saveTurn, _rerun });

    _ask = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "Ask Claude about this step, e.g. why did it fail? (Enter to send)" };
    _ask.KeyDown += (_, e) =>
    {
      if (e.KeyCode != Keys.Enter) return;
      e.SuppressKeyPress = true;
      AskClaude();
    };
    _askButton = new Button { Text = "Ask Claude", AutoSize = true, Dock = DockStyle.Right };
    _askButton.Click += (_, _) => AskClaude();
    var askRow = new Panel { Dock = DockStyle.Top, Height = 32, Padding = new Padding(8, 4, 8, 4) };
    askRow.Controls.Add(_ask);
    askRow.Controls.Add(_askButton);

    var bottom = new Panel { Dock = DockStyle.Bottom, Height = 72 };
    bottom.Controls.Add(askRow);
    bottom.Controls.Add(actions);

    Controls.Add(split);
    Controls.Add(top);
    Controls.Add(bottom);

    // Splitter positions only stick once the window has its real size:
    // steps list ~1/3 of the width, code above a slightly smaller result pane
    Load += (_, _) =>
    {
      split.SplitterDistance = Math.Max(260, split.Width / 3);
      codeAndResult.SplitterDistance = Math.Max(120, (int)(codeAndResult.Height * 0.55));
      _steps.Columns[1].Width = Math.Max(150, split.SplitterDistance - _steps.Columns[0].Width - _steps.Columns[2].Width - 8);
    };

    // Running steps show a live time; the Ask button follows whether Claude is busy
    _ticker.Tick += (_, _) => Tick();
    _ticker.Start();
    FormClosed += (_, _) => _ticker.Dispose();

    PopulateTurns();
    StepViewer.RaiseCreated(this);
  }

  // ---- For features ------------------------------------------------------

  /// <summary>Add a button to the action row (after Re-run). Enable it from <see cref="StepSelected"/>.</summary>
  public void AddAction(Button button) => _actions.Controls.Add(button);

  /// <summary>The selected step, if any.</summary>
  public ToolStep? CurrentStep => Current;

  /// <summary>The turn being shown, if any.</summary>
  public Turn? CurrentTurn => _turn;

  /// <summary>Raised when the shown step changes, and every half second while the window is open (to refresh buttons).</summary>
  public event Action? StepSelected;

  private ToolStep? Current => _steps.SelectedItems.Count > 0 ? _steps.SelectedItems[0].Tag as ToolStep : null;

  private int CurrentNumber => _steps.SelectedIndices.Count > 0 ? _steps.SelectedIndices[0] + 1 : 0;

  // ---- Selecting turns and steps ---------------------------------------------

  public void ShowStep(Turn? turn, ToolStep? step)
  {
    PopulateTurns();
    turn ??= _turnItems.LastOrDefault();
    if (turn != null) ShowTurn(turn, step);
  }

  public void OnTurnChanged(Turn turn)
  {
    bool followingLatest = _turn == null || _turn == _turnItems.LastOrDefault();
    PopulateTurns();

    if (turn == _turn) ShowTurn(turn, Current);
    else if (followingLatest && _turnItems.Contains(turn) && turn == _turnItems.Last()) ShowTurn(turn, null);
  }

  private void PopulateTurns()
  {
    var turns = _log.Turns.Where(t => t.ToolSteps.Any()).ToList();
    if (turns.SequenceEqual(_turnItems)) return;

    _populating = true;
    try
    {
      _turnItems.Clear();
      _turnItems.AddRange(turns);
      _turnPicker.Items.Clear();
      foreach (var t in turns)
      {
        var prompt = t.Prompt.Length > 0 ? t.Prompt : "(no prompt)";
        _turnPicker.Items.Add($"{t.Number}. {ConversationLog.FirstLine(prompt, 80)}  ({t.ToolSteps.Count()} steps)");
      }
      if (_turn != null && _turnItems.Contains(_turn)) _turnPicker.SelectedIndex = _turnItems.IndexOf(_turn);
    }
    finally
    {
      _populating = false;
    }
  }

  private void ShowTurn(Turn turn, ToolStep? select)
  {
    _turn = turn;
    _populating = true;
    try
    {
      int index = _turnItems.IndexOf(turn);
      if (index >= 0 && _turnPicker.SelectedIndex != index) _turnPicker.SelectedIndex = index;

      var steps = turn.ToolSteps.ToList();
      select ??= Current is { } current && steps.Contains(current) ? current : steps.FirstOrDefault();

      _steps.BeginUpdate();
      _steps.Items.Clear();
      for (int i = 0; i < steps.Count; i++)
      {
        var item = new ListViewItem(new[] { (i + 1).ToString(), StepLabel(steps[i]), TimeText(steps[i]) })
        {
          Tag = steps[i],
          ToolTipText = steps[i].Text,
        };
        if (steps[i].IsError || steps[i].Approved == false) item.ForeColor = Bad;
        _steps.Items.Add(item);
        if (steps[i] == select) item.Selected = true;
      }
      _steps.EndUpdate();
    }
    finally
    {
      _populating = false;
    }
    _steps.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.EnsureVisible();
    ShowDetails();
  }

  private static string StepLabel(ToolStep step)
  {
    string icon = step.Approved == false ? "⛔" : step.IsError ? "✖" : step.Done ? "✔" : step.Pending ? "…" : "–";
    string kind = step.ShortName switch
    {
      "civil3d_query" => "query",
      "civil3d_execute" => "change",
      "civil3d_skills" => "skills",
      var other => other.Contains(": ") ? other[..other.IndexOf(": ")] : other,
    };
    return $"{icon} [{kind}] {step.Text}";
  }

  private static string TimeText(ToolStep step) =>
    step.Approved == false || !(step.Done || step.Pending) ? ""
      : ConversationLog.FormatDuration(step.Clock.Elapsed) + (step.Pending ? "…" : "");

  // ---- Details ---------------------------------------------------------------

  private void ShowDetails()
  {
    if (_populating) return;
    var step = Current;

    if (step == null)
    {
      SetHeader(_turn == null ? "No steps yet" : "Select a step", "", ForeColor);
      _code.SetCode("", "");
      _result.SetCode("", "");
      _resultLabel.Text = "";
      UpdateButtons();
      return;
    }

    // Details line: what kind of step, approval, timing and (in full) the error
    var details = new List<string>
    {
      step.ShortName switch
      {
        "civil3d_query" => "civil3d_query (read-only)",
        "civil3d_execute" => "civil3d_execute (changes the drawing)",
        var other => other,
      },
    };
    if (step.Approved == true) details.Add("approved");
    if (step.Approved == false) details.Add("denied");
    if (step.Done && step.Approved != false) details.Add(ConversationLog.FormatDuration(step.Clock.Elapsed));
    else if (step.Pending) details.Add("running…");
    if (step.IsError && step.Approved != false) details.Add("error: " + ConversationLog.ErrorSummary(step.Result ?? "", 400));

    SetHeader($"Step {CurrentNumber}: {step.Text}", string.Join("  ·  ", details),
      step.IsError || step.Approved == false ? Bad : ForeColor);

    // Scripts are C#; other tools' input is JSON
    _code.SetCode(CodeText(step) ?? "(no input)", step.Code != null ? "csharp" : step.Input != null ? "json" : "");
    var result = "";

    if (step.Approved == false)
    {
      _resultLabel.Text = "Not run: denied in the approval dialog";
      _resultLabel.ForeColor = Bad;
    }
    else if (!step.Done)
    {
      _resultLabel.Text = step.Pending ? "Waiting for the result…" : "No result was recorded for this step.";
      _resultLabel.ForeColor = Muted;
    }
    else
    {
      _resultLabel.Text = step.IsError ? "Error" : "Result";
      _resultLabel.ForeColor = step.IsError ? Bad : Muted;
      result = Pretty(step.Result!);
    }

    if (_reruns.TryGetValue(step, out var rerun))
      result = (result.Length > 0 ? result + "\n\n" : "") + rerun;
    foreach (var extra in StepViewer.ResultExtras)
    {
      string? text = null;
      try { text = extra(step); } catch { }
      if (!string.IsNullOrEmpty(text)) result = (result.Length > 0 ? result + "\n\n" : "") + text;
    }
    // JSON results are highlighted as JSON; errors and other text stay plain
    var trimmed = result.TrimStart();
    _result.SetCode(result, !step.IsError && (trimmed.StartsWith('{') || trimmed.StartsWith('[')) ? "json" : "");
    UpdateButtons();
  }

  private void SetHeader(string title, string details, Color color)
  {
    _header.Text = title;
    _header.ForeColor = color;
    _meta.Text = details;
    _meta.Visible = details.Length > 0;
    FitHeight(_header);
    FitHeight(_meta);
  }

  /// <summary>Grow a label to fit its text wrapped at the label's current width.</summary>
  private static void FitHeight(Label label)
  {
    int width = Math.Max(50, label.ClientSize.Width - label.Padding.Horizontal);
    var size = TextRenderer.MeasureText(label.Text.Length > 0 ? label.Text : " ", label.Font,
      new Size(width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    int height = size.Height + label.Padding.Vertical;
    if (label.Height != height) label.Height = height;
  }

  private void Tick()
  {
    UpdateButtons();
    if (_turn == null) return;

    // Refresh times of steps still running
    foreach (ListViewItem item in _steps.Items)
    {
      if (item.Tag is ToolStep { Done: false } step) item.SubItems[2].Text = TimeText(step);
    }
  }

  private void UpdateButtons()
  {
    var step = Current;
    bool hasCode = CodeText(step) is { Length: > 0 };
    _copy.Enabled = hasCode;
    _saveStep.Enabled = hasCode;
    _saveTurn.Enabled = _turn?.ToolSteps.Any() == true;
    _rerun.Enabled = step?.IsCivil3dCode == true && !_rerunning;
    _rerun.Text = _rerunning ? "Running…" : "Re-run";

    bool busy = ClaudeSession.IsRunning;
    _askButton.Enabled = step != null && !busy;
    _askButton.Text = busy ? "Claude is busy…" : "Ask Claude";
    StepSelected?.Invoke();
  }

  /// <summary>The C# for civil3d tools; the input as JSON for anything else.</summary>
  private static string? CodeText(ToolStep? step)
  {
    if (step == null) return null;
    if (step.Code != null) return step.Code;
    return step.Input?.ToJsonString(Indented);
  }

  private static string Pretty(string text)
  {
    var trimmed = text.Trim();
    if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '[')) return text;
    try { return JsonNode.Parse(trimmed)?.ToJsonString(Indented) ?? text; }
    catch { return text; }
  }

  private static string Crlf(string text) => text.Replace("\r\n", "\n").Replace("\n", "\r\n");

  // ---- Save ------------------------------------------------------------------

  private void SaveStep()
  {
    var step = Current;
    if (step == null || _turn == null) return;
    var script = new StringBuilder();
    AppendHeader(script, _turn);
    AppendStep(script, step, CurrentNumber);
    SaveScript($"step-{CurrentNumber}-{Slug(step.Text)}.cs", script.ToString());
  }

  private void SaveTurn()
  {
    if (_turn == null) return;
    var script = new StringBuilder();
    AppendHeader(script, _turn);
    int n = 0;
    foreach (var step in _turn.ToolSteps) AppendStep(script, step, ++n);
    SaveScript($"claude-task-{_turn.Number}.cs", script.ToString());
  }

  private static void AppendHeader(StringBuilder s, Turn turn)
  {
    s.AppendLine($"// Claude in Civil 3D: task {turn.Number}");
    if (turn.Prompt.Length > 0) s.AppendLine($"// Request: {turn.Prompt.Replace("\n", " ")}");
    s.AppendLine($"// Saved {DateTime.Now:yyyy-MM-dd HH:mm}");
    s.AppendLine("//");
    s.AppendLine("// Each step ran as its own script with these globals: Document, CivilDoc, Database,");
    s.AppendLine("// Transaction, Editor. civil3d_query steps were rolled back; civil3d_execute steps committed.");
    s.AppendLine();
  }

  private static void AppendStep(StringBuilder s, ToolStep step, int number)
  {
    var status = ConversationLog.StepStatus(step, live: false);
    s.AppendLine($"// ── Step {number}: {step.Text}");
    s.AppendLine($"// {step.ShortName}" + (status.Length > 0 ? $" · {status}" : ""));
    if (step.Result != null)
    {
      var lines = Pretty(step.Result).Replace("\r\n", "\n").Split('\n');
      s.AppendLine(step.IsError ? "// Error:" : "// Result:");
      foreach (var line in lines.Take(12)) s.AppendLine("//   " + line);
      if (lines.Length > 12) s.AppendLine($"//   … ({lines.Length - 12} more lines)");
    }

    if (step.Code != null)
    {
      // Wrap each step in braces so variable names from different steps don't collide
      s.AppendLine("{");
      foreach (var line in step.Code.Replace("\r\n", "\n").Split('\n')) s.AppendLine("  " + line);
      s.AppendLine("}");
    }
    else if (step.Input != null)
    {
      s.AppendLine("// Input:");
      foreach (var line in step.Input.ToJsonString(Indented).Split('\n')) s.AppendLine("//   " + line.TrimEnd('\r'));
    }
    s.AppendLine();
  }

  private void SaveScript(string fileName, string content)
  {
    using var dialog = new SaveFileDialog
    {
      FileName = fileName,
      Filter = "C# script (*.cs)|*.cs|Text file (*.txt)|*.txt|All files (*.*)|*.*",
      Title = "Save Claude's code",
    };
    if (dialog.ShowDialog(this) != DialogResult.OK) return;
    try
    {
      File.WriteAllText(dialog.FileName, content.Replace("\r\n", "\n").Replace("\n", "\r\n"));
    }
    catch (Exception ex)
    {
      MessageBox.Show(this, $"Could not save the file: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
  }

  private static string Slug(string text)
  {
    var slug = new string(text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
    while (slug.Contains("--")) slug = slug.Replace("--", "-");
    slug = slug.Trim('-');
    return slug.Length > 40 ? slug[..40].TrimEnd('-') : slug.Length == 0 ? "step" : slug;
  }

  // ---- Re-run ----------------------------------------------------------------

  private async Task RerunAsync()
  {
    var step = Current;
    if (step?.Code == null || !step.IsCivil3dCode || _rerunning) return;
    bool write = step.ShortName == "civil3d_execute";

    if (write)
    {
      using var confirm = new ApprovalForm(
        "Re-run this change to the drawing?",
        $"Step {CurrentNumber}: {step.Text}\r\nThis runs the code again now. Claude isn't told about it.",
        step.Code);
      if (confirm.ShowDialog(this) != DialogResult.Yes) return;
    }

    _rerunning = true;
    UpdateButtons();
    var clock = Stopwatch.StartNew();
    string text;
    try
    {
      var parameters = new JsonObject
      {
        ["code"] = step.Code,
        ["readOnly"] = !write,
        ["description"] = $"Re-run from step viewer: {step.Text}",
      };
      var result = await CommandDispatcher.DispatchAsync("executeCode", parameters, RpcRequest.Local);
      text = $"── Re-run at {DateTime.Now:HH:mm:ss} · {ConversationLog.FormatDuration(clock.Elapsed)} ──\n{Pretty(PluginRuntime.ToJson(result))}";
    }
    catch (Exception ex)
    {
      text = $"── Re-run at {DateTime.Now:HH:mm:ss} failed · {ConversationLog.FormatDuration(clock.Elapsed)} ──\n{ex.Message}";
    }
    finally
    {
      _rerunning = false;
    }

    _reruns[step] = text;
    if (Current == step) ShowDetails();
    UpdateButtons();
  }

  // ---- Ask Claude ------------------------------------------------------------

  private void AskClaude()
  {
    var step = Current;
    if (step == null || ClaudeSession.IsRunning) return;

    var question = _ask.Text.Trim();
    if (question.Length == 0) question = "Explain what this step did and what its result means.";
    int number = CurrentNumber;

    var prompt = new StringBuilder();
    prompt.AppendLine($"Question about step {number} of task {_turn?.Number} (\"{step.Text}\", {step.ShortName}):");
    prompt.AppendLine(question);
    prompt.AppendLine();
    if (CodeText(step) is { } code)
    {
      prompt.AppendLine(step.Code != null ? "The step's code:" : "The step's input:");
      prompt.AppendLine(step.Code != null ? "```csharp" : "```json");
      prompt.AppendLine(code);
      prompt.AppendLine("```");
    }
    if (step.Approved == false)
    {
      prompt.AppendLine("The user denied this step in the approval dialog, so it did not run.");
    }
    else if (step.Result != null)
    {
      var result = step.Result.Length > 6000 ? step.Result[..6000] + "\n… (truncated)" : step.Result;
      prompt.AppendLine(step.IsError ? "It failed with:" : "Its result:");
      prompt.AppendLine("```");
      prompt.AppendLine(result);
      prompt.AppendLine("```");
    }
    if (_reruns.TryGetValue(step, out var rerun))
    {
      prompt.AppendLine("The user re-ran it from the step viewer:");
      prompt.AppendLine("```");
      prompt.AppendLine(rerun.Length > 3000 ? rerun[..3000] + "\n… (truncated)" : rerun);
      prompt.AppendLine("```");
    }

    _ask.Clear();
    ClaudeSession.Start(prompt.ToString(), newConversation: false, displayText: $"[Step {number}: {step.Text}] {question}");
    UpdateButtons();
  }
}

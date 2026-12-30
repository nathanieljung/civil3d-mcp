using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Civil3DMcpPlugin;

namespace PaletteBench;

/// <summary>
/// Plays a synthetic session through the palette's real ConversationBox and ConversationLog, at full speed,
/// and reports how long each call takes, early in the log and late in it, plus whole-log operations
/// (expand all, a theme change, re-drawing an old turn) and GDI handle counts.
///
///   dotnet run -c Release -- --tasks 500 --out results.md [--delta 8] [--width 420] [--height 900]
///                                        [--no-overlay] [--no-detect-urls] [--label "baseline"]
///   dotnet run -c Release -- --question panel.png [--light] [--multi | --typed number|station|pick|text]   (a picture of the question panel)
///   dotnet run -c Release -- --html preview.html [--tasks 3] [--light]   (the WebView2 view: a static page to open or screenshot)
/// </summary>
internal static class Program
{
  [STAThread]
  private static int Main(string[] args)
  {
    var options = Options.Parse(args);
    Application.EnableVisualStyles();
    Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
    var bench = new Bench(options);
    Application.Run(bench.Form);
    return bench.ExitCode;
  }
}

internal sealed record Options(int Tasks, int Delta, int Width, int Height, bool Overlay, bool DetectUrls, string Out, string Label, bool Micro, bool FocusLog, bool PerRun, string? Snapshot, string? Html, bool Light, string? Question, bool Multi, string? Typed)
{
  public static Options Parse(string[] args)
  {
    string Get(string name, string fallback)
    {
      int i = Array.IndexOf(args, name);
      return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
    }
    return new Options(
      int.Parse(Get("--tasks", "500"), CultureInfo.InvariantCulture),
      int.Parse(Get("--delta", "8"), CultureInfo.InvariantCulture),
      int.Parse(Get("--width", "420"), CultureInfo.InvariantCulture),
      int.Parse(Get("--height", "900"), CultureInfo.InvariantCulture),
      !args.Contains("--no-overlay"),
      !args.Contains("--no-detect-urls"),
      Get("--out", Path.Combine(AppContext.BaseDirectory, "bench-results.md")),
      Get("--label", "run"),
      args.Contains("--micro"),
      args.Contains("--focus-log"),
      args.Contains("--per-run"),
      Get("--snapshot", "") is { Length: > 0 } snap ? snap : null,
      Get("--html", "") is { Length: > 0 } html ? html : null,
      args.Contains("--light"),
      Get("--question", "") is { Length: > 0 } question ? question : null,
      args.Contains("--multi"),
      Get("--typed", "") is { Length: > 0 } typed ? typed : null);
  }
}

internal sealed partial class Bench
{
  private readonly Options _o;
  private readonly ConversationBox _box;
  private readonly ConversationLog _log;
  private readonly TextBox _input;
  private readonly List<string> _probe = new();
  private readonly Dictionary<string, List<double>> _early = new(), _late = new(), _all = new();
  private readonly List<(string Op, double Ms)> _once = new();
  private int _turnIndex;
  private int _toolId;

  public Form Form { get; }
  public int ExitCode { get; private set; }

  public Bench(Options o)
  {
    _o = o;
    ConversationLog.UseRtfInsert = !o.PerRun;
    var theme = Theme.Current;
    Form = new Form { Text = "PaletteBench", ClientSize = new Size(o.Width, o.Height), StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) };
    _box = new ConversationBox
    {
      Dock = DockStyle.Fill,
      ReadOnly = true,
      BorderStyle = BorderStyle.None,
      BackColor = theme.Background,
      ForeColor = theme.Text,
      Font = theme.CreateFont(),
      DetectUrls = o.DetectUrls,
      HideSelection = false,
    };
    Form.Controls.Add(_box);
    // The palette's message box: it normally has the keyboard focus, not the conversation
    _input = new TextBox { Dock = DockStyle.Bottom, Multiline = true, Height = 60 };
    if (!o.Micro) Form.Controls.Add(_input);
    if (o.Question != null)
    {
      if (o.Light) Theme.Set(Themes.AutodeskLight);
      _log = new ConversationLog(_page);
      Form.Shown += (_, _) => Form.BeginInvoke(new Action(RunQuestion));
      return;
    }
    if (o.Html != null)
    {
      if (o.Light) Theme.Set(Themes.AutodeskLight);
      _log = new ConversationLog(_page);
      Form.Shown += (_, _) => Form.BeginInvoke(new Action(RunHtml));
      return;
    }
    _log = new ConversationLog(_box);
    if (o.Overlay)
    {
      _box.CodeSpans = _log.InlineCodeSpans;
      _box.CodeBlocks = _log.CodeBlockSpans;
    }
    Form.Shown += (_, _) => Form.BeginInvoke(o.Micro ? new Action(Micro) : new Action(Run));
  }

  // ---- Micro: the RichEdit calls a re-draw makes, one at a time ------------------

  private void Micro()
  {
    try
    {
      var s = new StringBuilder($"# PaletteBench micro: {_o.Label}\n\nDetectUrls {(_o.DetectUrls ? "on" : "off")}. ms per call, 500 calls each, on a box holding about 25,000 characters.\n\n| Call | ms |\n|---|---:|\n");
      _box.ReadOnly = false;
      _box.Text = string.Concat(Enumerable.Repeat("Some log text with a link https://example.com and more words here.\n", 380));
      int end = _box.TextLength;
      var font = new Font("Segoe UI", 9f);

      void M(string name, Action a)
      {
        const int n = 500;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < n; i++) a();
        s.AppendLine($"| {name} | {sw.Elapsed.TotalMilliseconds / n:0.000} |");
      }

      M("Select(end, 0)", () => _box.Select(_box.TextLength, 0));
      M("SelectionColor =", () => _box.SelectionColor = Color.Red);
      M("SelectionBackColor =", () => _box.SelectionBackColor = Color.Black);
      M("SelectionFont = new Font", () => _box.SelectionFont = new Font("Segoe UI", 9f, FontStyle.Bold));
      M("SelectionFont = cached Font", () => _box.SelectionFont = font);
      M("SelectedText = \"abc\" at end", () => { _box.Select(_box.TextLength, 0); _box.SelectedText = "abc"; });
      M("SelectedText = \"abc\" at start", () => { _box.Select(0, 0); _box.SelectedText = "abc"; });
      M("SelectionIndent get (10 chars)", () => { _box.Select(_box.TextLength - 10, 10); _ = _box.SelectionIndent; });
      M("SelectionIndent = (10 chars)", () => { _box.Select(_box.TextLength - 10, 10); _box.SelectionIndent = 12; });
      M("ReadOnly off/on", () => { _box.ReadOnly = true; _box.ReadOnly = false; });
      M("TextLength", () => _ = _box.TextLength);
      M("ScrollToCaret", () => _box.ScrollToCaret());
      M("GetPositionFromCharIndex", () => _ = _box.GetPositionFromCharIndex(end / 2));
      M("Text (copy)", () => _ = _box.Text);

      // The same calls with drawing frozen, with RichEdit's notifications off, and both
      void Variants(string label, bool freeze, bool noEvents)
      {
        IntPtr mask = IntPtr.Zero;
        if (freeze) SendMessage(_box.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        if (noEvents) mask = SendMessage(_box.Handle, EM_SETEVENTMASK, IntPtr.Zero, IntPtr.Zero);
        try
        {
          M($"[{label}] Select(end, 0)", () => _box.Select(_box.TextLength, 0));
          M($"[{label}] SelectionColor =", () => _box.SelectionColor = Color.Red);
          M($"[{label}] SelectedText = \"abc\" at end", () => { _box.Select(_box.TextLength, 0); _box.SelectedText = "abc"; });
          M($"[{label}] ReadOnly off/on", () => { _box.ReadOnly = true; _box.ReadOnly = false; });
        }
        finally
        {
          if (noEvents) SendMessage(_box.Handle, EM_SETEVENTMASK, IntPtr.Zero, mask);
          if (freeze) { SendMessage(_box.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero); _box.Invalidate(); }
        }
      }
      Variants("frozen", true, false);
      Variants("no events", false, true);
      Variants("frozen + no events", true, true);

      // Visible, but focus on another control: no caret in the box
      var other = new TextBox { Dock = DockStyle.Top };
      Form.Controls.Add(other);
      other.Focus();
      Application.DoEvents();
      s.AppendLine($"| (box focused: {_box.Focused}) | |");
      M("[unfocused] Select(end, 0)", () => _box.Select(_box.TextLength, 0));
      M("[unfocused] SelectionColor =", () => _box.SelectionColor = Color.Red);
      M("[unfocused] SelectedText = \"abc\" at end", () => { _box.Select(_box.TextLength, 0); _box.SelectedText = "abc"; });

      // Modules loaded into this process that don't come with Windows or .NET (hooks show up here)
      var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
      var dotnet = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
      s.AppendLine();
      s.AppendLine("Modules from outside Windows and .NET:");
      foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
      {
        var path = m.FileName ?? "";
        if (path.StartsWith(windows, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.GetDirectoryName(dotnet)!, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)) continue;
        s.AppendLine("- " + path);
      }
      s.AppendLine();

      // Hidden window: no drawing at all
      Form.Hide();
      Application.DoEvents();
      M("[hidden] Select(end, 0)", () => _box.Select(_box.TextLength, 0));
      M("[hidden] SelectedText = \"abc\" at end", () => { _box.Select(_box.TextLength, 0); _box.SelectedText = "abc"; });
      File.WriteAllText(_o.Out, s.ToString());
    }
    catch (Exception ex)
    {
      File.WriteAllText(_o.Out, "Micro failed:\n\n" + ex);
      ExitCode = 1;
    }
    Form.Close();
  }

  // ---- The session -----------------------------------------------------------

  private void Run()
  {
    try
    {
      if (_o.FocusLog) _box.Focus(); else _input.Focus();
      Application.DoEvents();
      long gdiBefore = Handles(0), userBefore = Handles(1);
      var total = Stopwatch.StartNew();
      for (_turnIndex = 0; _turnIndex < _o.Tasks; _turnIndex++) PlayTask(_turnIndex);
      total.Stop();
      if (_o.Snapshot != null)
      {
        // A picture of the end of the log with the last turn's steps open, to compare drawing paths
        _log.Refresh(_log.Turns[^1]);
        foreach (var group in _log.Turns[^1].Groups) group.Expanded = true;
        _log.Refresh(_log.Turns[^1]);
        _box.SelectionStart = _box.TextLength;
        _box.ScrollToCaret();
        _input.Focus();
        for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(20); }
        // PrintWindow draws the window itself, even when another window covers it on screen
        using var whole = new Bitmap(Form.Width, Form.Height);
        using (var g = Graphics.FromImage(whole))
        {
          var hdc = g.GetHdc();
          try { PrintWindow(Form.Handle, hdc, PW_RENDERFULLCONTENT); } finally { g.ReleaseHdc(hdc); }
        }
        var boxOnForm = Form.RectangleToClient(_box.RectangleToScreen(_box.ClientRectangle));
        var formOrigin = Form.PointToScreen(Point.Empty);
        boxOnForm.Offset(formOrigin.X - Form.Left, formOrigin.Y - Form.Top);   // client to window coordinates
        using var bmp = whole.Clone(boxOnForm, whole.PixelFormat);
        bmp.Save(_o.Snapshot, System.Drawing.Imaging.ImageFormat.Png);
        File.WriteAllText(_o.Out, _box.Rtf ?? "");
        Form.Close();
        return;
      }
      long gdiAfterRun = Handles(0), userAfterRun = Handles(1);

      // Whole-log operations at the end of a long session
      Once("expand all (SetAll true)", () => _log.SetAll(true));
      Once("collapse all (SetAll false)", () => _log.SetAll(false));
      Once("re-draw first turn (Refresh)", () => _log.Refresh(_log.Turns[0]));
      Once("re-draw last turn (Refresh)", () => _log.Refresh(_log.Turns[^1]));
      Once("scroll to top + paint", () => { _box.SelectionStart = 0; _box.ScrollToCaret(); _box.Update(); });
      Once("scroll to end + paint", () => { _box.SelectionStart = _box.TextLength; _box.ScrollToCaret(); _box.Update(); });
      var dark = Theme.Current;
      var light = Themes.BuiltIn.First(t => t != dark);
      Once("theme change (ApplyTheme)", () => _log.ApplyTheme(dark, light));
      Once("theme change back", () => _log.ApplyTheme(light, dark));
      Once("read Text (whole log copy)", () => _ = _box.Text.Length);

      Report(total.Elapsed, gdiBefore, gdiAfterRun, Handles(0), userBefore, userAfterRun);
    }
    catch (Exception ex)
    {
      File.WriteAllText(_o.Out, "Bench failed:\n\n" + ex);
      ExitCode = 1;
    }
    Form.Close();
  }

  private void PlayTask(int n)
  {
    Time("BeginTurn", () => _log.BeginTurn(Prompt(n)));
    Time("BeginThinking", () => _log.BeginThinking());
    foreach (var piece in Chunks("Looking at the alignments and the corridor regions before changing anything.", 20))
      Time("AppendThinking", () => _log.AppendThinking(piece));
    Time("EndThinking", () => _log.EndThinking());

    int tools = 3 + n % 4;
    for (int t = 0; t < tools; t++)
    {
      // A short progress note before the call, streamed
      foreach (var piece in Chunks($"Checking step {t + 1}: the profile view labels and band sets.", _o.Delta))
      {
        Time("AppendTextDelta (note)", () => _log.AppendTextDelta(piece));
        if (_probe.Count < 40 && _log.LiveTurn is { } live)
          _probe.Add($"task {n + 1} tool {t + 1} piece \"{piece}\": shown={live.TextShown.Length} text={live.Text.ToString().Trim().Length} end={live.Start + live.Length} box={_box.TextLength}");
      }

      var id = "toolu_" + (++_toolId).ToString(CultureInfo.InvariantCulture);
      var tool = t % 3 == 2 ? "mcp__civil3d__civil3d_execute" : "mcp__civil3d__civil3d_query";
      var input = new JsonObject { ["code"] = SampleCode, ["description"] = $"Step {t + 1}" };
      Time("AppendToolCall", () => _log.AppendToolCall(tool, $"→ {tool[(tool.LastIndexOf("__") + 2)..]}: Step {t + 1} of task {n + 1}", id, input));
      if (tool.EndsWith("execute")) Time("NoteApproval", () => _log.NoteApproval(true, $"Step {t + 1} of task {n + 1}"));
      Time("AppendToolResult", () => _log.AppendToolResult(id, SampleResult, false));
    }

    foreach (var piece in Chunks(Recap(n), _o.Delta))
      Time("AppendTextDelta (recap)", () => _log.AppendTextDelta(piece));
    Time("EndTurn", () => _log.EndTurn());
  }

  /// <summary>Time a call, then the paint it caused, then the queued messages (timers such as the recap re-draw).</summary>
  private void Time(string op, Action action)
  {
    var sw = Stopwatch.StartNew();
    action();
    Add(op, sw.Elapsed.TotalMilliseconds);

    sw.Restart();
    _box.Update();   // runs WM_PAINT now, including the code overlay
    Add("paint", sw.Elapsed.TotalMilliseconds);

    sw.Restart();
    Application.DoEvents();
    Add("message pump (timers)", sw.Elapsed.TotalMilliseconds);
  }

  private void Once(string op, Action action)
  {
    var sw = Stopwatch.StartNew();
    action();
    _box.Update();
    Application.DoEvents();
    _once.Add((op, sw.Elapsed.TotalMilliseconds));
  }

  private void Add(string op, double ms)
  {
    Bucket(_all, op).Add(ms);
    if (_turnIndex < 50) Bucket(_early, op).Add(ms);
    if (_turnIndex >= _o.Tasks - 50) Bucket(_late, op).Add(ms);
  }

  private static List<double> Bucket(Dictionary<string, List<double>> d, string op) =>
    d.TryGetValue(op, out var list) ? list : d[op] = new List<double>();

  // ---- Report ------------------------------------------------------------------

  private void Report(TimeSpan total, long gdiBefore, long gdiAfterRun, long gdiEnd, long userBefore, long userAfterRun)
  {
    var s = new StringBuilder();
    s.AppendLine($"# PaletteBench: {_o.Label}");
    s.AppendLine();
    s.AppendLine($"{_o.Tasks} tasks, {_o.Delta}-character deltas, {_o.Width}x{_o.Height}, overlay {(_o.Overlay ? "on" : "off")}, DetectUrls {(_o.DetectUrls ? "on" : "off")}, focus in {(_o.FocusLog ? "the conversation" : "the message box")}. " +
                 $"Turn insert: {(_o.PerRun ? "per run" : "one RTF fragment")}. Log: {_box.TextLength:N0} characters. Whole run: {total.TotalSeconds:0.0} s.");
    s.AppendLine();
    s.AppendLine($"GDI handles: {gdiBefore} before, {gdiAfterRun} after the run, {gdiEnd} at the end. USER handles: {userBefore} before, {userAfterRun} after.");
    s.AppendLine();
    s.AppendLine("Per call, in ms. Early = tasks 1 to 50, late = the last 50 tasks.");
    s.AppendLine();
    s.AppendLine("| Operation | Calls | Total s | Early p50 | Early p95 | Late p50 | Late p95 | Late max |");
    s.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|");
    foreach (var (op, all) in _all.OrderByDescending(kv => kv.Value.Sum()))
    {
      var e = _early.GetValueOrDefault(op) ?? new();
      var l = _late.GetValueOrDefault(op) ?? new();
      s.AppendLine($"| {op} | {all.Count:N0} | {all.Sum() / 1000:0.00} | {P(e, 50)} | {P(e, 95)} | {P(l, 50)} | {P(l, 95)} | {(l.Count > 0 ? l.Max().ToString("0.0", CultureInfo.InvariantCulture) : "-")} |");
    }
    s.AppendLine();
    s.AppendLine("Whole-log operations at the end:");
    s.AppendLine();
    s.AppendLine("| Operation | ms |");
    s.AppendLine("|---|---:|");
    foreach (var (op, ms) in _once) s.AppendLine($"| {op} | {ms:0.0} |");
    if (_probe.Count > 0) { s.AppendLine(); s.AppendLine("Probe (note deltas):"); foreach (var p in _probe) s.AppendLine("    " + p); }
    File.WriteAllText(_o.Out, s.ToString());
  }

  private static string P(List<double> values, int pct)
  {
    if (values.Count == 0) return "-";
    var sorted = values.OrderBy(v => v).ToList();
    var v = sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(pct / 100.0 * sorted.Count) - 1)];
    return v.ToString(v < 10 ? "0.00" : "0.0", CultureInfo.InvariantCulture);
  }

  [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint flags);
  [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
  private const uint PW_RENDERFULLCONTENT = 2;
  [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
  private const int WM_SETREDRAW = 0x000B;
  private const int EM_SETEVENTMASK = 0x0400 + 69;
  private static long Handles(uint flags) => GetGuiResources(Process.GetCurrentProcess().Handle, flags);

  // ---- Synthetic content -----------------------------------------------------------

  private static IEnumerable<string> Chunks(string text, int size)
  {
    for (int i = 0; i < text.Length; i += size) yield return text.Substring(i, Math.Min(size, text.Length - i));
  }

  private static string Prompt(int n) => (n % 3) switch
  {
    0 => $"Task {n + 1}: label every profile view with the station and elevation of each PVI.",
    1 => $"Task {n + 1}: how much fill does the corridor need between 10+00 and 25+00?",
    _ => $"Task {n + 1}: rename the alignments to match the sheet set and check the labels.",
  };

  private static string Recap(int n) => $$"""
    ## Done: task {{n + 1}}

    I labelled **14 profile views** on the `C-PROF` layer. Each label shows the station and elevation, using the
    `PVI Station and Elevation` style. Two views were skipped:

    - `PV-07` has no profile on it yet.
    - `PV-12` is in a locked viewport, see [the help page](https://help.autodesk.com/view/CIV3D/2027/ENU/).

    | View | Profile | PVIs | Labels |
    |---|---|---:|---:|
    | PV-01 | EG-Main | 6 | 6 |
    | PV-02 | FG-Main | 9 | 9 |
    | PV-03 | FG-Ramp A | 4 | 4 |
    | PV-04 | FG-Ramp B | 5 | 5 |

    The code that added them:

    ```csharp
    foreach (ObjectId id in CivilDoc.GetProfileViewIds())
    {
        var view = (ProfileView)Transaction.GetObject(id, OpenMode.ForRead);
        added += LabelPvis(view, "PVI Station and Elevation");
    }
    ```

    Total: **{{40 + n % 7}} labels**. Run `/undo` to take them out.
    """;

  private const string SampleCode = """
    var result = new List<object>();
    foreach (ObjectId id in CivilDoc.GetAlignmentIds())
    {
        var a = (Alignment)Transaction.GetObject(id, OpenMode.ForRead);
        result.Add(new { a.Name, a.Length, a.StartingStation, a.EndingStation });
    }
    return result;
    """;

  private static readonly string SampleResult =
    "[" + string.Join(",", Enumerable.Range(1, 8).Select(i =>
      $"{{\"name\":\"Alignment {i}\",\"length\":{1234.5 + i * 17.25},\"startingStation\":0,\"endingStation\":{1234.5 + i * 17.25}}}")) + "]";
}

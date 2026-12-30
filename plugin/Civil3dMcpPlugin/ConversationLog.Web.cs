using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// A page that draws the conversation (the WebView2 host, <c>WebConversationView</c>). The log
/// posts it small JSON messages and gets clicks, hovers and menu requests back. An interface so
/// the log, the bench and the tests don't need the WebView2 assemblies.
/// </summary>
internal interface IConversationPage
{
  /// <summary>The control that shows the page.</summary>
  Control Control { get; }

  /// <summary>Send one message (JSON) to the page; queued until the page is ready.</summary>
  void Post(string json);

  /// <summary>A message (JSON) from the page, on the UI thread.</summary>
  event Action<string>? Received;
}

/// <summary>
/// The conversation drawn in a page instead of the RichTextBox (docs/features/faster-palette-ui.md,
/// phase 2). The model, events and feature API are the same; only drawing differs. Each turn is
/// one HTML fragment, sent whole when its structure changes; while Claude writes, only the recap
/// is sent again, at most every 40 ms. Clicks come back as "click" messages naming what was hit.
/// </summary>
internal sealed partial class ConversationLog
{
  private IConversationPage? _page;

  /// <summary>Draw the conversation in <paramref name="page"/>.</summary>
  public ConversationLog(IConversationPage page)
  {
    _page = page;
    _recapTimer.Interval = 40;
    _recapTimer.Tick += (_, _) => OnRecapTimer();
    page.Received += OnPageMessage;
    page.Control.Disposed += (_, _) => { _resizeTimer.Dispose(); _recapTimer.Dispose(); };
  }

  /// <summary>True while the conversation is drawn in a page.</summary>
  public bool IsPage => _page != null;

  /// <summary>
  /// The page couldn't start: draw everything in <paramref name="box"/> from now on. Turns are
  /// re-drawn there; lines that weren't part of a turn (notes before the first task) are not.
  /// </summary>
  public void FallBackTo(RichTextBox box)
  {
    if (_page == null) return;
    _page.Received -= OnPageMessage;
    _page = null;
    _recapTimer.Interval = 120;
    AttachBox(box);
    foreach (var turn in _turns)
    {
      turn.Start = _box.TextLength;
      turn.Length = 0;
      Render(turn);
    }
  }

  /// <summary>The user right-clicked the page: where (client coordinates of <see cref="View"/>) and the selected text.</summary>
  public event Action<Point, string>? MenuRequested;

  /// <summary>A click in the page did something (opened a group, ran a link); not raised for plain text.</summary>
  public event Action? PageClicked;

  /// <summary>Files were dropped on the page: their full paths.</summary>
  public event Action<string[]>? FilesDropped;

  // ---- To the page ---------------------------------------------------------------

  private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

  private void PagePost(object message) => _page?.Post(JsonSerializer.Serialize(message, Json));

  private void PageTurn(Turn turn, bool keepView) =>
    PagePost(new { t = "turn", n = turn.Number, live = turn.Live, keep = keepView, html = TurnHtml(turn) });

  private void PageRecap(Turn turn)
  {
    turn.TextShown = turn.Text.ToString().Trim();
    PagePost(new { t = "recap", n = turn.Number, html = MarkdownRenderer.RenderHtml(turn.TextShown) });
  }

  private void PageLine(string text, Color color) =>
    PagePost(new { t = "line", cls = RoleClass(color), html = Lines(text.TrimEnd('\n')) });

  private void PageTheme(PaletteTheme theme)
  {
    PagePost(new { t = "theme", css = ThemeCss(theme) });
    foreach (var turn in _turns) Render(turn, keepView: true);   // footer colors map to classes by the current theme
  }

  /// <summary>The page's colors and fonts, as CSS custom properties (also inlined in the page when it loads).</summary>
  internal static string ThemeCss(PaletteTheme t)
  {
    static string C(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    var font = Fonts.Resolve(t.FontFamily);
    var code = Fonts.Resolve(t.CodeFontFamily, "Consolas");
    return $":root{{--bg:{C(t.Background)};--text:{C(t.Text)};--muted:{C(t.TextMuted)};--detail:{C(t.TextDetail)};" +
           $"--user:{C(t.User)};--link:{C(t.Link)};--info:{C(t.Info)};--error:{C(t.Error)};--warning:{C(t.Warning)};" +
           $"--code:{C(t.Code)};--accent:{C(t.Accent)};--accent-hover:{C(t.AccentHover)};--accent-text:{C(t.AccentText)};" +
           $"--button:{C(t.Button)};--button-hover:{C(t.ButtonHover)};--button-border:{C(t.ButtonBorder)};" +
           $"--selection:{C(t.Selection)};--selection-text:{C(t.SelectionText)};--spinner:{C(t.Spinner)};" +
           $"--sx-keyword:{C(t.SyntaxKeyword)};--sx-string:{C(t.SyntaxString)};--sx-comment:{C(t.SyntaxComment)};" +
           $"--sx-number:{C(t.SyntaxNumber)};--sx-type:{C(t.SyntaxType)};" +
           $"--font:\"{font}\",\"Segoe UI\",sans-serif;--size:{t.FontSize}pt;" +
           $"--code-font:\"{code}\",Consolas,monospace;--code-size:{t.CodeFontSize}pt;" +
           $"color-scheme:{(t.Background.GetBrightness() < 0.5f ? "dark" : "light")}}}";
  }

  /// <summary>A text color as the page's class for it (the colors are the theme's roles).</summary>
  private static string RoleClass(Color color)
  {
    int argb = color.ToArgb();
    if (argb == ErrorColor.ToArgb()) return "error";
    if (argb == InfoColor.ToArgb()) return "info";
    if (argb == DetailColor.ToArgb()) return "detail";
    if (argb == WorkColor.ToArgb()) return "muted";
    return "text";
  }

  private static string Enc(string text) => MarkdownRenderer.Encode(text);

  private static string Lines(string text) => Enc(text).Replace("\n", "<br>");

  private static string NoticeHtml(string text) => "<span class=\"mark\">!</span>" + Lines(text);

  /// <summary>One turn as HTML. Things that can be clicked carry data-act: g:&lt;group&gt;, s:&lt;step order&gt;, a:&lt;action&gt;.</summary>
  internal string TurnHtml(Turn turn)
  {
    // The whole turn hangs on a rail (the page draws it): the prompt is its first station, each work
    // line a station after it, the recap runs beside it, and the first footer line is the end station
    var html = new StringBuilder("<div class=\"rail\">");
    if (turn.Prompt.Length > 0)
      html.Append("<div class=\"prompt\"><span class=\"ptext\">").Append(Enc(turn.Prompt)).Append("</span></div>");

    // Work lines in the order they first happened, with progress notes last, just above the recap
    foreach (var group in turn.Groups.OrderBy(g => g.Key == NotesKey ? 1 : 0))
    {
      int index = turn.Groups.IndexOf(group);
      bool thinking = group.Key == ThinkingKey;
      bool running = thinking ? turn.ThinkingClock.IsRunning : turn.Live && group.Steps.OfType<ToolStep>().Any(s => s.Pending);
      var cls = "group" + (group.Expanded ? " open" : "") + (group.CanExpand ? " can" : "") + (running ? " running" : "");
      html.Append($"<div class=\"{cls}\">");
      html.Append(group.CanExpand ? $"<div class=\"gh\" data-act=\"g:{index}\">" : "<div class=\"gh\">");
      html.Append(Enc(HeaderText(turn, group).TrimStart('▸', '▾', ' '))).Append("</div>");
      if (group.Expanded)
      {
        html.Append("<div class=\"steps\">");
        foreach (var step in group.Steps)
        {
          if (step is ToolStep tool)
          {
            bool bad = tool.Approved == false || tool.IsError;
            var status = StepStatus(tool, turn.Live);
            html.Append($"<div class=\"step tool{(bad ? " bad" : "")}{(tool.Pending && turn.Live ? " running" : "")}\" data-act=\"s:{tool.Order}\" title=\"Open in the step viewer\">")
                .Append("<span class=\"stext\">").Append(Enc(tool.Text)).Append("</span>");
            if (status.Length > 0) html.Append("<span class=\"status\">").Append(Enc(status)).Append("</span>");
            html.Append("<span class=\"open\">code</span></div>");
          }
          else if (thinking)
            html.Append("<div class=\"step thought\">").Append(Lines(step.Text)).Append("</div>");
          else
            html.Append("<div class=\"step note\">").Append(MarkdownRenderer.RenderHtml(step.Text)).Append("</div>");
        }
        html.Append("</div>");
      }
      html.Append("</div>");
    }

    foreach (var error in turn.Errors) html.Append("<div class=\"error\">").Append(Lines(error)).Append("</div>");

    turn.TextShown = turn.Text.ToString().Trim();
    html.Append("<div class=\"recap\">").Append(MarkdownRenderer.RenderHtml(turn.TextShown)).Append("</div>");

    if (!turn.Live)
    {
      // The first footer line ("done in 31.0s") is the rail's end station; a live turn's rail stays open
      for (int i = 0; i < turn.Footer.Count; i++)
      {
        var (text, color) = turn.Footer[i];
        bool notice = text.StartsWith(NoticePrefix, StringComparison.Ordinal);
        html.Append($"<div class=\"foot {(notice ? "notice" : RoleClass(color))}{(i == 0 ? " end" : "")}\">")
            .Append(notice ? NoticeHtml(text[NoticePrefix.Length..]) : Lines(text)).Append("</div>");
      }
      if (turn.Actions.Count > 0)
      {
        html.Append("<div class=\"actions\">");
        for (int i = 0; i < turn.Actions.Count; i++)
        {
          var action = turn.Actions[i];
          var cls = (action.Button ? "act btn" : "act") + (action.Enabled ? "" : " off");
          html.Append(action.Enabled ? $"<span class=\"{cls}\" data-act=\"a:{i}\">" : $"<span class=\"{cls}\">")
              .Append(Enc(action.Text)).Append("</span>");
        }
        html.Append("</div>");
      }
    }
    return html.Append("</div>").ToString();
  }

  // ---- From the page ---------------------------------------------------------------

  private void OnPageMessage(string json)
  {
    try
    {
      using var doc = JsonDocument.Parse(json);
      var m = doc.RootElement;
      switch (m.GetProperty("t").GetString())
      {
        case "click":
          if (OnPageClick(m.GetProperty("n").GetInt32(), m.GetProperty("act").GetString() ?? "")) PageClicked?.Invoke();
          break;
        case "link":
          var url = m.GetProperty("url").GetString() ?? "";
          if (IsWebLink(url)) { OpenLink(url); PageClicked?.Invoke(); }
          break;
        case "copy":
          var text = m.GetProperty("text").GetString() ?? "";
          if (text.Length > 0) Clipboard.SetText(text);
          break;
        case "menu":
          MenuRequested?.Invoke(new Point(m.GetProperty("x").GetInt32(), m.GetProperty("y").GetInt32()), m.GetProperty("sel").GetString() ?? "");
          break;
        case "drop":
          var paths = m.GetProperty("paths").EnumerateArray().Select(p => p.GetString() ?? "").Where(p => p.Length > 0).ToArray();
          if (paths.Length > 0) FilesDropped?.Invoke(paths);
          break;
        case "hover":
          int n = m.GetProperty("n").GetInt32();
          var turn = _turns.FirstOrDefault(t => t.Number == n);
          if (turn == null) { PromptHover?.Invoke(null); break; }
          var line = new Rectangle(m.GetProperty("x").GetInt32(), m.GetProperty("y").GetInt32(),
            Math.Max(1, m.GetProperty("w").GetInt32()), Math.Max(1, m.GetProperty("h").GetInt32()));
          PromptHover?.Invoke((turn, m.GetProperty("i").GetInt32(), line));
          break;
      }
    }
    catch (Exception ex)
    {
      PluginLogWrite("Conversation page: bad message: " + ex.Message);
    }
  }

  /// <summary>A click on something with data-act in turn <paramref name="number"/>. False if it no longer exists.</summary>
  private bool OnPageClick(int number, string act)
  {
    var turn = _turns.FirstOrDefault(t => t.Number == number);
    if (turn == null || act.Length < 3 || act[1] != ':' || !int.TryParse(act[2..], out int index)) return false;
    switch (act[0])
    {
      case 'g' when index >= 0 && index < turn.Groups.Count && turn.Groups[index].CanExpand:
        turn.Groups[index].Expanded = !turn.Groups[index].Expanded;
        Render(turn, keepView: true);
        return true;
      case 's' when turn.ToolSteps.FirstOrDefault(s => s.Order == index) is { } step:
        StepClicked?.Invoke(turn, step);
        return true;
      case 'a' when index >= 0 && index < turn.Actions.Count && turn.Actions[index].Enabled:
        turn.Actions[index].Run(turn);
        return true;
      default:
        return false;
    }
  }
}

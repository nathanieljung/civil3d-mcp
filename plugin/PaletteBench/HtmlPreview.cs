using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Civil3DMcpPlugin;

namespace PaletteBench;

/// <summary>
/// --html: plays a few tasks through the WebView2 view's half of ConversationLog (with a stand-in
/// page that keeps the messages), then writes ConversationPage.html with those messages replayed,
/// so the new view's look can be checked in a browser or a headless screenshot without Civil 3D.
/// </summary>
internal sealed partial class Bench
{
  private readonly RecordingPage _page = new();

  private void RunHtml()
  {
    try
    {
      _log.AppendInfo("Ask Claude about the active drawing. Type below. Changes to the drawing need your approval.");
      for (_turnIndex = 0; _turnIndex < _o.Tasks; _turnIndex++)
      {
        PlayTask(_turnIndex);
        var turn = _log.Turns[^1];
        _log.AddFooter(turn, "done in 31.0s · 12.4k tokens");
        _log.AddAction(turn, "Undo turn", _ => { });
        _log.AddAction(turn, "Save as command", _ => { });
      }
      // The last turn with its work lines open, and a plan turn with its buttons
      foreach (var group in _log.Turns[^1].Groups) group.Expanded = true;
      _log.Refresh(_log.Turns[^1]);
      _log.BeginTurn("Make the pond 2 ft deeper and update the outlet structure.");
      _log.AppendTextDelta("Here's the plan:\n\n1. Lower the pond bottom feature line by **2.0 ft**.\n2. Rebuild `POND-1` grading.\n3. Set the outlet invert to `EL 812.50`.");
      _log.AppendToolCall("mcp__civil3d__civil3d_propose_plan", "→ civil3d_propose_plan: Deepen the pond", "toolu_plan", new JsonObject());
      _log.EndTurn();
      var plan = _log.Turns[^1];
      _log.AddAction(plan, "Go", _ => { }, button: true);
      _log.AddAction(plan, "Adjust plan", _ => { }, button: true);
      _log.BeginTurn("Now label the profile views.");
      _log.BeginThinking();
      _log.AppendToolCall("mcp__civil3d__civil3d_query", "→ civil3d_query: List profile views", "toolu_live", new JsonObject { ["code"] = "return 1;" });
      for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }

      var template = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ConversationPage.html"));
      var shim = "<script>window.__h=[];window.chrome={webview:{postMessage(){},addEventListener(t,f){window.__h.push(f);}}};</script>";
      var replay = "<script>for(const m of " + JsonSerializer.Serialize(_page.Messages.Select(j => JsonNode.Parse(j))) +
                   ")for(const f of window.__h)f({data:m});</script>";
      var html = template.Replace("/*THEME*/", ConversationLog.ThemeCss(Theme.Current))
        .Replace("<main id=\"log\"></main>", "<main id=\"log\"></main>" + shim)
        .Replace("</body>", replay + "\n</body>");
      File.WriteAllText(_o.Html!, html, Encoding.UTF8);
    }
    catch (Exception ex)
    {
      File.WriteAllText(_o.Html!, "<pre>Preview failed:\n\n" + System.Net.WebUtility.HtmlEncode(ex.ToString()) + "</pre>");
      ExitCode = 1;
    }
    Form.Close();
  }

  /// <summary>Stands in for the WebView2 page: keeps every message in order.</summary>
  private sealed class RecordingPage : IConversationPage
  {
    public readonly List<string> Messages = new();
    public Control Control { get; } = new Panel();
    public void Post(string json) => Messages.Add(json);
    public event Action<string>? Received { add { } remove { } }
  }
}

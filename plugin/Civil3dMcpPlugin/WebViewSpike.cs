using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using Autodesk.AutoCAD.Runtime;
using Exception = System.Exception;
using Autodesk.AutoCAD.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: CommandClass(typeof(Civil3DMcpPlugin.WebViewSpikeCommands))]

namespace Civil3DMcpPlugin;

/// <summary>
/// Phase 1 of docs/features/faster-palette-ui.md: can a WebView2 live in an AutoCAD palette?
/// CLAUDEWEBTEST opens a separate palette with a WebView2 page (a mock conversation in the
/// palette's theme), a message box under it like the real palette's, and a diagnostics line.
/// Spike code: it changes nothing else and is removed or replaced once the question is settled.
/// </summary>
public sealed class WebViewSpikeCommands
{
  [CommandMethod("CLAUDEWEBTEST")]
  public void Open() => WebViewSpike.Show();
}

internal static class WebViewSpike
{
  private static readonly Guid PaletteId = new("b8f1f6e2-5c0e-4f63-9d5e-1f3a7c2e9a41");
  private static PaletteSet? _set;

  public static void Show()
  {
    if (_set == null)
    {
      _set = new PaletteSet("Claude WebView2 test", PaletteId)
      {
        Style = PaletteSetStyles.ShowCloseButton | PaletteSetStyles.ShowAutoHideButton | PaletteSetStyles.ShowPropertiesMenu,
        MinimumSize = new Size(320, 300),
        KeepFocus = true,
      };
      _set.Add("WebView2", new WebViewSpikeControl());
    }
    _set.Visible = true;
  }
}

internal sealed class WebViewSpikeControl : UserControl
{
  private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
  private readonly TextBox _input = new() { Dock = DockStyle.Bottom, Multiline = true, Height = 56 };
  private readonly Label _status = new() { Dock = DockStyle.Top, AutoSize = false, Height = 64, Padding = new Padding(4) };
  private readonly FlowLayoutPanel _buttons = new() { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
  private readonly Stopwatch _clock = new();
  private readonly List<string> _notes = new();

  public WebViewSpikeControl()
  {
    var t = Theme.Current;
    BackColor = t.Background;
    ForeColor = t.Text;
    _status.BackColor = t.Background;
    _status.ForeColor = t.TextMuted;
    _input.BackColor = t.Field;
    _input.ForeColor = t.Text;

    // The palette's own themed buttons: plain Buttons took the theme's light text on Windows' light gray
    PaletteButton Button(string text, Action click, bool primary = false)
    {
      var b = new PaletteButton { Text = text, Primary = primary, AutoSize = true, Padding = new Padding(8, 3, 8, 3), Margin = new Padding(4, 4, 0, 4) };
      b.Click += (_, _) => click();
      return b;
    }
    _buttons.BackColor = t.Background;
    _buttons.Controls.AddRange(new Control[]
    {
      Button("Send", SendInput, primary: true),
      Button("Stream 3,000 deltas", () => Stream(3000)),
      Button("Copy diagnostics", () => Clipboard.SetText(string.Join(Environment.NewLine, _notes))),
    });

    _input.KeyDown += (_, e) =>
    {
      if (e.KeyCode == Keys.Enter && !e.Shift) { e.SuppressKeyPress = true; SendInput(); }
    };

    Controls.Add(_web);
    Controls.Add(_status);
    Controls.Add(_buttons);
    Controls.Add(_input);
    Load += async (_, _) => await StartAsync();
  }

  private void Note(string text)
  {
    _notes.Add(text);
    PluginLog.Write("WebView2 test: " + text);
    _status.Text = string.Join("  ·  ", _notes.TakeLast(4));
  }

  private async Task StartAsync()
  {
    try
    {
      _clock.Restart();
      var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Civil3dMcp", "webview2");
      Directory.CreateDirectory(folder);
      string runtime;
      try { runtime = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
      catch (Exception ex) { Note("No WebView2 runtime: " + ex.Message); return; }

      var env = await CoreWebView2Environment.CreateAsync(null, folder);
      long envMs = _clock.ElapsedMilliseconds;
      await _web.EnsureCoreWebView2Async(env);
      long readyMs = _clock.ElapsedMilliseconds;

      var core = _web.CoreWebView2;
      core.Settings.AreDevToolsEnabled = true;
      core.Settings.IsStatusBarEnabled = false;
      core.Settings.AreDefaultContextMenusEnabled = true;
      core.WebMessageReceived += (_, e) => OnPageMessage(e.WebMessageAsJson);
      core.NavigationCompleted += (_, _) => Note($"page shown {_clock.ElapsedMilliseconds} ms");
      core.NavigateToString(Page());

      var asm = typeof(CoreWebView2).Assembly;
      Note($"runtime {runtime}");
      Note($"environment {envMs} ms, control ready {readyMs} ms");
      Note($"WebView2.Core {asm.GetName().Version} from {asm.Location}");
      var winforms = typeof(WebView2).Assembly;
      Note($"WebView2.WinForms {winforms.GetName().Version} from {winforms.Location}");
      Note($"DPI {DeviceDpi}, user data {folder}");
    }
    catch (Exception ex)
    {
      Note("Failed: " + ex.GetType().Name + ": " + ex.Message);
    }
  }

  private void SendInput()
  {
    var text = _input.Text.Trim();
    if (text.Length == 0 || _web.CoreWebView2 == null) return;
    _input.Clear();
    Post(new { kind = "prompt", text });
    Post(new { kind = "reply", text = "You typed **" + text.Length + " characters**. The reply streams in below this line." });
  }

  /// <summary>C# to the page, the way a real conversation view would get its updates.</summary>
  private void Post(object message) => _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message));

  private void Stream(int count)
  {
    if (_web.CoreWebView2 == null) return;
    Post(new { kind = "prompt", text = $"Stream {count:N0} deltas" });
    Post(new { kind = "streamStart" });
    var words = "Labelled the profile views on the `C-PROF` layer and checked each band set against the sheet. ".Split(' ');
    var sw = Stopwatch.StartNew();
    for (int i = 0; i < count; i++) Post(new { kind = "delta", text = words[i % words.Length] + " " });
    long postMs = sw.ElapsedMilliseconds;
    Post(new { kind = "streamEnd", postMs, sent = Stopwatch.GetTimestamp() });
    Note($"posted {count} deltas in {postMs} ms");
  }

  private void OnPageMessage(string json)
  {
    try
    {
      using var doc = JsonDocument.Parse(json);
      var root = doc.RootElement;
      switch (root.GetProperty("kind").GetString())
      {
        case "streamDone":
          Note($"page drew the stream {root.GetProperty("drawMs").GetDouble():0} ms after the last post");
          break;
        case "clicked":
          Note("clicked: " + root.GetProperty("what").GetString());
          // The real palette sends the cursor back to the message box after a click on a line
          _input.Focus();
          break;
      }
    }
    catch (Exception ex)
    {
      Note("Bad page message: " + ex.Message);
    }
  }

  private static string Css(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

  private string Page()
  {
    var t = Theme.Current;
    var code = Fonts.Resolve(t.CodeFontFamily, "Consolas");
    var font = Fonts.Resolve(t.FontFamily);
    return $$"""
      <!doctype html>
      <html><head><meta charset="utf-8">
      <style>
        :root {
          --bg: {{Css(t.Background)}}; --text: {{Css(t.Text)}}; --muted: {{Css(t.TextMuted)}}; --detail: {{Css(t.TextDetail)}};
          --user: {{Css(t.User)}}; --link: {{Css(t.Link)}}; --code: {{Css(t.Code)}}; --accent: {{Css(t.Accent)}};
          --border: color-mix(in srgb, var(--text) 30%, var(--code));
        }
        html, body { margin: 0; background: var(--bg); color: var(--text);
          font: {{t.FontSize}}pt "{{font}}", "Segoe UI", sans-serif; line-height: 1.45; }
        main { padding: 8px 12px 24px; }
        .turn { margin-bottom: 18px; }
        .prompt { color: var(--user); font-weight: 600; margin: 0 0 6px; }
        details { margin: 2px 0; }
        summary { color: var(--muted); font-style: italic; cursor: pointer; list-style: none; border-radius: 4px; padding: 1px 4px; }
        summary::before { content: "▸ "; display: inline-block; transition: transform .15s; }
        details[open] > summary::before { transform: rotate(90deg); }
        summary:hover { background: color-mix(in srgb, var(--text) 8%, transparent); }
        .step { color: var(--detail); margin-left: 18px; padding: 1px 4px; border-radius: 4px; }
        .step a { color: var(--link); margin-left: 6px; }
        .step:hover { background: color-mix(in srgb, var(--text) 6%, transparent); }
        code { font: {{t.CodeFontSize}}pt "{{code}}", Consolas, monospace; background: var(--code);
          border: 1px solid var(--border); border-radius: 4px; padding: 0 4px; }
        pre { background: var(--code); border: 1px solid var(--border); border-radius: 6px; padding: 8px 10px;
          overflow-x: auto; white-space: pre-wrap; }
        pre code { border: 0; padding: 0; background: none; }
        table { border-collapse: collapse; margin: 6px 0; font-size: 95%; }
        th, td { border-bottom: 1px solid var(--border); padding: 3px 10px 3px 0; text-align: left; }
        td.n, th.n { text-align: right; }
        .footer { color: var(--detail); font-style: italic; font-size: 90%; }
        .spinner { display: inline-block; width: 8px; height: 8px; border-radius: 50%; background: var(--accent);
          animation: pulse 1s ease-in-out infinite; margin-right: 6px; }
        @keyframes pulse { 50% { opacity: .25; } }
      </style></head>
      <body><main id="log">
        <div class="turn">
          <p class="prompt">You: label every profile view with the station and elevation of each PVI.</p>
          <details><summary>∴ Thought for 4s</summary><div class="step">Looking at the alignments and the corridor regions first.</div></details>
          <details><summary>Read the drawing (3)</summary>
            <div class="step" data-what="step 1">• List profile views (0.4s)<a href="#">‹code›</a></div>
            <div class="step" data-what="step 2">• Find PVIs per profile (1.1s)<a href="#">‹code›</a></div>
            <div class="step" data-what="step 3">• Check label styles (0.2s)<a href="#">‹code›</a></div>
          </details>
          <details><summary>Changed the drawing (1)</summary>
            <div class="step" data-what="step 4">• Add PVI labels (approved, 2.3s)<a href="#">‹code›</a></div>
          </details>
          <h3>Done</h3>
          <p>I labelled <b>14 profile views</b> on the <code>C-PROF</code> layer, using the <code>PVI Station and Elevation</code> style.</p>
          <table><tr><th>View</th><th>Profile</th><th class="n">PVIs</th></tr>
            <tr><td>PV-01</td><td>EG-Main</td><td class="n">6</td></tr>
            <tr><td>PV-02</td><td>FG-Main</td><td class="n">9</td></tr>
            <tr><td>PV-03</td><td>FG-Ramp A</td><td class="n">4</td></tr></table>
          <pre><code>foreach (ObjectId id in CivilDoc.GetProfileViewIds())
      {
          var view = (ProfileView)Transaction.GetObject(id, OpenMode.ForRead);
          added += LabelPvis(view, "PVI Station and Elevation");
      }</code></pre>
          <p class="footer">done in 31.0s · <a href="#" style="color:var(--link)">Undo turn</a></p>
        </div>
      </main>
      <script>
        const log = document.getElementById('log');
        let live = null, sentAt = 0;
        const esc = s => s.replace(/[&<>]/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;'}[c]));
        const md = s => esc(s).replace(/\*\*(.+?)\*\*/g, '<b>$1</b>').replace(/`(.+?)`/g, '<code>$1</code>');
        function turn(text) {
          const d = document.createElement('div'); d.className = 'turn';
          d.innerHTML = '<p class="prompt">You: ' + esc(text) + '</p>';
          log.appendChild(d); return d;
        }
        let current = null;
        window.chrome.webview.addEventListener('message', e => {
          const m = e.data;
          if (m.kind === 'prompt') { current = turn(m.text); window.scrollTo(0, document.body.scrollHeight); }
          else if (m.kind === 'reply') { const p = document.createElement('p'); p.innerHTML = md(m.text); current.appendChild(p); }
          else if (m.kind === 'streamStart') { live = document.createElement('p'); live.innerHTML = '<span class="spinner"></span>'; current.appendChild(live); live.text = ''; }
          else if (m.kind === 'delta') { live.text += m.text; }
          else if (m.kind === 'streamEnd') {
            // Draw what arrived, then report when the browser has painted it
            const t0 = performance.now();
            live.innerHTML = md(live.text);
            window.scrollTo(0, document.body.scrollHeight);
            requestAnimationFrame(() => requestAnimationFrame(() =>
              window.chrome.webview.postMessage({ kind: 'streamDone', drawMs: performance.now() - t0 })));
          }
          if (live && m.kind === 'delta' && live.text.length % 400 < 12) { live.innerHTML = md(live.text) + '<span class="spinner"></span>'; window.scrollTo(0, document.body.scrollHeight); }
        });
        document.addEventListener('click', e => {
          const step = e.target.closest('.step');
          if (step && step.dataset.what) { e.preventDefault(); window.chrome.webview.postMessage({ kind: 'clicked', what: step.dataset.what }); }
        });
      </script>
      </body></html>
      """;
  }
}

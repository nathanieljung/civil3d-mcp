using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Civil3DMcpPlugin;

/// <summary>
/// Hosts the conversation page (ConversationPage.html) in a WebView2 for <see cref="ConversationLog"/>
/// (docs/features/faster-palette-ui.md, phase 2). Messages posted before the page is ready are
/// queued. If WebView2 can't start, <see cref="Failed"/> is raised and the palette falls back to
/// the RichTextBox view.
///
/// The WebView2 assemblies in the process are whichever an add-in loaded first (ProjectWise loads
/// 1.0.3296.44 before this plugin), so only API present in the package this is built against is used.
/// </summary>
internal sealed class WebConversationView : UserControl, IConversationPage
{
  /// <summary>The package version this is built against (the csproj's WebView2Version): older loaded assemblies may lack API.</summary>
#if ACSM_CLOUD
  private static readonly Version Minimum = new(1, 0, 2478, 35);
#else
  private static readonly Version Minimum = new(1, 0, 2045, 28);
#endif

  private readonly WebView2 _web;
  private readonly List<string> _queue = new();
  private readonly Stopwatch _clock = Stopwatch.StartNew();
  private bool _ready;
  private bool _failed;

  public Control Control => this;

  public event Action<string>? Received;

  /// <summary>WebView2 couldn't start (UI thread): the reason, for the plugin log and the palette.</summary>
  public event Action<string>? Failed;

  /// <summary>
  /// A new view, or null with the reason when WebView2 can't be used here (no runtime, or older
  /// assemblies already loaded). Kept out of line so a missing WebView2 assembly fails here,
  /// inside the try, and not when the caller is compiled.
  /// </summary>
  [MethodImpl(MethodImplOptions.NoInlining)]
  public static WebConversationView? TryCreate(Action<string> onFailed, out string? reason)
  {
    try
    {
      var loaded = typeof(CoreWebView2).Assembly.GetName().Version;
      if (loaded != null && loaded < Minimum)
      {
        reason = $"WebView2 {loaded} is loaded (needs {Minimum} or later)";
        return null;
      }
      CoreWebView2Environment.GetAvailableBrowserVersionString();   // throws when no runtime is installed
      reason = null;
      var view = new WebConversationView();
      view.Failed += onFailed;
      return view;
    }
    catch (Exception ex)
    {
      reason = ex.GetType().Name + ": " + ex.Message;
      return null;
    }
  }

  private WebConversationView()
  {
    // Fill the palette's conversation area (a UserControl starts at 150 x 150)
    Dock = DockStyle.Fill;
    BackColor = Theme.Current.Background;
    _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Current.Background, AllowExternalDrop = true };   // files dropped on the page are attached (the page sends them, see OnDrop)
    Controls.Add(_web);
    HandleCreated += async (_, _) => await StartAsync();
  }

  private async Task StartAsync()
  {
    if (_web.CoreWebView2 != null || _failed) return;
    try
    {
      var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Civil3dMcp", "webview2");
      Directory.CreateDirectory(folder);
      var env = await CoreWebView2Environment.CreateAsync(null, folder);
      await _web.EnsureCoreWebView2Async(env);
      var core = _web.CoreWebView2 ?? throw new InvalidOperationException("WebView2 started without a browser core.");
      var settings = core.Settings;
      settings.AreDefaultContextMenusEnabled = false;   // the page asks for the palette's menu
      settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("CIVIL3D_MCP_WEBVIEW_DEVTOOLS") == "1";
      settings.AreBrowserAcceleratorKeysEnabled = false;   // F5, Ctrl+P, Ctrl+F...; editing keys (Ctrl+C) still work
      settings.IsStatusBarEnabled = false;
      settings.IsWebMessageEnabled = true;
      settings.AreHostObjectsAllowed = false;
      settings.IsGeneralAutofillEnabled = false;
      settings.IsPasswordAutosaveEnabled = false;
      core.WebMessageReceived += (_, e) =>
      {
        // A drop on the page sends the File objects along; WebView2 hands them over with their paths, which
        // go on as a "drop" message like any other from the page (docs/features/file-uploads.md)
        var files = e.AdditionalObjects?.OfType<CoreWebView2File>().Select(f => f.Path).ToArray();
        if (files is { Length: > 0 })
        {
          Received?.Invoke(new System.Text.Json.Nodes.JsonObject
          {
            ["t"] = "drop",
            ["paths"] = new System.Text.Json.Nodes.JsonArray(files.Select(p => (System.Text.Json.Nodes.JsonNode?)p).ToArray()),
          }.ToJsonString());
          return;
        }
        OnMessage(e.WebMessageAsJson);
      };
      core.NewWindowRequested += (_, e) => e.Handled = true;
      // The page is the only document: links are opened by C# (the page posts them), anything else is stopped
      bool loaded = false;
      core.NavigationStarting += (_, e) => { if (loaded) e.Cancel = true; };
      core.NavigationCompleted += (_, e) =>
      {
        loaded = true;
        if (!e.IsSuccess) Fail("the page didn't load: " + e.WebErrorStatus);
      };
      core.ProcessFailed += (_, e) => PluginLog.Write($"Conversation page: WebView2 process failed ({e.ProcessFailedKind}).");
      core.NavigateToString(Page());

      var asm = typeof(CoreWebView2).Assembly;
      PluginLog.Write($"Conversation page: WebView2 runtime {env.BrowserVersionString}, assemblies {asm.GetName().Version} from {asm.Location}, ready in {_clock.ElapsedMilliseconds} ms.");
    }
    catch (Exception ex)
    {
      Fail(ex.GetType().Name + ": " + ex.Message);
    }
  }

  private void Fail(string reason)
  {
    if (_failed) return;
    _failed = true;
    _queue.Clear();
    PluginLog.Write("Conversation page: WebView2 failed, using the classic view: " + reason);
    Failed?.Invoke(reason);
  }

  private void OnMessage(string json)
  {
    if (!_ready && json.Contains("\"ready\"", StringComparison.Ordinal))
    {
      _ready = true;
      PluginLog.Write($"Conversation page: shown {_clock.ElapsedMilliseconds} ms after the palette opened.");
      foreach (var queued in _queue) _web.CoreWebView2.PostWebMessageAsJson(queued);
      _queue.Clear();
      return;
    }
    Received?.Invoke(json);
  }

  public void Post(string json)
  {
    if (_failed || IsDisposed) return;
    if (!_ready) { _queue.Add(json); return; }
    try { _web.CoreWebView2?.PostWebMessageAsJson(json); }
    catch (Exception ex) { PluginLog.Write("Conversation page: post failed: " + ex.Message); }
  }

  private static string Page()
  {
    using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Civil3DMcpPlugin.ConversationPage.html")
      ?? throw new InvalidOperationException("ConversationPage.html isn't embedded in the plugin.");
    using var reader = new StreamReader(stream);
    return reader.ReadToEnd().Replace("/*THEME*/", ConversationLog.ThemeCss(Theme.Current));
  }

  protected override void Dispose(bool disposing)
  {
    if (disposing) _web.Dispose();
    base.Dispose(disposing);
  }
}

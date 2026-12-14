using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: ExtensionApplication(typeof(Civil3DMcpPlugin.PluginEntry))]
// Needed because GenerateAssemblyInfo is off; silences CA1416 for WinForms/AutoCAD UI
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]
[assembly: CommandClass(typeof(Civil3DMcpPlugin.PluginEntry))]

namespace Civil3DMcpPlugin;

/// <summary>
/// Entry point for the Civil 3D MCP plugin.
/// Loads automatically when Civil 3D starts (via NETLOAD) and starts
/// a TCP socket server that listens for JSON-RPC commands from the MCP server.
/// </summary>
public sealed class PluginEntry : IExtensionApplication
{
  private static int _initialized;

  /// <summary>Set once the plugin has started, so Civil3dMcpLoader knows whether AutoCAD already started it.</summary>
  internal const string InitializedKey = "Civil3dMcp.Initialized";

  public void Initialize()
  {
    // Once per session: when Civil3dMcpLoader loads the plugin's copy, AutoCAD may process its
    // ExtensionApplication attribute itself as well as the loader starting it
    if (Interlocked.Exchange(ref _initialized, 1) == 1) return;
    AppDomain.CurrentDomain.SetData(InitializedKey, true);
    PluginLog.StartSession();
    try
    {
      // In its own method so that a type .NET can't load (which fails when the method is
      // compiled, before it runs) is caught here instead of escaping to AutoCAD silently
      InitializeCore();
      PluginLog.Write("Plugin initialized");
      WriteMessage("Civil3D MCP plugin initialized. Type CLAUDE to ask Claude about this drawing.");
    }
    catch (System.Exception ex)
    {
      PluginLog.Write("Plugin failed to initialize", ex);
      WriteMessage($"Civil3D MCP plugin failed to initialize: {ex.Message}\nDetails: {PluginLog.FilePath}");
    }
    PluginLog.LogLoaded("Microsoft.CodeAnalysis");
  }

  [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
  private static void InitializeCore()
  {
    PluginLog.Write("Starting UI thread helper");
    UiThread.Initialize();
    CommandWatch.Start();
    PluginLog.Write($"Starting listener on port {PluginRuntime.Port}");
    PluginRuntime.StartServer();
    if (ScriptCrashMarker.Recover(ClaudePaths.WorkDir) is { } crash)
    {
      // Civil 3D closed while a script ran: shown in the command line now and in the palette when it opens
      ScriptCrashMarker.Pending = crash;
      PluginLog.Write($"Civil 3D closed while running \"{crash.Title}\" (started {crash.Started:o}); saved to {crash.SavedTo}");
      WriteMessage($"Claude: Civil 3D closed while running \"{crash.Title}\". The script is saved in {crash.SavedTo}.");
    }
    PluginLog.Write("Loading palette features");
    PaletteFeatures.ForEach(f => f.OnPluginLoaded());
  }

  public void Terminate()
  {
    ClaudeSession.Stop();
    PluginRuntime.StopServer();
  }

  /// <summary>Manually start the MCP TCP listener.</summary>
  [CommandMethod("C3DMCPSTART")]
  public void StartCommand()
  {
    PluginRuntime.StartServer();
    WriteMessage($"Civil3D MCP listener started on port {PluginRuntime.Port}.");
  }

  /// <summary>Manually stop the MCP TCP listener.</summary>
  [CommandMethod("C3DMCPSTOP")]
  public void StopCommand()
  {
    PluginRuntime.StopServer();
    WriteMessage("Civil3D MCP listener stopped.");
  }

  /// <summary>Check the status of the MCP TCP listener.</summary>
  [CommandMethod("C3DMCPSTATUS")]
  public void StatusCommand()
  {
    var status = PluginRuntime.GetStatus();
    WriteMessage(
      $"Civil3D MCP listener running: {status.IsRunning}; " +
      $"pending: {status.QueueDepth}; " +
      $"active: {status.OperationInProgress}; " +
      $"current: {status.CurrentOperation ?? "<none>"}"
    );
  }

  private static void WriteMessage(string message)
  {
    try
    {
      var doc = App.DocumentManager.MdiActiveDocument;
      doc?.Editor.WriteMessage($"\n{message}");
    }
    catch (System.Exception ex)
    {
      PluginLog.Write("Could not write to the command line", ex);
    }
  }
}

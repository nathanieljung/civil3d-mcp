using System.Reflection;

namespace Civil3DMcpPlugin;

/// <summary>
/// A plain text log for things that can't be shown in Civil 3D: startup steps, load failures
/// and background errors. %LOCALAPPDATA%\Civil3dMcp\plugin.log, trimmed when it gets large.
/// </summary>
internal static class PluginLog
{
  private const long MaxBytes = 1_000_000;
  private static readonly object Gate = new();
  private static bool _watchingLoads;

  public static string FilePath { get; } = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Civil3dMcp", "plugin.log");

  public static void Write(string message)
  {
    System.Diagnostics.Debug.WriteLine("[C3D-MCP] " + message);
    try
    {
      lock (Gate)
      {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes)
        {
          File.Move(FilePath, FilePath + ".old", overwrite: true);
        }
        File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
      }
    }
    catch
    {
      // Logging must never break the plugin
    }
  }

  public static void Write(string message, Exception ex) => Write($"{message}: {ex}");

  /// <summary>Log the runtime, the plugin build, and every assembly .NET fails to find from here on.</summary>
  public static void StartSession()
  {
    var plugin = typeof(PluginLog).Assembly;
    Write($"---- Plugin loading: {plugin.Location} ({plugin.GetName().Version}), " +
          $".NET {Environment.Version}, host {Environment.ProcessPath}");

    if (_watchingLoads) return;
    _watchingLoads = true;
    AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
    {
      // Only called when the normal lookup failed; returning null keeps the default behavior
      if (!e.Name.StartsWith("Civil3dMcpPlugin.resources", StringComparison.OrdinalIgnoreCase))
      {
        Write($"Could not find assembly {e.Name} (requested by {e.RequestingAssembly?.GetName().Name ?? "?"})");
      }
      return null;
    };
    AppDomain.CurrentDomain.UnhandledException += (_, e) =>
      Write("Unhandled exception" + (e.IsTerminating ? " (Civil 3D is closing)" : ""), e.ExceptionObject as Exception ?? new Exception("?"));
  }

  /// <summary>Versions of the Roslyn assemblies actually loaded (AutoCAD ships its own copy).</summary>
  public static void LogLoaded(string prefix)
  {
    foreach (var a in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith(prefix, StringComparison.Ordinal) == true))
    {
      string location;
      try { location = a.Location; } catch { location = "?"; }
      Write($"Loaded {a.GetName().Name} {a.GetName().Version} from {location}");
    }
  }
}

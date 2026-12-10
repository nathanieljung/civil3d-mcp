using System.Reflection;
using Autodesk.AutoCAD.Runtime;
using App = Autodesk.AutoCAD.ApplicationServices.Application;
using Exception = System.Exception;

[assembly: ExtensionApplication(typeof(Civil3DMcpLoader.LoaderEntry))]

namespace Civil3DMcpLoader;

/// <summary>
/// Loads Civil3dMcpPlugin from a copy, so its build output stays unlocked.
///
/// AutoCAD locks a NETLOADed DLL until it exits, which blocked rebuilding the plugin while
/// Civil 3D was open. This loader (in the same, trusted folder) copies the plugin's folder to
/// %LOCALAPPDATA%\Civil3dMcp\shadow\&lt;session&gt;, loads the copy, then does what NETLOAD would:
/// registers the plugin's [CommandMethod] commands and calls its IExtensionApplication.
/// The plugin is told its real folder (to find the MCP server) through the AppDomain.
/// New code still needs a Civil 3D restart: .NET can't unload the running copy.
/// </summary>
public sealed class LoaderEntry : IExtensionApplication
{
  private const string PluginFile = "Civil3dMcpPlugin.dll";
  private const string CommandGroup = "CIVIL3DMCP";

  private IExtensionApplication? _plugin;

  // AutoCAD keeps only what we keep alive: hold every command callback for the session
  private static readonly List<Delegate> Callbacks = new();

  public void Initialize()
  {
    try
    {
      var source = Path.GetDirectoryName(typeof(LoaderEntry).Assembly.Location)!;
      if (!File.Exists(Path.Combine(source, PluginFile)))
        throw new FileNotFoundException($"{PluginFile} isn't next to the loader. Build the plugin first.", Path.Combine(source, PluginFile));

      var copy = ShadowCopy(source);
      AppDomain.CurrentDomain.SetData("Civil3dMcp.PluginDirectory", source);
      var plugin = Assembly.LoadFrom(Path.Combine(copy, PluginFile));

      // AutoCAD processes a loaded assembly's ExtensionApplication and CommandClass attributes
      // itself (it started the plugin twice when the loader did too). Only do it when it didn't.
      bool startedByAutoCad = AppDomain.CurrentDomain.GetData("Civil3dMcp.Initialized") is true;
      int commands = 0;
      if (!startedByAutoCad)
      {
        commands = RegisterCommands(plugin);
        var entry = plugin.GetCustomAttributes<ExtensionApplicationAttribute>().Select(a => a.Type).FirstOrDefault()
                    ?? plugin.GetTypes().FirstOrDefault(t => typeof(IExtensionApplication).IsAssignableFrom(t) && !t.IsAbstract);
        if (entry != null)
        {
          _plugin = (IExtensionApplication)Activator.CreateInstance(entry)!;
          _plugin.Initialize();
        }
      }
      Write($"Civil3D MCP loader: running a copy of {source}\\{PluginFile}" +
            (startedByAutoCad ? "" : $" ({commands} commands registered by the loader)") +
            ". The plugin can be rebuilt while Civil 3D is open; restart Civil 3D to run the new build.");
    }
    catch (Exception ex)
    {
      Write($"Civil3D MCP loader couldn't load the plugin: {ex.GetBaseException().Message}");
    }
  }

  public void Terminate()
  {
    try { _plugin?.Terminate(); } catch { /* shutting down */ }
  }

  /// <summary>Copy the plugin folder (minus this loader) to a new folder for this session; remove older copies.</summary>
  private static string ShadowCopy(string source)
  {
    var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Civil3dMcp", "shadow");
    Directory.CreateDirectory(root);

    // Older sessions' copies; a copy another running Civil 3D still uses can't be deleted, which is fine
    foreach (var old in Directory.GetDirectories(root))
    {
      try { Directory.Delete(old, recursive: true); } catch { }
    }

    var target = Path.Combine(root, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}");
    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
    {
      var relative = Path.GetRelativePath(source, file);
      if (Path.GetFileName(relative).StartsWith("Civil3dMcpLoader.", StringComparison.OrdinalIgnoreCase)) continue;
      var destination = Path.Combine(target, relative);
      Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
      File.Copy(file, destination, overwrite: true);
    }
    return target;
  }

  /// <summary>Register every [CommandMethod] in the plugin, as NETLOAD would. Returns how many.</summary>
  private static int RegisterCommands(Assembly plugin)
  {
    var classes = plugin.GetCustomAttributes<CommandClassAttribute>().Select(a => a.Type).ToList();
    if (classes.Count == 0) classes = plugin.GetTypes().ToList();

    int count = 0;
    foreach (var type in classes.Distinct())
    {
      object? instance = null;   // one per class, made on first use (AutoCAD makes one per document)
      foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance))
      {
        var attribute = method.GetCustomAttribute<CommandMethodAttribute>();
        if (attribute == null || method.GetParameters().Length > 0) continue;

        Autodesk.AutoCAD.Internal.CommandCallback callback = () =>
        {
          try
          {
            if (!method.IsStatic) instance ??= Activator.CreateInstance(type);
            method.Invoke(method.IsStatic ? null : instance, null);
          }
          catch (TargetInvocationException ex) when (ex.InnerException != null)
          {
            Write($"{attribute.GlobalName} failed: {ex.InnerException.Message}");
          }
          catch (Exception ex)
          {
            Write($"{attribute.GlobalName} failed: {ex.Message}");
          }
        };
        try
        {
          Autodesk.AutoCAD.Internal.Utils.AddCommand(attribute.GroupName ?? CommandGroup, attribute.GlobalName,
            attribute.LocalizedNameId ?? attribute.GlobalName, attribute.Flags, callback);
          Callbacks.Add(callback);
          count++;
        }
        catch (Exception ex)
        {
          Write($"Couldn't register {attribute.GlobalName}: {ex.Message}");
        }
      }
    }
    return count;
  }

  private static void Write(string message)
  {
    try { App.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\n" + message + "\n"); }
    catch { /* no document yet */ }
  }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(Civil3DMcpPlugin.SavedCommandCommands))]

namespace Civil3DMcpPlugin;

/// <summary>One step of a saved command: the C# Claude ran for a drawing change.</summary>
internal sealed record SavedStep(string Title, string Code);

/// <summary>A turn's changes saved under a command name, replayed without Claude.</summary>
internal sealed record SavedCommand(
  string Name,
  string Description,
  DateTime Created,
  string? SourceDrawing,
  string? SourcePrompt,
  List<SavedStep> Steps);

/// <summary>
/// Saved commands: one JSON file per command in %LOCALAPPDATA%\Civil3dMcp\claude\commands.
/// Each one is registered as a real AutoCAD command (Autodesk.AutoCAD.Internal.Utils.AddCommand),
/// so typing its name replays the saved steps; CLAUDERUN runs them by name if that fails.
/// </summary>
internal static class SavedCommands
{
  /// <summary>Command group the saved commands are registered under.</summary>
  private const string GroupName = "CLAUDE_SAVED";

  public const int MaxNameLength = 31;

  private static readonly Regex NamePattern = new(@"^[A-Z][A-Z0-9_]{0,30}$");

  private static readonly JsonSerializerOptions Json = new()
  {
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
  };

  // Native code calls these delegates, so they must stay referenced while registered
  private static readonly Dictionary<string, Autodesk.AutoCAD.Internal.CommandCallback> Registered = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>Why saved commands couldn't be registered as AutoCAD commands (null when they could).</summary>
  public static string? RegistrationError { get; private set; }

  /// <summary>Raised when a command is saved or deleted.</summary>
  public static event Action? Changed;

  public static string Folder
  {
    get
    {
      var dir = Path.Combine(ClaudePaths.WorkDir, "commands");
      Directory.CreateDirectory(dir);
      return dir;
    }
  }

  private static string PathFor(string name) => Path.Combine(Folder, name.ToUpperInvariant() + ".json");

  // ---- Storage ---------------------------------------------------------------

  /// <summary>Every saved command, by name. Unreadable files are skipped.</summary>
  public static List<SavedCommand> LoadAll()
  {
    var list = new List<SavedCommand>();
    try
    {
      foreach (var file in Directory.GetFiles(Folder, "*.json"))
      {
        try
        {
          var cmd = JsonSerializer.Deserialize<SavedCommand>(File.ReadAllText(file), Json);
          if (cmd != null && IsValidName(cmd.Name) && cmd.Steps is { Count: > 0 }) list.Add(cmd);
        }
        catch
        {
          // A damaged file just doesn't show up
        }
      }
    }
    catch
    {
    }
    return list.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
  }

  public static SavedCommand? Load(string name) =>
    LoadAll().FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

  public static bool Exists(string name) => File.Exists(PathFor(name));

  /// <summary>Save (or overwrite) a command and register it. Throws if the file can't be written.</summary>
  public static void Save(SavedCommand command)
  {
    File.WriteAllText(PathFor(command.Name), JsonSerializer.Serialize(command, Json));
    Register(command.Name);
    Changed?.Invoke();
  }

  public static void Delete(string name)
  {
    try { File.Delete(PathFor(name)); } catch { }
    Unregister(name);
    Changed?.Invoke();
  }

  // ---- Names -----------------------------------------------------------------

  public static bool IsValidName(string name) => NamePattern.IsMatch(name);

  /// <summary>True when AutoCAD already knows the name (a built-in command, an alias, LISP…) and it isn't one of ours.</summary>
  public static bool IsTakenByAutoCad(string name)
  {
    if (Registered.ContainsKey(name)) return false;
    try
    {
      return Autodesk.AutoCAD.Internal.Utils.IsCommandDefined(name)
        || (int)Autodesk.AutoCAD.Internal.Utils.IsCommandNameInUse(name) != 0;
    }
    catch
    {
      return false;
    }
  }

  // ---- AutoCAD commands -----------------------------------------------------------

  /// <summary>Register every saved command (plugin load, main thread).</summary>
  public static void RegisterAll()
  {
    foreach (var cmd in LoadAll()) Register(cmd.Name);
  }

  /// <summary>True when typing the name runs the command (otherwise use CLAUDERUN NAME).</summary>
  public static bool IsRegistered(string name) => Registered.ContainsKey(name);

  private static void Register(string name)
  {
    if (RegistrationError != null || Registered.ContainsKey(name)) return;
    try
    {
      var upper = name.ToUpperInvariant();
      Autodesk.AutoCAD.Internal.CommandCallback callback = () => Run(upper);
      Autodesk.AutoCAD.Internal.Utils.AddCommand(GroupName, upper, upper, CommandFlags.Modal, callback);
      Registered[upper] = callback;
    }
    catch (System.Exception ex)
    {
      // Internal API: if it isn't there or refuses, CLAUDERUN still runs saved commands
      RegistrationError = ex.Message;
      ClaudePalette.Post(c => c.AppendError(
        $"Saved commands couldn't be added as Civil 3D commands ({ex.Message}). Run them with CLAUDERUN instead."));
    }
  }

  private static void Unregister(string name)
  {
    if (!Registered.Remove(name)) return;
    try { Autodesk.AutoCAD.Internal.Utils.RemoveCommand(GroupName, name.ToUpperInvariant()); } catch { }
  }

  /// <summary>Queue a saved command on the active drawing's command line (from the palette).</summary>
  public static void RunFromPalette(string name)
  {
    var doc = App.DocumentManager.MdiActiveDocument;
    if (doc == null)
    {
      ClaudePalette.Post(c => c.AppendError("Open a drawing to run a saved command."));
      return;
    }
    var command = IsRegistered(name) ? name : "CLAUDERUN " + name;
    doc.SendStringToExecute(command + " ", true, false, true);
  }

  // ---- Running -----------------------------------------------------------------

  /// <summary>
  /// Replay a saved command's steps. Runs inside a command, so the whole run is one
  /// undo step. Saved commands don't ask for approval: the user saved them.
  /// </summary>
  public static void Run(string name)
  {
    var doc = App.DocumentManager.MdiActiveDocument;
    if (doc == null) return;
    var ed = doc.Editor;

    var command = Load(name);
    if (command == null)
    {
      ed.WriteMessage($"\nNo saved command named {name}.");
      return;
    }

    var civilDoc = CivilApplication.ActiveDocument;
    if (civilDoc == null)
    {
      ed.WriteMessage("\nNo active Civil 3D document is available.");
      return;
    }

    int total = command.Steps.Count;
    ed.WriteMessage($"\n{command.Name}: {command.Description}");
    for (int i = 0; i < total; i++)
    {
      var step = command.Steps[i];
      ed.WriteMessage($"\nStep {i + 1}/{total}: {step.Title} … ");
      try
      {
        object? result;
        using (doc.LockDocument())
        using (var tr = doc.Database.TransactionManager.StartTransaction())
        {
          var context = new ScriptContext(doc, civilDoc, doc.Database, tr);
          ScriptCrashMarker.Begin(ClaudePaths.WorkDir, $"{command.Name} step {i + 1}: {step.Title}", false, step.Code);
          try
          {
            var task = RoslynExecutor.ExecuteAsync(step.Code, context);
            task.Wait(); // same as CommandDispatcher: we're on the main thread, in a command
            result = task.Result;
          }
          finally
          {
            ScriptCrashMarker.End(ClaudePaths.WorkDir);
          }
          tr.Commit();
        }
        ed.WriteMessage("done");
        if (result != null) ed.WriteMessage("  " + ConversationLog.FirstLine(PluginRuntime.ToJson(result), 120));
      }
      catch (System.Exception ex)
      {
        // The step's transaction was rolled back by Dispose; earlier steps stay
        var error = ex is AggregateException agg ? agg.Flatten().InnerException ?? ex : ex;
        ed.WriteMessage($"failed: {ConversationLog.ErrorSummary(error.Message, 200)}");
        ed.WriteMessage(i + 1 < total ? $"\nStopped; steps {i + 2}-{total} were not run." : "");
        return;
      }
    }
    ed.WriteMessage($"\n{command.Name} finished.");
  }
}

/// <summary>CLAUDERUN: run a saved command by name (works even when the names couldn't be registered).</summary>
public sealed class SavedCommandCommands
{
  [CommandMethod("CLAUDERUN")]
  public void RunSaved()
  {
    var ed = App.DocumentManager.MdiActiveDocument?.Editor;
    if (ed == null) return;

    var names = SavedCommands.LoadAll().Select(c => c.Name).ToList();
    if (names.Count == 0)
    {
      ed.WriteMessage("\nNo saved commands yet. In the Claude palette, click \"Save as command\" under a task that changed the drawing.");
      return;
    }

    var list = string.Join("/", names);
    if (list.Length > 200) list = list[..200] + "…";
    var result = ed.GetString(new PromptStringOptions($"\nSaved command to run [{list}]: ") { AllowSpaces = false });
    if (result.Status != PromptStatus.OK || string.IsNullOrWhiteSpace(result.StringResult)) return;

    var name = names.FirstOrDefault(n => n.Equals(result.StringResult.Trim(), StringComparison.OrdinalIgnoreCase));
    if (name == null)
    {
      ed.WriteMessage($"\nNo saved command named {result.StringResult.Trim()}.");
      return;
    }
    SavedCommands.Run(name);
  }
}

using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using App = Autodesk.AutoCAD.ApplicationServices.Application;
using Turn = Civil3DMcpPlugin.ConversationLog.Turn;
using ToolStep = Civil3DMcpPlugin.ConversationLog.ToolStep;

namespace Civil3DMcpPlugin;

/// <summary>
/// Palette side of saved commands: a "Save as command" link under turns that changed the
/// drawing, a matching step viewer button, and a Commands menu to run or delete them.
/// </summary>
internal sealed class SavedCommandsFeature : IPaletteFeature
{
  private const string DrawingKey = "savedCommands.drawing";

  private ClaudePaletteControl? _palette;
  private readonly ContextMenuStrip _menu = new() { ShowItemToolTips = true };

  public int Order => 70;

  public void OnPluginLoaded() => SavedCommands.RegisterAll();

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;

    var button = new ToolStripDropDownButton("Commands")
    {
      DropDown = _menu,
      ToolTipText = "Tasks you saved as commands: run them again without Claude",
    };
    _menu.Opening += (_, _) => RebuildMenu();
    palette.AddToolbarItem(button, ToolbarSlot.Commands);

    var log = palette.Conversation;
    // Remember which drawing the turn ran on, for the saved command's record
    log.TurnStarted += turn =>
    {
      try { turn.Data[DrawingKey] = App.DocumentManager.MdiActiveDocument?.Name ?? ""; } catch { }
    };
    log.TurnEnded += turn =>
    {
      if (SavableSteps(turn).Count > 0) log.AddAction(turn, "Save as command", ShowSaveDialog);
    };

    StepViewer.Created += AttachToViewer;
  }

  public IEnumerable<SlashCommand> SlashCommands => new[]
  {
    new SlashCommand("commands", "Manage your saved commands", CommandsCommand)
    {
      ArgumentHint = "[save|folder|delete name]",
      Choices = before => before.ToLowerInvariant() switch
      {
        "" => new[]
        {
          new SlashChoice("save", "Save the last task that changed the drawing"),
          new SlashChoice("folder", "Open the saved commands folder"),
          new SlashChoice("delete", "Delete a saved command (asks first)"),
        },
        "delete" => SavedCommands.LoadAll().Select(c => new SlashChoice(c.Name, c.Description ?? "")).ToArray(),
        _ => Array.Empty<SlashChoice>(),
      },
      Preview = args => args.ToLowerInvariant().Split(' ')[0] switch
      {
        "save" => SavableSteps(LastSavableTurn()).Count > 0 ? "Save the last task that changed the drawing as a command you can run again." : "No task has changed the drawing yet, so there is nothing to save.",
        "folder" => "Open the folder that holds the saved commands.",
        "delete" => "Delete a saved command (asks first): /commands delete <name>.",
        _ => "List your saved commands. Add save, folder or delete <name>.",
      },
    },
  };

  private Turn? LastSavableTurn() => _palette?.Conversation.Turns.LastOrDefault(t => SavableSteps(t).Count > 0);

  private void CommandsCommand(string args)
  {
    if (_palette == null) return;
    var word = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
    switch (word.Length == 0 ? "" : word[0].ToLowerInvariant())
    {
      case "save":
        if (LastSavableTurn() is { } turn) ShowSaveDialog(turn);
        else _palette.AppendInfo("No task has changed the drawing yet, so there is nothing to save.");
        return;
      case "folder":
        OpenFolder();
        return;
      case "delete":
      {
        var all = SavedCommands.LoadAll();
        var found = word.Length < 2 ? null : SlashArgs.PickByText(all, word[1], c => c.Name);
        if (found == null) { _palette.AppendError(word.Length < 2 ? "Say which one: /commands delete <name>." : $"No single saved command matches \"{word[1]}\"."); return; }
        if (MessageBox.Show($"Delete the saved command {found.Name}?", "Saved commands",
              MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        SavedCommands.Delete(found.Name);
        _palette.AppendInfo($"Deleted saved command {found.Name}.");
        return;
      }
    }

    var commands = SavedCommands.LoadAll();
    if (commands.Count == 0) { _palette.AppendInfo("No saved commands yet. /commands save keeps the last task that changed the drawing."); return; }
    var text = new StringBuilder("Saved commands (type / to run one):");
    foreach (var c in commands) text.Append("\n  /").Append(c.Name).Append("  ").Append(c.Steps.Count).Append(c.Steps.Count == 1 ? " step" : " steps");
    _palette.AppendInfo(text.ToString());
  }

  /// <summary>Change steps that ran successfully: the ones worth replaying.</summary>
  private static List<ToolStep> SavableSteps(Turn? turn) =>
    turn?.ToolSteps
      .Where(s => s.ShortName == "civil3d_execute" && s.Code != null && s.Done && !s.IsError && s.Approved != false)
      .ToList() ?? new List<ToolStep>();

  private void AttachToViewer(StepViewerForm form)
  {
    var button = new Button { Text = "Save task as command…", AutoSize = true, Enabled = false };
    new ToolTip().SetToolTip(button, "Save this task's drawing changes as a command you can type to run them again.");
    button.Click += (_, _) => { if (form.CurrentTurn is { } turn) ShowSaveDialog(turn); };
    form.StepSelected += () => button.Enabled = SavableSteps(form.CurrentTurn).Count > 0;
    form.AddAction(button);
  }

  private void ShowSaveDialog(Turn turn)
  {
    var steps = SavableSteps(turn);
    if (steps.Count == 0) return;

    var drawing = turn.Data.TryGetValue(DrawingKey, out var d) ? d as string : null;
    using var form = new SaveCommandForm(steps, turn.Prompt, drawing);
    if (App.ShowModalDialog(form) != DialogResult.OK || form.Result is not { } command) return;

    try
    {
      SavedCommands.Save(command);
    }
    catch (Exception ex)
    {
      _palette?.AppendError($"Couldn't save {command.Name}: {ex.Message}");
      return;
    }

    var how = SavedCommands.IsRegistered(command.Name)
      ? $"Type {command.Name} in Civil 3D to run it."
      : $"Run it with CLAUDERUN {command.Name}.";
    _palette?.AppendInfo($"Saved command {command.Name} ({command.Steps.Count} step{(command.Steps.Count == 1 ? "" : "s")}). {how}");
  }

  // ---- Commands menu ---------------------------------------------------------

  private void RebuildMenu()
  {
    var items = _menu.Items;
    items.Clear();

    var commands = SavedCommands.LoadAll();
    if (commands.Count == 0)
    {
      items.Add(Note("No saved commands yet. Click \"Save as command\"\nunder a task that changed the drawing."));
    }
    else
    {
      foreach (var cmd in commands)
      {
        var name = cmd.Name;
        items.Add(new ToolStripMenuItem(name, null, (_, _) => SavedCommands.RunFromPalette(name))
        {
          ToolTipText = Tooltip(cmd),
        });
      }

      items.Add(new ToolStripSeparator());
      var delete = new ToolStripMenuItem("Delete…");
      foreach (var cmd in commands)
      {
        var name = cmd.Name;
        delete.DropDownItems.Add(name, null, (_, _) =>
        {
          if (MessageBox.Show($"Delete the saved command {name}?", "Saved commands",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
          {
            SavedCommands.Delete(name);
            _palette?.AppendInfo($"Deleted saved command {name}.");
          }
        });
      }
      items.Add(delete);
    }

    items.Add(new ToolStripMenuItem("Open commands folder", null, (_, _) => OpenFolder()));

    items.Add(Note(SavedCommands.RegistrationError == null
      ? "Click one to run it on the open drawing, or type its name.\nSaved commands run without asking for approval."
      : "Run them with CLAUDERUN: they couldn't be added as\nCivil 3D commands. Saved commands run without approval."));
  }

  private static string Tooltip(SavedCommand cmd)
  {
    var s = new StringBuilder(cmd.Description);
    for (int i = 0; i < cmd.Steps.Count && i < 12; i++) s.Append($"\n{i + 1}. {ConversationLog.FirstLine(cmd.Steps[i].Title, 70)}");
    if (cmd.Steps.Count > 12) s.Append($"\n… and {cmd.Steps.Count - 12} more");
    return s.ToString();
  }

  private static void OpenFolder()
  {
    try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SavedCommands.Folder}\"") { UseShellExecute = true }); }
    catch { }
  }

  private static ToolStripMenuItem Note(string text) =>
    new(text) { Enabled = false, Font = new Font("Segoe UI", 8f, FontStyle.Italic) };
}

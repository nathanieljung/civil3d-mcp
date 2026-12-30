using Autodesk.AutoCAD.Runtime;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(Civil3DMcpPlugin.ClaudeCommands))]

namespace Civil3DMcpPlugin;

/// <summary>
/// Command-line entry points for asking Claude from inside Civil 3D.
/// CLAUDE and CLAUDENEW open the palette for typing; they never read a prompt from the command line.
/// </summary>
public sealed class ClaudeCommands
{
  /// <summary>Open the palette to ask Claude (continues the current conversation).</summary>
  [CommandMethod("CLAUDE")]
  public void Ask() => Prompt(newConversation: false);

  /// <summary>Open the palette in a fresh conversation.</summary>
  [CommandMethod("CLAUDENEW")]
  public void AskNew() => Prompt(newConversation: true);

  /// <summary>Stop the running Claude request.</summary>
  [CommandMethod("CLAUDESTOP")]
  public void StopClaude()
  {
    if (ClaudeSession.IsRunning)
    {
      ClaudeSession.Stop();
    }
    else
    {
      App.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\nClaude is not running.");
    }
  }

  /// <summary>Show the Claude palette.</summary>
  [CommandMethod("CLAUDEPALETTE")]
  public void ShowPalette() => ClaudePalette.Show();

  /// <summary>
  /// Write the palette's message row layout to the command line and the plugin log: for when the message box is
  /// gone and /doctor can't be typed.
  /// </summary>
  [CommandMethod("CLAUDELAYOUT")]
  public void PaletteLayout()
  {
    var editor = App.DocumentManager.MdiActiveDocument?.Editor;
    var report = ClaudePalette.LayoutReport() ?? "The palette hasn't been opened.";
    PluginLog.Write("CLAUDELAYOUT\n" + report);
    editor?.WriteMessage("\n" + report + "\nAlso written to " + PluginLog.FilePath + "\n");
  }

  /// <summary>
  /// Open the palette with the cursor in its message box. The prompt is never read from the command
  /// line: GetString takes one line, so text pasted there with several lines sent its first line to
  /// Claude and AutoCAD ran every other line as commands (dialogs, system variables...). Nothing can
  /// stop that once pasted, so the command line takes no prompt at all.
  /// </summary>
  private static void Prompt(bool newConversation)
  {
    var editor = App.DocumentManager.MdiActiveDocument?.Editor;
    ClaudePalette.Show();

    if (newConversation)
    {
      if (ClaudeSession.IsRunning)
        editor?.WriteMessage("\nClaude is still working. Wait for it to finish or run CLAUDESTOP, then run CLAUDENEW again.");
      else
        ClaudeSession.ResetConversation();
    }

    ClaudePalette.Post(c => c.FocusInput());
    editor?.WriteMessage("\nType your message in the Claude palette.");
  }
}

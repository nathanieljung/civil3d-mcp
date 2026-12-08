using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(Civil3DMcpPlugin.ClaudeCommands))]

namespace Civil3DMcpPlugin;

/// <summary>
/// Command-line entry points for asking Claude from inside Civil 3D.
/// Each command returns immediately; the reply streams into the Claude palette.
/// </summary>
public sealed class ClaudeCommands
{
  /// <summary>Ask Claude (continues the current conversation).</summary>
  [CommandMethod("CLAUDE")]
  public void Ask() => Prompt(newConversation: false);

  /// <summary>Ask Claude in a fresh conversation.</summary>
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

  private static void Prompt(bool newConversation)
  {
    var editor = App.DocumentManager.MdiActiveDocument?.Editor;
    if (editor == null) return;

    if (ClaudeSession.IsRunning)
    {
      editor.WriteMessage("\nClaude is still working. Wait for it to finish or run CLAUDESTOP.");
      ClaudePalette.Show();
      return;
    }

    var options = new PromptStringOptions(newConversation ? "\nAsk Claude (new conversation): " : "\nAsk Claude: ")
    {
      AllowSpaces = true,
    };
    var result = editor.GetString(options);
    if (result.Status != PromptStatus.OK) return;

    var prompt = result.StringResult?.Trim() ?? "";
    if (prompt.Length == 0)
    {
      ClaudePalette.Show();
      return;
    }

    ClaudeSession.Start(prompt, newConversation);
    editor.WriteMessage("\nSent to Claude. The reply will appear in the Claude palette.");
  }
}

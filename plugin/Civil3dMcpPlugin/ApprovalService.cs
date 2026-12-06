using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// Handles "requestApproval" RPCs from the MCP server's civil3d_approve tool,
/// which only exists in Claude sessions launched by the CLAUDE command.
/// External MCP clients never call this and keep their own approval prompts.
/// </summary>
internal static class ApprovalService
{
  private static readonly object DialogGate = new();

  public static object RequestApproval(JsonObject? parameters)
  {
    var toolName = PluginRuntime.GetOptionalString(parameters, "toolName") ?? "(unknown tool)";
    var input = parameters?["input"] as JsonObject;

    if (!UiThread.IsReady)
    {
      return new { approved = false, reason = "Civil 3D could not show an approval dialog." };
    }

    // e.g. "civil3d_execute", or "Microsoft 365: outlook_send_mail" for a connector tool
    var shortName = ToolNames.Short(toolName);
    var description = input?["description"]?.ToString();
    var code = input?["code"]?.ToString();

    string heading = shortName == "civil3d_execute"
      ? "Claude wants to modify the drawing"
      : $"Claude wants to use {shortName}";

    string drawing = "";
    try { drawing = Path.GetFileName(App.DocumentManager.MdiActiveDocument?.Name ?? ""); } catch { }

    string details =
      $"Tool: {shortName}" + (string.IsNullOrEmpty(drawing) ? "" : $"    Drawing: {drawing}") +
      $"\r\nDescription: {(string.IsNullOrWhiteSpace(description) ? "(none given)" : description)}";

    string body = code ?? input?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "(no input)";

    // One dialog at a time
    lock (DialogGate)
    {
      var result = UiThread.Invoke(() =>
      {
        using var form = new ApprovalForm(heading, details, body);
        return App.ShowModalDialog(form);
      });

      bool approved = result == DialogResult.Yes;
      // Marks the matching step in the palette as approved or denied
      ClaudePalette.Post(c => c.NoteApproval(approved, description ?? shortName));

      return approved
        ? new { approved = true, reason = "" }
        : new { approved = false, reason = "The user denied this action in Civil 3D." };
    }
  }
}

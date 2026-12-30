using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Civil.ApplicationServices;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// Routes JSON-RPC methods. With code execution architecture,
/// only 2 methods are needed: executeCode and listSkills.
/// </summary>
public static class CommandDispatcher
{
  internal static async Task<object?> DispatchAsync(
    string method,
    JsonObject? parameters,
    RpcRequest request)
  {
    return method switch
    {
      "executeCode" => await ExecuteCodeAsync(parameters, request),
      "getCivil3DHealth" => await GetHealthAsync(),
      // Only sent by the approval tool in CLAUDE-command sessions
      "requestApproval" => ApprovalService.RequestApproval(parameters),
      "askUser" => ApprovalService.AskTyped(parameters),

      _ => throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        $"Unknown method '{method}'. Available: executeCode, getCivil3DHealth, requestApproval, askUser"
      ),
    };
  }

  /// <summary>
  /// Execute C# code via Roslyn in the Civil 3D context.
  /// </summary>
  private static async Task<object?> ExecuteCodeAsync(JsonObject? parameters, RpcRequest request)
  {
    var code = PluginRuntime.GetRequiredString(parameters, "code");
    var readOnly = parameters?["readOnly"]?.GetValue<bool>() ?? false;
    var description = PluginRuntime.GetOptionalString(parameters, "description") ?? "Script execution";

    // Log the execution
    PluginLog.Write($"{(readOnly ? "QUERY" : "EXECUTE")}: {description}");

    // Read-only requests get stricter validation before touching the drawing (again, by symbol, in RoslynExecutor)
    if (readOnly)
    {
      ScriptSandbox.ValidateReadOnly(code);
    }

    // Execute on Civil 3D main thread with proper document locking
    return await CivilExecution.ExecuteAsync((doc, civilDoc, db, tr) =>
    {
      var context = new ScriptContext(doc, civilDoc, db, tr);

      // If Civil 3D crashes in the script, the marker left behind says which script it was
      ScriptCrashMarker.Begin(ClaudePaths.WorkDir, description, readOnly, code);
      try
      {
        // Run the Roslyn script synchronously within the command context
        // (we're already on the main thread here)
        var task = RoslynExecutor.ExecuteAsync(code, context, readOnly);
        task.Wait(); // Safe because we're in ExecuteInCommandContextAsync

        return task.Result;
      }
      finally
      {
        ScriptCrashMarker.End(ClaudePaths.WorkDir);
      }
    }, write: !readOnly, code: code, watch: new ScriptWatch(request, description, StartTimeout(parameters), report: parameters?["progress"] is JsonValue p && p.TryGetValue<bool>(out var on) && on));
  }

  /// <summary>How long a script may wait for the command line before it is given up ("startTimeoutMs", default 60s).</summary>
  private static TimeSpan StartTimeout(JsonObject? parameters)
  {
    var ms = parameters?["startTimeoutMs"] is JsonValue v && v.TryGetValue<double>(out var d) && d > 0 ? d : 60_000;
    return TimeSpan.FromMilliseconds(ms);
  }

  /// <summary>Health check — verifies the plugin is alive and Civil 3D is responsive.</summary>
  private static Task<object?> GetHealthAsync()
  {
    return CivilExecution.ReadAsync<object?>((doc, civilDoc, db, tr) =>
    {
      return new
      {
        connected = true,
        drawingName = doc.Name,
        mode = "code_execution",
        roslyn = true,
      };
    });
  }
}

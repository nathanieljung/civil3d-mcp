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

  /// <summary>The exact lesson (read from the file by its id, not taken from Claude's words) and what replaces it.</summary>
  private static string RemoveLessonText(JsonObject? input)
  {
    var id = input?["id"]?.ToString() ?? "";
    string? lesson = null;
    try
    {
      if (File.Exists(LessonsFeature.FilePath))
        lesson = LessonsBook.Parse(File.ReadAllText(LessonsFeature.FilePath)).FindById(id)?.Text;
    }
    catch { }
    var text = lesson == null
      ? $"No lesson with id {id} was found; nothing will change."
      : $"REMOVE lesson [#{id}]:\r\n\r\n- {lesson.Replace("\n", "\r\n")}";
    if (lesson != null && input?["replacement"]?.ToString() is { Length: > 0 } replacement)
      text += $"\r\n\r\nREPLACE WITH:\r\n\r\n- {replacement}";
    if (input?["why"]?.ToString() is { Length: > 0 } why) text += "\r\n\r\nWhy: " + why;
    return text;
  }

  /// <summary>
  /// How long a question waits for an answer: under the MCP server's wait for it (CIVIL3D_QUESTION_TIMEOUT,
  /// 55 min) and Claude Code's tool timeout (MCP_TOOL_TIMEOUT, 1 h), so the panel closes first and Claude
  /// hears that nobody answered rather than seeing an error.
  /// </summary>
  private static readonly TimeSpan QuestionTimeout = TimeSpan.FromMinutes(50);

  /// <summary>Claude's AskUserQuestion call: show the questions in the palette and wait (this RPC thread) for the answers.</summary>
  private static object Ask(JsonObject? input)
  {
    var questions = AskQuestions.Parse(input);
    if (input == null || questions.Count == 0)
      return new { approved = false, reason = "The question had no text, so it wasn't shown. Ask in your reply instead." };
    var (answers, reason) = WaitForAnswers(questions);
    return answers == null
      ? new { approved = false, reason }
      : (object)new { approved = true, reason = "", updatedInput = AskQuestions.Answered(input, answers) };
  }

  /// <summary>civil3d_ask (the "askUser" RPC): typed questions, answered in the same panel.</summary>
  public static object AskTyped(JsonObject? parameters)
  {
    var questions = AskQuestions.ParseTyped(parameters);
    if (questions.Count == 0) return new { answered = false, reason = "The question had no text, so it wasn't shown. Ask in your reply instead." };
    var (answers, reason) = WaitForAnswers(questions);
    return answers == null
      ? new { answered = false, reason }
      : (object)new { answered = true, text = AskQuestions.TypedResult(questions, answers) };
  }

  /// <summary>Show questions in the palette and wait (this RPC thread) for the answers: null with the reason when there are none.</summary>
  private static (Dictionary<string, string>? Answers, string Reason) WaitForAnswers(List<AskQuestion> questions)
  {
    if (!UiThread.IsReady) return (null, "Civil 3D could not show the question. Ask in your reply instead.");
    // One question form at a time, and never on top of an approval dialog
    lock (DialogGate)
    {
      var answered = new TaskCompletionSource<Dictionary<string, string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
      var shown = new ManualResetEventSlim();
      ClaudePalette.Post(c =>
      {
        shown.Set();
        c.ShowQuestions(questions, answers => answered.TrySetResult(answers));
      });
      if (!shown.Wait(TimeSpan.FromSeconds(10)))
        return (null, "The Claude palette isn't open, so the question couldn't be shown. Ask in your reply instead.");

      if (!answered.Task.Wait(QuestionTimeout))
      {
        ClaudePalette.Post(c => c.CloseQuestions());
        return (null, $"Nobody answered within {QuestionTimeout.TotalMinutes:0} minutes. Carry on without it if you can, or ask in your reply.");
      }
      return answered.Task.Result is { } answers
        ? (answers, "")
        : (null, "The user skipped the question. Carry on with your best judgment and say what you assumed, or ask in your reply.");
    }
  }

  public static object RequestApproval(JsonObject? parameters)
  {
    var toolName = PluginRuntime.GetOptionalString(parameters, "toolName") ?? "(unknown tool)";
    var input = parameters?["input"] as JsonObject;

    if (!UiThread.IsReady)
    {
      return new { approved = false, reason = "Civil 3D could not show an approval dialog." };
    }

    // Claude's questions aren't approvals: the approval settings don't apply, the panel answers them
    if (toolName == AskQuestions.ToolName) return Ask(input);

    // Claude Code's file reads: decided by path, with no dialog unless Strict (see FileTools)
    if (FileTools.IsReadTool(toolName))
    {
      var (verdict, why) = FileTools.Decide(toolName, input, FileTools.Roots, ClaudePaths.WorkDir, ApprovalPolicy.Mode == ApprovalMode.Strict);
      // A file Read can't open (a drawing, .xlsx, …): refused with where to go instead
      if (verdict != FileTools.Verdict.Deny && toolName == "Read" && FileTools.TargetPath(toolName, input, ClaudePaths.WorkDir) is { } readPath
          && FileTools.KindProblem(toolName, readPath, Head(readPath), FileTools.Connectors) is { } kindProblem)
        (verdict, why) = (FileTools.Verdict.Deny, kindProblem);
      if (verdict == FileTools.Verdict.Allow) return new { approved = true, reason = "" };
      if (verdict == FileTools.Verdict.Deny)
      {
        var what = FileTools.StepText(toolName, input);
        ClaudePalette.Post(c => c.NoteApproval(false, what));
        return new { approved = false, reason = why ?? "Not allowed." };
      }
      // Strict: the dialog below, with the path
    }

    // Claude Code's file writes: checked by path, then the approval mode decides (see FileTools)
    if (FileTools.IsWriteTool(toolName)) return RequestFileWrite(toolName, input);

    // e.g. "civil3d_execute", or "Microsoft 365: outlook_send_mail" for a connector tool
    var shortName = ToolNames.Short(toolName);
    var description = input?["description"]?.ToString();
    var code = input?["code"]?.ToString();

    string heading = shortName switch
    {
      "civil3d_execute" => "Claude wants to modify the drawing",
      "civil3d_query" => "Claude wants to read the drawing",
      "Read" => "Claude wants to read a file",
      "Glob" or "Grep" => "Claude wants to search files",
      "civil3d_lessons_rewrite" => "Claude wants to rewrite the lessons file (the old one is kept as a backup)",
      "civil3d_lessons_remove" => input?["replacement"]?.ToString() is { Length: > 0 }
        ? "Claude wants to replace a lesson (shared company-wide; the old file is kept as a backup)"
        : "Claude wants to delete a lesson (shared company-wide; the old file is kept as a backup)",
      "civil3d_lessons_propose_rule" => "Claude wants to add a general rule to the lessons (sent with every message from now on)",
      _ => $"Claude wants to use {shortName}",
    };

    // One dialog at a time; decided inside the lock, since the dialog before may have approved the rest
    lock (DialogGate)
    {
      var decision = ApprovalPolicy.Decide(toolName, code);
      if (!decision.Ask)
      {
        ClaudePalette.Post(c => c.NoteApproval(true, description ?? shortName, automatic: true));
        return new { approved = true, reason = "" };
      }

      string drawing = "";
      try { drawing = Path.GetFileName(App.DocumentManager.MdiActiveDocument?.Name ?? ""); } catch { }

      string details =
        $"Tool: {shortName}" + (string.IsNullOrEmpty(drawing) ? "" : $"    Drawing: {drawing}") +
        $"\r\nDescription: {(string.IsNullOrWhiteSpace(description) ? "(none given)" : description)}";

      // The new lessons file reads better as Markdown than as one long JSON string
      string? markdown = shortName switch
      {
        "civil3d_lessons_rewrite" => input?["content"]?.ToString(),
        "civil3d_lessons_remove" => RemoveLessonText(input),
        "civil3d_lessons_propose_rule" => "- " + input?["rule"]?.ToString() +
          (input?["why"]?.ToString() is { Length: > 0 } why ? "\r\n\r\nWhy: " + why : ""),
        _ => null,
      };
      string body = code ?? markdown ?? input?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "(no input)";

      var (result, scope) = UiThread.Invoke(() =>
      {
        using var form = new ApprovalForm(heading, details, body, decision.Reason, decision.CanWiden,
          language: code != null ? "csharp" : markdown != null ? "" : "json");
        var answer = App.ShowModalDialog(form);
        return (answer, form.Scope);
      });

      bool approved = result == DialogResult.Yes;
      if (approved) ApprovalPolicy.Grant(scope);
      // Marks the matching step in the palette as approved or denied (a file read's step shows the file)
      var stepText = FileTools.IsReadTool(toolName) ? FileTools.StepText(toolName, input) : description ?? shortName;
      ClaudePalette.Post(c => c.NoteApproval(approved, stepText));

      return approved
        ? new { approved = true, reason = "" }
        : new { approved = false, reason = "The user denied this action in Civil 3D." };
    }
  }

  /// <summary>The first 8 KB of a file, to tell text from binary; null when it doesn't exist or can't be opened.</summary>
  private static byte[]? Head(string path)
  {
    try
    {
      if (!File.Exists(path)) return null;
      using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
      var buffer = new byte[8192];
      int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
      return buffer[..read];
    }
    catch
    {
      return null;
    }
  }

  /// <summary>Files larger than this aren't read for the diff; the dialog shows the new content instead.</summary>
  private const long MaxDiffBytes = 2_000_000;

  /// <summary>
  /// Write or Edit: refused outside the drawing's folders (and for the work folder, .claude and drawing files),
  /// otherwise the approval mode decides; the dialog shows the path and the new content or a diff.
  /// </summary>
  private static object RequestFileWrite(string toolName, JsonObject? input)
  {
    var what = FileTools.StepText(toolName, input);
    var (verdict, why) = FileTools.DecideWrite(toolName, input, FileTools.WriteRoots, ClaudePaths.WorkDir);
    var path = FileTools.TargetPath(toolName, input, ClaudePaths.WorkDir)!;
    // Text only: a native file or another binary kind is refused with where to go instead
    if (verdict != FileTools.Verdict.Deny && FileTools.KindProblem(toolName, path, Head(path), FileTools.Connectors) is { } kindProblem)
      (verdict, why) = (FileTools.Verdict.Deny, kindProblem);
    if (verdict == FileTools.Verdict.Deny)
    {
      ClaudePalette.Post(c => c.NoteApproval(false, what));
      return new { approved = false, reason = why ?? "Not allowed." };
    }

    string? existing = null;
    string? note = null;
    try
    {
      var info = new FileInfo(path);
      if (info.Exists)
      {
        if (info.Length <= MaxDiffBytes) existing = File.ReadAllText(path);
        else { existing = ""; note = "The file is too large to compare; the new content follows."; }
      }
    }
    catch (Exception ex)
    {
      existing = "";
      note = $"The current file couldn't be read ({ex.Message}); the new content follows.";
    }
    var view = FileTools.DescribeWrite(toolName, input, existing);
    if (note != null && toolName == "Write")
      view = view with { Summary = "Replaces the whole file", Body = note + "\r\n\r\n" + (input?["content"]?.ToString() ?? "") };
    var body = view.Body;

    lock (DialogGate)
    {
      var decision = ApprovalPolicy.DecideWrite(view.Risk);
      if (!decision.Ask)
      {
        ClaudePalette.Post(c => c.NoteApproval(true, what, automatic: true));
        return new { approved = true, reason = "" };
      }

      var details = $"File: {path}\r\n{view.Summary}";
      var (result, scope) = UiThread.Invoke(() =>
      {
        using var form = new ApprovalForm(view.Heading, details, body, decision.Reason, decision.CanWiden, language: "");
        var answer = App.ShowModalDialog(form);
        return (answer, form.Scope);
      });

      bool approved = result == DialogResult.Yes;
      if (approved) ApprovalPolicy.Grant(scope);
      ClaudePalette.Post(c => c.NoteApproval(approved, what));
      return approved
        ? new { approved = true, reason = "" }
        : new { approved = false, reason = "The user denied this file change in Civil 3D." };
    }
  }
}

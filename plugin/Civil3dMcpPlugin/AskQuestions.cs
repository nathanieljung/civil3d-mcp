using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>One choice in a question from Claude.</summary>
internal sealed record AskOption(string Label, string Description);

/// <summary>What kind of answer a question wants: a choice (AskUserQuestion), or a typed value (civil3d_ask).</summary>
internal enum AskKind { Choice, Text, Number, StationRange, Pick }

/// <summary>
/// One question from Claude: AskUserQuestion's (always a choice) or civil3d_ask's (typed). <see cref="Unit"/>,
/// <see cref="Min"/> and <see cref="Max"/> are for numbers; <see cref="ObjectType"/> limits a pick ("" = anything).
/// </summary>
internal sealed record AskQuestion(string Text, string Header, IReadOnlyList<AskOption> Options, bool MultiSelect,
  AskKind Kind = AskKind.Choice, string Unit = "", double? Min = null, double? Max = null, string ObjectType = "");

/// <summary>
/// Claude Code's AskUserQuestion tool, answered in the palette (docs/features/interactive-questions.md).
/// Claude Code sends the call to the permission prompt tool (civil3d_approve) with
/// <c>{ questions: [{ question, header, options: [{ label, description }], multiSelect }] }</c>; the
/// answer goes back as the same input plus <c>answers: { "&lt;question text&gt;": "&lt;answer&gt;" }</c>
/// (several choices joined with ", "). Pure JSON work, unit tested.
/// </summary>
internal static partial class AskQuestions
{
  public const string ToolName = "AskUserQuestion";

  /// <summary>The questions in a call's input; empty when there are none (or the input isn't the expected shape).</summary>
  public static List<AskQuestion> Parse(JsonObject? input)
  {
    var list = new List<AskQuestion>();
    if (input?["questions"] is not JsonArray questions) return list;
    foreach (var q in questions.OfType<JsonObject>())
    {
      var text = q["question"]?.ToString()?.Trim() ?? "";
      if (text.Length == 0) continue;
      var options = (q["options"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
        .Select(o => new AskOption(o["label"]?.ToString()?.Trim() ?? "", o["description"]?.ToString()?.Trim() ?? ""))
        .Where(o => o.Label.Length > 0)
        .ToList();
      bool multi = q["multiSelect"] is JsonValue m && m.TryGetValue<bool>(out var b) && b;
      list.Add(new AskQuestion(text, q["header"]?.ToString()?.Trim() ?? "", options, multi));
    }
    return list;
  }

  /// <summary>The call's input with the user's answers added, for Claude Code's <c>updatedInput</c>.</summary>
  public static JsonObject Answered(JsonObject input, IReadOnlyDictionary<string, string> answers)
  {
    var result = (JsonObject)input.DeepClone();
    var map = new JsonObject();
    foreach (var (question, answer) in answers) map[question] = answer;
    result["answers"] = map;
    return result;
  }

  /// <summary>The answer sent for a question the user skipped while answering others.</summary>
  public const string Skipped = "(skipped: use your best judgment and say what you assumed)";

  /// <summary>Several choices as one answer: Claude Code reads them joined with ", ".</summary>
  public static string Join(IEnumerable<string> choices) => string.Join(", ", choices);

  private const string AnsweredPrefix = "Your questions have been answered:";

  /// <summary>
  /// What was answered, from the tool result Claude Code writes ("Your questions have been answered:
  /// "Which surface?"="FG". You can now continue…"), for the step's line in the conversation.
  /// </summary>
  public static string Summary(string? result)
  {
    var text = (result ?? "").Trim();
    if (!text.StartsWith(AnsweredPrefix, StringComparison.Ordinal)) return ConversationFirstLine(text);
    // The first line only (civil3d_ask adds the answers as JSON below it)
    text = text[AnsweredPrefix.Length..].Trim().Split('\n')[0];
    // Claude Code adds a sentence for the model after the answers; keep only the "question"="answer" pairs
    int end = text.LastIndexOf('"');
    if (end > 0) text = text[..(end + 1)];
    return text.Replace("\"=\"", "\" → \"");
  }

  private static string ConversationFirstLine(string text)
  {
    var line = text.Split('\n')[0].Trim();
    return line.Length <= 120 ? line : line[..120] + "…";
  }
}

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>
/// Resuming an earlier palette conversation: point the next message at its Claude Code
/// session and replay its transcript into the palette, so past turns, steps and the
/// step viewer work as if the conversation had never been closed.
/// </summary>
internal static partial class ClaudeSession
{
  /// <summary>The Claude Code session the next message continues (null = new conversation).</summary>
  internal static string? CurrentSessionId => _sessionId;

  /// <summary>Most turns replayed into the palette; older ones are summarized in one line.</summary>
  private const int MaxReplayedTurns = 50;

  /// <summary>
  /// Continue <paramref name="sessionId"/> with the next message and show its past turns.
  /// UI thread. Returns false (with a message in the palette) while Claude is working.
  /// </summary>
  internal static bool ResumeSession(string sessionId, DateTime started, ConversationLog log)
  {
    if (IsRunning)
    {
      log.AppendError("Claude is still working. Wait for it to finish or click Stop.");
      return false;
    }

    _sessionId = sessionId;
    log.AppendInfo($"\n— Resumed conversation from {started:MMM d, h:mm tt} —");

    var path = TranscriptPath(sessionId);
    if (path == null)
    {
      log.AppendInfo("Its earlier messages couldn't be found, but your next message continues it.");
      return true;
    }

    try
    {
      ReplayTranscript(path, log);
    }
    catch (Exception ex)
    {
      log.AppendError($"Couldn't show the earlier messages: {ex.Message}. Your next message still continues the conversation.");
    }
    return true;
  }

  /// <summary>
  /// Claude Code keeps each session at %USERPROFILE%\.claude\projects\&lt;working dir&gt;/&lt;id&gt;.jsonl, with every
  /// character of the working dir that isn't a letter or digit replaced by '-'. If that
  /// folder isn't where we expect, look for the session file in any project folder.
  /// </summary>
  internal static string? TranscriptPath(string sessionId)
  {
    try
    {
      var projects = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
      var folder = Regex.Replace(ClaudePaths.WorkDir, "[^a-zA-Z0-9]", "-");
      var expected = Path.Combine(projects, folder, sessionId + ".jsonl");
      if (File.Exists(expected)) return expected;
      if (!Directory.Exists(projects)) return null;
      return Directory.EnumerateDirectories(projects)
        .Select(d => Path.Combine(d, sessionId + ".jsonl"))
        .FirstOrDefault(File.Exists);
    }
    catch
    {
      return null;
    }
  }

  /// <summary>Draw a transcript's turns into the log: prompts, tool steps with results, and Claude's text.</summary>
  private static void ReplayTranscript(string path, ConversationLog log)
  {
    // Read everything first: a turn is a prompt plus the entries that follow it
    var turns = new List<List<JsonObject>>();
    foreach (var line in File.ReadLines(path))
    {
      if (string.IsNullOrWhiteSpace(line)) continue;
      JsonObject? entry;
      try { entry = JsonNode.Parse(line) as JsonObject; } catch { continue; }
      if (entry == null) continue;

      var type = entry["type"]?.ToString();
      if (type is not ("user" or "assistant")) continue;               // bookkeeping entries
      if (IsTrue(entry["isSidechain"]) || IsTrue(entry["isMeta"])) continue;  // subagents, injected context

      if (type == "user" && PromptText(entry) != null) turns.Add(new List<JsonObject>());
      if (turns.Count > 0) turns[^1].Add(entry);
    }

    if (turns.Count == 0)
    {
      log.AppendInfo("No earlier messages to show.");
      return;
    }
    if (turns.Count > MaxReplayedTurns)
    {
      log.AppendInfo($"({turns.Count - MaxReplayedTurns} earlier tasks not shown)");
      turns = turns.Skip(turns.Count - MaxReplayedTurns).ToList();
    }

    foreach (var turn in turns)
    {
      foreach (var entry in turn) ReplayEntry(entry, log);
      // Features (undo, plan…) can tell a replayed turn from a live one
      if (log.LiveTurn is { } live) live.Data["history.replayed"] = true;
      log.EndTurn();
    }
  }

  private static void ReplayEntry(JsonObject entry, ConversationLog log)
  {
    var content = entry["message"]?["content"];

    if (entry["type"]?.ToString() == "user")
    {
      if (PromptText(entry) is { } prompt)
      {
        log.BeginTurn(prompt);
        return;
      }
      foreach (var item in (content as JsonArray ?? new JsonArray()).OfType<JsonObject>())
      {
        if (item["type"]?.ToString() != "tool_result") continue;
        bool isError = IsTrue(item["is_error"]);
        var result = ClaudeStreamParser.ExtractText(item["content"]);
        if (result.Length > ClaudeStreamParser.MaxResultChars) result = result[..ClaudeStreamParser.MaxResultChars] + "\n… (truncated)";
        log.AppendToolResult(item["tool_use_id"]?.ToString(), result, isError);
      }
      return;
    }

    // Claude Code writes one assistant entry per content block; thinking isn't replayed
    foreach (var item in (content as JsonArray ?? new JsonArray()).OfType<JsonObject>())
    {
      switch (item["type"]?.ToString())
      {
        case "text":
          var text = item["text"]?.ToString()?.Trim();
          if (!string.IsNullOrEmpty(text)) log.AppendAssistant(text);
          break;
        case "tool_use":
          var name = item["name"]?.ToString() ?? "tool";
          var input = item["input"]?.DeepClone() as JsonObject;
          log.AppendToolCall(name, DescribeToolUse(name, input), item["id"]?.ToString(), input);
          break;
      }
    }
  }

  /// <summary>
  /// The prompt a user entry starts a turn with, or null for tool results and other
  /// non-prompt entries. Prompts the palette built with extra context (step questions,
  /// selected objects) show their first line.
  /// </summary>
  private static string? PromptText(JsonObject entry)
  {
    var content = entry["message"]?["content"];
    string? text = content switch
    {
      JsonValue v => v.ToString(),
      JsonArray a when a.OfType<JsonObject>().All(o => o["type"]?.ToString() != "tool_result") =>
        string.Join("\n", a.OfType<JsonObject>().Where(o => o["type"]?.ToString() == "text").Select(o => o["text"]?.ToString())),
      _ => null,
    };
    text = text?.Trim();
    if (string.IsNullOrEmpty(text) || text.StartsWith("[Request interrupted", StringComparison.Ordinal)) return null;
    // Attached files and pictures: their names, like the markers shown when the message was sent
    if (content is JsonArray blocks && FileAttachments.MarkersFromContent(blocks) is { Length: > 0 } markers) text = markers + " " + text;

    var lines = text.Replace("\r\n", "\n").Split('\n');
    var first = lines[0].Trim();
    if (first.Length > 200) first = first[..200].TrimEnd() + "…";
    else if (lines.Length > 1) first += " …";
    return first;
  }

  private static bool IsTrue(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}

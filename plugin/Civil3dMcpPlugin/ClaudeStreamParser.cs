using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>
/// Where the parser sends what Claude is doing. The palette implements this in
/// Civil 3D; tests record the calls. Calls arrive on the output reader thread.
/// </summary>
internal interface IClaudeOutput
{
  void Info(string text);
  void Error(string text);
  void Assistant(string text);

  /// <summary>A tool call, shown as a step. <paramref name="id"/> matches its later <see cref="ToolResult"/>.</summary>
  void ToolCall(string name, string summary, string? id, JsonObject? input);

  /// <summary>A tool's result (capped at <see cref="ClaudeStreamParser.MaxResultChars"/>).</summary>
  void ToolResult(string? id, string result, bool isError);

  /// <summary>The line that ends a successful turn, e.g. "done in 4.2s · 12.3k tokens".</summary>
  void Footer(string text);

  void BeginThinking();
  void AppendThinking(string delta);
  void EndThinking();
  void ThinkingBlock(string text);

  void TextDelta(string delta);
  void EndText();

  void Activity(string? activity);
  void Tokens(int tokens);
}

/// <summary>
/// Turns Claude Code's stream-json output (with --include-partial-messages) into
/// palette updates: live thinking and text, tool calls and results, token counts and
/// errors. One parser per turn. Has no AutoCAD dependency, so it can be unit tested.
/// </summary>
internal sealed class ClaudeStreamParser
{
  /// <summary>Results kept for the step viewer are capped so a huge query result can't bloat the palette.</summary>
  public const int MaxResultChars = 200_000;

  private readonly IClaudeOutput _output;
  private readonly IReadOnlyList<ConnectorInfo> _enabledConnectors;
  private readonly IReadOnlyList<SkillInfo> _enabledSkills;

  // Messages already shown live through stream events; their final "assistant" copy is skipped
  private readonly HashSet<string> _streamedMessages = new();
  private readonly Dictionary<int, StreamBlock> _openBlocks = new();
  private int _tokensBeforeMessage;
  private int _messageTokens;
  private int _messageEstimate;

  private sealed class StreamBlock
  {
    public required string Type;
    public string? ToolName;
    public string? ToolUseId;
    public readonly StringBuilder Json = new();
  }

  private static readonly System.Text.RegularExpressions.Regex LocalCommandOutput =
    new(@"<local-command-stdout>(.*?)</local-command-stdout>", System.Text.RegularExpressions.RegexOptions.Singleline);

  public ClaudeStreamParser(
    IClaudeOutput output,
    IReadOnlyList<ConnectorInfo>? enabledConnectors = null,
    IReadOnlyList<SkillInfo>? enabledSkills = null)
  {
    _output = output;
    _enabledConnectors = enabledConnectors ?? Array.Empty<ConnectorInfo>();
    _enabledSkills = enabledSkills ?? Array.Empty<SkillInfo>();
  }

  /// <summary>Every parsed event, before the parser handles it (palette features' OnEvent).</summary>
  public Action<JsonObject>? EventReceived { get; init; }

  /// <summary>
  /// The skills the session could see, from the init event. Only raised when no skills are
  /// turned on: with some on, the others are hidden, so the list would be incomplete.
  /// </summary>
  public Action<IReadOnlyList<string>>? SkillsSeen { get; init; }

  /// <summary>
  /// MCP servers in the init event that the palette didn't turn on (only civil3d and the enabled
  /// connectors should load). The session ends the turn before any of their tools can run.
  /// </summary>
  public Action<IReadOnlyList<string>>? UnexpectedServers { get; init; }

  /// <summary>Extra footer parts from the result event (palette features' FooterNote).</summary>
  public Func<JsonObject, IEnumerable<string?>>? FooterNotes { get; init; }

  /// <summary>Session id from the init or result event, for --resume on the next turn.</summary>
  public string? SessionId { get; private set; }

  /// <summary>Output tokens so far this turn (estimated while a message streams).</summary>
  public int TurnTokens => _tokensBeforeMessage + Math.Max(_messageTokens, _messageEstimate);

  /// <summary>Handle one line of stream-json. Returns true for the final result event.</summary>
  public bool HandleLine(string line)
  {
    if (string.IsNullOrWhiteSpace(line)) return false;

    JsonObject? evt;
    try { evt = JsonNode.Parse(line) as JsonObject; }
    catch { return false; }
    if (evt == null) return false;

    EventReceived?.Invoke(evt);

    switch (evt["type"]?.ToString())
    {
      case "system" when evt["subtype"]?.ToString() == "init":
        HandleInit(evt);
        return false;

      case "stream_event":
        // Ignore subagent streams; only the main conversation is shown
        if (evt["parent_tool_use_id"] is JsonValue) return false;
        if (evt["event"] is JsonObject streamEvent) HandleStreamEvent(streamEvent);
        return false;

      case "assistant":
        HandleAssistant(evt);
        return false;

      case "user":
        // A slash command Claude Code ran itself (such as /compact) reports in a plain text message
        if (evt["message"]?["content"] is JsonValue plain && plain.TryGetValue<string>(out var plainText)
            && LocalCommandOutput.Match(plainText) is { Success: true } local
            && local.Groups[1].Value.Trim() is { Length: > 0 } commandOutput)
        {
          _output.Info(commandOutput);
          return false;
        }
        // Every result goes to its step: status and timing in the palette, full text in the step viewer
        foreach (var item in Content(evt))
        {
          if (item["type"]?.ToString() != "tool_result") continue;
          var result = ExtractText(item["content"]);
          if (result.Length > MaxResultChars) result = result[..MaxResultChars] + "\n… (truncated)";
          _output.ToolResult(item["tool_use_id"]?.ToString(), result, IsTrue(item["is_error"]));
        }
        return false;

      case "result":
        HandleResult(evt);
        return true;
    }
    return false;
  }

  private void HandleInit(JsonObject evt)
  {
    if (evt["session_id"]?.ToString() is { Length: > 0 } sid) SessionId = sid;

    var servers = (evt["mcp_servers"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
    string? StatusOf(string name) => servers.FirstOrDefault(s => s["name"]?.ToString() == name)?["status"]?.ToString();

    // Learn how many tools each loaded connector has, to show its context cost in the Connectors menu
    if (_enabledConnectors.Count > 0 && evt["tools"] is JsonArray tools)
      ConnectorCatalog.RecordToolCounts(tools.Select(t => t?.ToString()).OfType<string>(), _enabledConnectors);

    var status = StatusOf(ToolNames.Civil3dServer);
    if (status != "connected")
    {
      _output.Error($"Civil 3D MCP server status: {status ?? "not found"}. Check the server path and that Node.js is installed.");
    }

    // Report connectors that were turned on in the palette but can't be used
    foreach (var connector in _enabledConnectors)
    {
      var problem = StatusOf(connector.Name) switch
      {
        "connected" or "pending" => null,
        "needs-auth" => "needs you to sign in. Connect it in Claude Desktop or claude.ai, then click Refresh in the Connectors menu.",
        null => "did not load.",
        var other => $"status is {other}.",
      };
      if (problem != null) _output.Error($"Connector {connector.DisplayName} {problem}");
    }

    var expected = new HashSet<string>(_enabledConnectors.Select(c => c.Name).Append(ToolNames.Civil3dServer), StringComparer.Ordinal);
    var unexpected = servers
      .Where(s => s["name"]?.ToString() is { } n && !expected.Contains(n) && s["status"]?.ToString() is "connected" or "pending")
      .Select(s => s["name"]!.ToString()).ToList();
    if (unexpected.Count > 0) UnexpectedServers?.Invoke(unexpected);

    // Every skill this session could see keeps the Skills menu current (including built-in ones)
    var sessionSkills = (evt["skills"] as JsonArray)?.Select(n => n?.ToString()).OfType<string>().ToList() ?? new List<string>();
    if (_enabledSkills.Count == 0) SkillsSeen?.Invoke(sessionSkills);
    foreach (var skill in _enabledSkills.Where(s => !sessionSkills.Contains(s.Name)))
    {
      _output.Error($"Skill {skill.Name} was not found. Check the Skills menu (Refresh list).");
    }
  }

  private void HandleAssistant(JsonObject evt)
  {
    var messageId = evt["message"]?["id"]?.ToString();
    if (messageId != null && _streamedMessages.Contains(messageId)) return;

    // Not streamed (older CLI, or partial messages unavailable): show whole blocks
    foreach (var item in Content(evt))
    {
      switch (item["type"]?.ToString())
      {
        case "thinking":
          _output.ThinkingBlock(item["thinking"]?.ToString() ?? "");
          break;
        case "redacted_thinking":
          _output.ThinkingBlock("");
          break;
        case "text":
          var text = item["text"]?.ToString()?.Trim();
          if (!string.IsNullOrEmpty(text)) _output.Assistant(text);
          break;
        case "tool_use":
          var name = item["name"]?.ToString() ?? "tool";
          var input = item["input"]?.DeepClone() as JsonObject;
          _output.ToolCall(name, DescribeToolUse(name, input), item["id"]?.ToString(), input);
          break;
      }
    }
  }

  private void HandleResult(JsonObject evt)
  {
    if (evt["session_id"]?.ToString() is { Length: > 0 } sid) SessionId = sid;
    var subtype = evt["subtype"]?.ToString();
    if (IsTrue(evt["is_error"]) || subtype != "success")
    {
      var detail = evt["result"]?.ToString();
      _output.Error($"Claude stopped: {(string.IsNullOrWhiteSpace(detail) ? subtype : detail)}");
    }
    else if (evt["duration_ms"] is JsonValue d && d.TryGetValue<double>(out var ms))
    {
      // Features may add to the footer, e.g. "done in 4.2s · 12.3k tokens · $0.04"
      var parts = new List<string> { $"done in {ms / 1000:0.0}s" };
      if (FooterNotes != null) parts.AddRange(FooterNotes(evt).Where(n => !string.IsNullOrEmpty(n))!);
      _output.Footer(string.Join(" · ", parts));
    }
  }

  /// <summary>Handle one Anthropic streaming event so thinking and replies show live.</summary>
  private void HandleStreamEvent(JsonObject e)
  {
    switch (e["type"]?.ToString())
    {
      case "message_start":
        if (e["message"]?["id"]?.ToString() is { Length: > 0 } id) _streamedMessages.Add(id);
        _tokensBeforeMessage += Math.Max(_messageTokens, _messageEstimate);
        _messageTokens = _messageEstimate = 0;
        _openBlocks.Clear();
        _output.Activity(null);
        break;

      case "content_block_start":
      {
        if (e["content_block"] is not JsonObject block) break;
        var type = block["type"]?.ToString() ?? "";
        _openBlocks[Index(e)] = new StreamBlock { Type = type, ToolName = block["name"]?.ToString(), ToolUseId = block["id"]?.ToString() };
        switch (type)
        {
          case "thinking":
          case "redacted_thinking":
            _output.BeginThinking();
            break;
          case "tool_use":
            _output.Activity($"Preparing {ToolNames.Short(block["name"]?.ToString() ?? "tool")}");
            break;
        }
        break;
      }

      case "content_block_delta":
      {
        if (e["delta"] is not JsonObject delta) break;
        switch (delta["type"]?.ToString())
        {
          case "thinking_delta":
            if (delta["estimated_tokens"] is JsonValue est && est.TryGetValue<int>(out var n)) _messageEstimate += n;
            var thinking = delta["thinking"]?.ToString() ?? "";
            _messageEstimate += thinking.Length / 4;
            _output.AppendThinking(thinking);
            _output.Tokens(TurnTokens);
            break;
          case "text_delta":
            var text = delta["text"]?.ToString() ?? "";
            _messageEstimate += text.Length / 4;
            _output.TextDelta(text);
            _output.Tokens(TurnTokens);
            break;
          case "input_json_delta":
            if (_openBlocks.TryGetValue(Index(e), out var open)) open.Json.Append(delta["partial_json"]?.ToString());
            break;
        }
        break;
      }

      case "content_block_stop":
      {
        if (!_openBlocks.Remove(Index(e), out var block)) break;
        switch (block.Type)
        {
          case "thinking":
          case "redacted_thinking":
            _output.EndThinking();
            break;
          case "text":
            _output.EndText();
            break;
          case "tool_use":
            JsonObject? input = null;
            try { input = block.Json.Length > 0 ? JsonNode.Parse(block.Json.ToString()) as JsonObject : null; } catch { }
            var name = block.ToolName ?? "tool";
            _output.ToolCall(name, DescribeToolUse(name, input), block.ToolUseId, input);
            _output.Activity($"Running {ToolNames.Short(name)}");
            break;
        }
        break;
      }

      case "message_delta":
        if (e["usage"]?["output_tokens"] is JsonValue v && v.TryGetValue<int>(out var tokens))
        {
          _messageTokens = tokens;
          _output.Tokens(TurnTokens);
        }
        break;
    }
  }

  /// <summary>The step title for a tool call, e.g. "→ civil3d_query: List surfaces".</summary>
  internal static string DescribeToolUse(string name, JsonObject? input)
  {
    var shortName = ToolNames.Short(name);
    string? detail = input?["description"]?.ToString();
    if (detail == null && shortName is "civil3d_skills" or "civil3d_lessons")
    {
      detail = string.Join(" ", new[] { input?["action"]?.ToString(), input?["skillName"]?.ToString(), input?["query"]?.ToString(), input?["topic"]?.ToString() }
        .Where(s => !string.IsNullOrEmpty(s)));
    }
    if (string.IsNullOrWhiteSpace(detail) && input?["code"]?.ToString() is { } code)
    {
      detail = TitleFromCode(code, shortName == "civil3d_execute" ? "Change" : "Query");
    }
    return string.IsNullOrWhiteSpace(detail) ? $"→ {shortName}" : $"→ {shortName}: {detail}";
  }

  /// <summary>
  /// A step title for code sent without a description: its first // comment, or else
  /// the first statement that does something, e.g. "Query: CivilDoc.GetSurfaceIds()".
  /// </summary>
  internal static string TitleFromCode(string code, string kind)
  {
    var lines = code.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    var comment = lines.FirstOrDefault(l => l.StartsWith("//"))?.TrimStart('/', ' ');
    if (!string.IsNullOrWhiteSpace(comment)) return Shorten(comment);

    // Skip declarations of empty collections and braces: they say nothing about what the code does
    var statement = lines.FirstOrDefault(l =>
      l is not ("{" or "}") &&
      !Regex.IsMatch(l, @"^(var|[\w<>\[\],\s]+)\s+\w+\s*=\s*new\s+[\w<>\[\],\s]*\(\s*\)\s*;$"));
    return statement == null ? kind : $"{kind}: {Shorten(statement.TrimEnd(';', '{', ' '))}";

    static string Shorten(string s) => s.Length <= 60 ? s : s[..60].TrimEnd() + "…";
  }

  /// <summary>The text of a tool result's content (a string or a list of text blocks).</summary>
  internal static string ExtractText(JsonNode? content) => content switch
  {
    JsonValue v => v.ToString(),
    JsonArray a => string.Join("\n", a.OfType<JsonObject>().Select(o => o["text"]?.ToString()).Where(t => t != null)),
    _ => content?.ToJsonString() ?? "",
  };

  internal static string Tail(string text, int max) =>
    text.Length <= max ? text : "…" + text[^max..];

  private static bool IsTrue(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;

  private static int Index(JsonObject e) =>
    e["index"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;

  private static IEnumerable<JsonObject> Content(JsonObject evt) =>
    (evt["message"]?["content"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
}

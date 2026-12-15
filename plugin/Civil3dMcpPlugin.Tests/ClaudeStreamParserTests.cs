using System.Text.Json.Nodes;
using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

/// <summary>Records parser output as readable strings, e.g. "TextDelta:Hello".</summary>
internal sealed class RecordingOutput : IClaudeOutput
{
  public List<string> Calls { get; } = new();
  public List<int> TokenCounts { get; } = new();
  public List<(string Name, string? Id, JsonObject? Input)> ToolCalls { get; } = new();
  public List<(string? Id, string Result, bool IsError)> ToolResults { get; } = new();

  public IEnumerable<string> Without(params string[] prefixes) =>
    Calls.Where(c => !prefixes.Any(p => c.StartsWith(p, StringComparison.Ordinal)));

  public void Info(string text) => Calls.Add("Info:" + text);
  public void Error(string text) => Calls.Add("Error:" + text);
  public void ToolCall(string name, string summary, string? id, JsonObject? input)
  {
    Calls.Add("Tool:" + summary);
    ToolCalls.Add((name, id, input));
  }
  public void ToolResult(string? id, string result, bool isError)
  {
    Calls.Add($"Result:{id}:{(isError ? "error" : "ok")}");
    ToolResults.Add((id, result, isError));
  }
  public void Footer(string text) => Calls.Add("Footer:" + text);
  public void Assistant(string text) => Calls.Add("Assistant:" + text);
  public void BeginThinking() => Calls.Add("BeginThinking");
  public void AppendThinking(string delta) => Calls.Add("AppendThinking:" + delta);
  public void EndThinking() => Calls.Add("EndThinking");
  public void ThinkingBlock(string text) => Calls.Add("ThinkingBlock:" + text);
  public void TextDelta(string delta) => Calls.Add("TextDelta:" + delta);
  public void EndText() => Calls.Add("EndText");
  public void Activity(string? activity) => Calls.Add("Activity:" + (activity ?? "(none)"));
  public void Tokens(int tokens) => TokenCounts.Add(tokens);
}

public class ClaudeStreamParserTests
{
  private readonly RecordingOutput _out = new();

  private ClaudeStreamParser Parser(params ConnectorInfo[] connectors) => new(_out, connectors);

  private static JsonObject? Json(string json) => JsonNode.Parse(json) as JsonObject;

  private static void Feed(ClaudeStreamParser parser, params string[] lines)
  {
    foreach (var line in lines) parser.HandleLine(line);
  }

  // ---- Event builders (shapes taken from Claude Code 2.1 stream-json output) ----

  private static string Stream(string evt, string? parentToolUseId = null) =>
    $$"""{"type":"stream_event","event":{{evt}},"session_id":"s1","parent_tool_use_id":{{(parentToolUseId == null ? "null" : $"\"{parentToolUseId}\"")}}}""";

  private static string MessageStart(string id) =>
    Stream("{\"type\":\"message_start\",\"message\":{\"id\":\"" + id + "\",\"type\":\"message\",\"role\":\"assistant\",\"content\":[]}}");

  private static string BlockStart(int index, string block) =>
    Stream($$"""{"type":"content_block_start","index":{{index}},"content_block":{{block}}}""");

  private static string Delta(int index, string delta) =>
    Stream($$"""{"type":"content_block_delta","index":{{index}},"delta":{{delta}}}""");

  private static string BlockStop(int index) =>
    Stream($$"""{"type":"content_block_stop","index":{{index}}}""");

  private static string MessageDelta(int outputTokens) =>
    Stream("""{"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":""" + outputTokens + "}}");

  private static string Assistant(string id, string content) =>
    $$"""{"type":"assistant","message":{"id":"{{id}}","type":"message","role":"assistant","content":[{{content}}]},"session_id":"s1","parent_tool_use_id":null}""";

  private static string Init(string servers) =>
    $$"""{"type":"system","subtype":"init","session_id":"sess-42","tools":[],"mcp_servers":[{{servers}}]}""";

  // ---- init ----

  [Fact]
  public void Init_ReportsServersThatWereNotTurnedOn()
  {
    IReadOnlyList<string>? unexpected = null;
    var m365 = new ConnectorInfo("claude.ai Microsoft 365", "https://microsoft365.mcp.claude.com/mcp", "connected");
    var parser = new ClaudeStreamParser(_out, new[] { m365 }) { UnexpectedServers = n => unexpected = n };
    parser.HandleLine(Init("""{"name":"civil3d","status":"connected"},{"name":"claude.ai Microsoft 365","status":"connected"},{"name":"onenote","status":"pending"},{"name":"bluebeam","status":"failed"}"""));
    // A server that failed to start has no tools, so only onenote counts
    Assert.Equal(new[] { "onenote" }, unexpected);
  }

  [Fact]
  public void Init_ExpectedServersOnly_ReportsNothing()
  {
    bool called = false;
    var parser = new ClaudeStreamParser(_out) { UnexpectedServers = _ => called = true };
    parser.HandleLine(Init("""{"name":"civil3d","status":"connected"}"""));
    Assert.False(called);
  }

  [Fact]
  public void Init_RecordsTheSessionId()
  {
    var parser = Parser();
    parser.HandleLine(Init("""{"name":"civil3d","status":"connected"}"""));
    Assert.Equal("sess-42", parser.SessionId);
    Assert.Empty(_out.Calls);
  }

  [Theory]
  [InlineData("""{"name":"civil3d","status":"failed"}""", "Civil 3D MCP server status: failed.")]
  [InlineData("", "Civil 3D MCP server status: not found.")]
  public void Init_ReportsACivil3dServerThatIsNotConnected(string servers, string expected)
  {
    Parser().HandleLine(Init(servers));
    Assert.StartsWith("Error:" + expected, Assert.Single(_out.Calls));
  }

  [Fact]
  public void Init_ReportsEnabledConnectorsThatCannotBeUsed()
  {
    var parser = Parser(
      new ConnectorInfo("claude.ai Microsoft 365", "https://m365/mcp", "connected"),
      new ConnectorInfo("claude.ai Google Drive", "https://drive/mcp", "connected"),
      new ConnectorInfo("claude.ai Box", "https://box/mcp", "connected"),
      new ConnectorInfo("bluebeam", "python s.py", "connected"));

    parser.HandleLine(Init("""
      {"name":"civil3d","status":"connected"},
      {"name":"claude.ai Microsoft 365","status":"connected"},
      {"name":"claude.ai Google Drive","status":"needs-auth"},
      {"name":"bluebeam","status":"pending"}
      """));

    Assert.Equal(2, _out.Calls.Count);
    Assert.StartsWith("Error:Connector Google Drive needs you to sign in.", _out.Calls[0]);
    Assert.Equal("Error:Connector Box did not load.", _out.Calls[1]);
  }

  [Fact]
  public void Init_ReportsSkillsTheSessionCouldSee_WhenNoneAreTurnedOn()
  {
    IReadOnlyList<string>? seen = null;
    var parser = new ClaudeStreamParser(_out) { SkillsSeen = s => seen = s };
    parser.HandleLine("""{"type":"system","subtype":"init","session_id":"s","mcp_servers":[{"name":"civil3d","status":"connected"}],"skills":["pdf","anthropic-skills:docx"]}""");
    Assert.Equal(new[] { "pdf", "anthropic-skills:docx" }, seen);
  }

  [Fact]
  public void Init_DoesNotReportSkills_WhenSomeAreTurnedOn()
  {
    // With skills turned on the others are hidden, so the session's list is incomplete
    bool called = false;
    var parser = new ClaudeStreamParser(_out, null, new[] { new SkillInfo("pdf", SkillInfo.User, null, false) })
    {
      SkillsSeen = _ => called = true,
    };
    parser.HandleLine("""{"type":"system","subtype":"init","session_id":"s","mcp_servers":[{"name":"civil3d","status":"connected"}],"skills":["pdf"]}""");
    Assert.False(called);
    Assert.Empty(_out.Calls);
  }

  [Fact]
  public void Init_ReportsTurnedOnSkillsThatTheSessionDoesNotHave()
  {
    var parser = new ClaudeStreamParser(_out, null, new[]
    {
      new SkillInfo("pdf", SkillInfo.User, null, false),
      new SkillInfo("gone", SkillInfo.User, null, false),
    });
    parser.HandleLine("""{"type":"system","subtype":"init","session_id":"s","mcp_servers":[{"name":"civil3d","status":"connected"}],"skills":["pdf"]}""");
    Assert.Equal("Error:Skill gone was not found. Check the Skills menu (Refresh list).", Assert.Single(_out.Calls));
  }

  // ---- feature hooks ----

  [Fact]
  public void EventReceived_GetsEveryParsedEvent_BeforeItIsHandled()
  {
    var types = new List<string?>();
    var parser = new ClaudeStreamParser(_out) { EventReceived = e => types.Add(e["type"]?.ToString()) };
    Feed(parser,
      "not json",
      "",
      MessageStart("m1"),
      """{"type":"rate_limit_event"}""",
      """{"type":"result","subtype":"success","is_error":false,"duration_ms":10,"session_id":"s"}""");
    Assert.Equal(new[] { "stream_event", "rate_limit_event", "result" }, types);
  }

  // ---- streamed thinking and text ----

  [Fact]
  public void StreamedThinking_BeginsAppendsAndEnds()
  {
    Feed(Parser(),
      MessageStart("m1"),
      BlockStart(0, """{"type":"thinking","thinking":"","signature":""}"""),
      Delta(0, """{"type":"thinking_delta","thinking":"Checking the surface list.","estimated_tokens":null}"""),
      Delta(0, """{"type":"signature_delta","signature":"abc"}"""),
      BlockStop(0));

    Assert.Equal(new[]
    {
      "Activity:(none)", "BeginThinking", "AppendThinking:Checking the surface list.", "EndThinking",
    }, _out.Calls);
  }

  [Fact]
  public void StreamedThinking_WithOmittedText_StillShowsTheThinkingBlock()
  {
    // Current models send empty thinking text plus a token estimate
    var parser = Parser();
    Feed(parser,
      MessageStart("m1"),
      BlockStart(0, """{"type":"thinking","thinking":"","signature":""}"""),
      Delta(0, """{"type":"thinking_delta","thinking":"","estimated_tokens":50}"""),
      BlockStop(0));

    Assert.Contains("BeginThinking", _out.Calls);
    Assert.Contains("EndThinking", _out.Calls);
    Assert.Equal(50, parser.TurnTokens);
  }

  [Fact]
  public void RedactedThinking_IsShownAsAThinkingBlock()
  {
    Feed(Parser(),
      MessageStart("m1"),
      BlockStart(0, """{"type":"redacted_thinking","data":"xyz"}"""),
      BlockStop(0));

    Assert.Equal(new[] { "BeginThinking", "EndThinking" }, _out.Without("Activity"));
  }

  [Fact]
  public void StreamedText_ArrivesInOrder_ThenEnds()
  {
    Feed(Parser(),
      MessageStart("m1"),
      BlockStart(0, """{"type":"text","text":""}"""),
      Delta(0, """{"type":"text_delta","text":"There are "}"""),
      Delta(0, """{"type":"text_delta","text":"3 surfaces."}"""),
      BlockStop(0));

    Assert.Equal(new[] { "TextDelta:There are ", "TextDelta:3 surfaces.", "EndText" }, _out.Without("Activity"));
  }

  [Fact]
  public void FinalAssistantMessage_IsSkipped_WhenItWasAlreadyStreamed()
  {
    Feed(Parser(),
      MessageStart("m1"),
      BlockStart(0, """{"type":"text","text":""}"""),
      Delta(0, """{"type":"text_delta","text":"Hi"}"""),
      Assistant("m1", """{"type":"text","text":"Hi"}"""),
      BlockStop(0));

    Assert.DoesNotContain(_out.Calls, c => c.StartsWith("Assistant:"));
    Assert.Single(_out.Calls, c => c.StartsWith("TextDelta:"));
  }

  [Fact]
  public void AssistantMessage_IsShownWhole_WhenItWasNotStreamed()
  {
    Parser().HandleLine(Assistant("m9", """
      {"type":"thinking","thinking":"Let me look.","signature":"s"},
      {"type":"text","text":"  Two alignments.  "},
      {"type":"tool_use","id":"t1","name":"mcp__civil3d__civil3d_query","input":{"description":"List alignments","code":"return 1;"}}
      """));

    Assert.Equal(new[]
    {
      "ThinkingBlock:Let me look.",
      "Assistant:Two alignments.",
      "Tool:→ civil3d_query: List alignments",
    }, _out.Calls);
  }

  [Fact]
  public void SubagentStreamEvents_AreIgnored()
  {
    Feed(Parser(),
      Stream("""{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""", parentToolUseId: "toolu_1"),
      Stream("""{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"sub"}}""", parentToolUseId: "toolu_1"));

    Assert.Empty(_out.Calls);
  }

  // ---- tool calls ----

  [Fact]
  public void StreamedToolUse_JoinsPartialJson_AndShowsTheToolWithItsDescription()
  {
    Feed(Parser(),
      MessageStart("m1"),
      BlockStart(1, """{"type":"tool_use","id":"t1","name":"mcp__civil3d__civil3d_execute","input":{}}"""),
      Delta(1, """{"type":"input_json_delta","partial_json":"{\"descrip"}"""),
      Delta(1, """{"type":"input_json_delta","partial_json":"tion\":\"Add 4 COGO points\",\"code\":\"x\"}"}"""),
      BlockStop(1));

    Assert.Equal(new[]
    {
      "Activity:(none)",
      "Activity:Preparing civil3d_execute",
      "Tool:→ civil3d_execute: Add 4 COGO points",
      "Activity:Running civil3d_execute",
    }, _out.Calls);

    // The step keeps its id (to match the result) and the full input (for the step viewer)
    var call = Assert.Single(_out.ToolCalls);
    Assert.Equal("mcp__civil3d__civil3d_execute", call.Name);
    Assert.Equal("t1", call.Id);
    Assert.Equal("x", call.Input!["code"]!.ToString());
  }

  [Fact]
  public void WholeToolUse_KeepsItsIdAndACopyOfItsInput()
  {
    Parser().HandleLine(Assistant("m9", """
      {"type":"tool_use","id":"t7","name":"mcp__civil3d__civil3d_query","input":{"description":"List surfaces","code":"return 1;"}}
      """));
    var call = Assert.Single(_out.ToolCalls);
    Assert.Equal("t7", call.Id);
    Assert.Null(call.Input!.Parent); // detached from the event, so the palette can keep it
    Assert.Equal("return 1;", call.Input["code"]!.ToString());
  }

  [Fact]
  public void ConnectorToolUse_GetsAReadableName()
  {
    Feed(Parser(),
      MessageStart("m1"),
      BlockStart(0, """{"type":"tool_use","id":"t1","name":"mcp__claude_ai_Microsoft_365__outlook_email_search","input":{}}"""),
      Delta(0, """{"type":"input_json_delta","partial_json":"{\"query\":\"survey\"}"}"""),
      BlockStop(0));

    Assert.Contains("Tool:→ Microsoft 365: outlook_email_search", _out.Calls);
  }

  [Fact]
  public void ToolUse_WithBrokenJson_StillShowsTheTool()
  {
    Feed(Parser(),
      MessageStart("m1"),
      BlockStart(0, """{"type":"tool_use","id":"t1","name":"mcp__civil3d__civil3d_query","input":{}}"""),
      Delta(0, """{"type":"input_json_delta","partial_json":"{\"descr"}"""),
      BlockStop(0));

    Assert.Contains("Tool:→ civil3d_query", _out.Calls);
  }

  [Theory]
  [InlineData("""{"action":"get","skillName":"surface_volume"}""", "→ civil3d_skills: get surface_volume")]
  [InlineData("""{"action":"search","query":"profile"}""", "→ civil3d_skills: search profile")]
  [InlineData("""{"action":"list"}""", "→ civil3d_skills: list")]
  public void DescribeToolUse_SummarizesSkillsCalls(string input, string expected)
  {
    var json = System.Text.Json.Nodes.JsonNode.Parse(input) as System.Text.Json.Nodes.JsonObject;
    Assert.Equal(expected, ClaudeStreamParser.DescribeToolUse("mcp__civil3d__civil3d_skills", json));
  }

  [Fact]
  public void DescribeToolUse_PrefersTheDescription_ThenTheCode()
  {
    const string tool = "mcp__civil3d__civil3d_execute";
    Assert.Equal("→ civil3d_execute: Add volume label",
      ClaudeStreamParser.DescribeToolUse(tool, Json("""{"description":"Add volume label","code":"// Count points"}""")));
    Assert.Equal("→ civil3d_execute: Count points",
      ClaudeStreamParser.DescribeToolUse(tool, Json("""{"code":"// Count points\nreturn 1;"}""")));
    Assert.Equal("→ civil3d_execute", ClaudeStreamParser.DescribeToolUse(tool, null));
  }

  [Theory]
  [InlineData("// List the surfaces\nreturn CivilDoc.GetSurfaceIds();", "Query", "List the surfaces")]
  [InlineData("var names = new List<string>();\nforeach (var id in CivilDoc.GetSurfaceIds()) {\n}", "Query", "Query: foreach (var id in CivilDoc.GetSurfaceIds())")]
  [InlineData("{\n}", "Change", "Change")]
  [InlineData("", "Query", "Query")]
  public void TitleFromCode_UsesTheFirstCommentOrMeaningfulStatement(string code, string kind, string expected)
  {
    Assert.Equal(expected, ClaudeStreamParser.TitleFromCode(code, kind));
  }

  [Fact]
  public void TitleFromCode_ShortensLongTitles()
  {
    var title = ClaudeStreamParser.TitleFromCode("// " + new string('x', 100), "Query");
    Assert.Equal(61, title.Length);
    Assert.EndsWith("…", title);
  }

  [Fact]
  public void DescribeToolUse_UsesChangeForExecute_AndQueryOtherwise()
  {
    var input = Json("""{"code":"CivilDoc.Styles.Dump();"}""");
    Assert.Equal("→ civil3d_execute: Change: CivilDoc.Styles.Dump()", ClaudeStreamParser.DescribeToolUse("mcp__civil3d__civil3d_execute", input));
    Assert.Equal("→ civil3d_query: Query: CivilDoc.Styles.Dump()", ClaudeStreamParser.DescribeToolUse("mcp__civil3d__civil3d_query", input));
  }

  [Fact]
  public void ToolErrors_GoToTheirStep()
  {
    Parser().HandleLine("""
      {"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","is_error":true,"content":[{"type":"text","text":"CS0103: The name 'foo' does not exist"}]}]}}
      """);
    var result = Assert.Single(_out.ToolResults);
    Assert.Equal(("t1", "CS0103: The name 'foo' does not exist", true), result);
  }

  [Fact]
  public void SuccessfulToolResults_GoToTheirStep()
  {
    Parser().HandleLine("""
      {"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","content":"ok"},{"type":"text","text":"ignored"}]}}
      """);
    Assert.Equal(new[] { "Result:t1:ok" }, _out.Calls);
    Assert.Equal("ok", _out.ToolResults[0].Result);
  }

  [Fact]
  public void HugeToolResults_AreTruncated()
  {
    var big = new string('a', ClaudeStreamParser.MaxResultChars + 10);
    Parser().HandleLine($$$"""{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","content":"{{{big}}}"}]}}""");
    var result = _out.ToolResults.Single().Result;
    Assert.StartsWith(new string('a', ClaudeStreamParser.MaxResultChars), result);
    Assert.EndsWith("… (truncated)", result);
  }

  // ---- tokens ----

  [Fact]
  public void Tokens_UseReportedUsage_AndAddUpAcrossMessages()
  {
    var parser = Parser();
    Feed(parser,
      MessageStart("m1"),
      BlockStart(0, """{"type":"text","text":""}"""),
      Delta(0, """{"type":"text_delta","text":"12345678"}"""), // estimate: 2 tokens
      MessageDelta(120));
    Assert.Equal(120, parser.TurnTokens);

    Feed(parser, MessageStart("m2"), MessageDelta(30));
    Assert.Equal(150, parser.TurnTokens);
    Assert.Equal(150, _out.TokenCounts.Last());
  }

  // ---- result ----

  [Fact]
  public void SuccessResult_EndsTheTurn_AndReportsDuration()
  {
    var culture = System.Globalization.CultureInfo.CurrentCulture;
    System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
    try
    {
      var parser = Parser();
      bool done = parser.HandleLine("""{"type":"result","subtype":"success","is_error":false,"duration_ms":4210,"result":"ok","session_id":"sess-99"}""");

      Assert.True(done);
      Assert.Equal("sess-99", parser.SessionId);
      Assert.Equal("Footer:done in 4.2s", Assert.Single(_out.Calls));
    }
    finally
    {
      System.Globalization.CultureInfo.CurrentCulture = culture;
    }
  }

  [Fact]
  public void SuccessResult_AddsFeatureNotesToTheFooter_SkippingEmptyOnes()
  {
    var culture = System.Globalization.CultureInfo.CurrentCulture;
    System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
    try
    {
      JsonObject? seen = null;
      var parser = new ClaudeStreamParser(_out)
      {
        FooterNotes = e => { seen = e; return new[] { "12.3k tokens", null, "", "$0.04" }; },
      };
      parser.HandleLine("""{"type":"result","subtype":"success","is_error":false,"duration_ms":4210,"total_cost_usd":0.04}""");
      Assert.Equal("Footer:done in 4.2s · 12.3k tokens · $0.04", Assert.Single(_out.Calls));
      Assert.Equal("0.04", seen!["total_cost_usd"]!.ToString());
    }
    finally
    {
      System.Globalization.CultureInfo.CurrentCulture = culture;
    }
  }

  [Fact]
  public void ErrorResult_DoesNotAskForFooterNotes()
  {
    bool asked = false;
    var parser = new ClaudeStreamParser(_out) { FooterNotes = _ => { asked = true; return Array.Empty<string>(); } };
    parser.HandleLine("""{"type":"result","subtype":"error_during_execution","is_error":true,"result":"boom"}""");
    Assert.False(asked);
    Assert.Equal("Error:Claude stopped: boom", Assert.Single(_out.Calls));
  }

  [Fact]
  public void ErrorResult_ReportsWhyClaudeStopped()
  {
    bool done = Parser().HandleLine("""{"type":"result","subtype":"error_max_turns","is_error":true,"session_id":"s"}""");
    Assert.True(done);
    Assert.Equal("Error:Claude stopped: error_max_turns", Assert.Single(_out.Calls));
  }

  [Theory]
  [InlineData("")]
  [InlineData("   ")]
  [InlineData("not json")]
  [InlineData("[1,2,3]")]
  [InlineData("""{"type":"rate_limit_event","rate_limit_info":{}}""")]
  public void UnknownOrInvalidLines_AreIgnored(string line)
  {
    Assert.False(Parser().HandleLine(line));
    Assert.Empty(_out.Calls);
  }

  [Fact]
  public void Tail_KeepsTheEndOfLongText()
  {
    Assert.Equal("short", ClaudeStreamParser.Tail("short", 10));
    Assert.Equal("…6789", ClaudeStreamParser.Tail("0123456789", 4));
  }

  // ---- Claude Code's own slash commands (answered with no model turn) --------------

  [Fact]
  public void SlashCommand_Cost_ShowsTheSyntheticAssistantMessage()
  {
    var parser = Parser();
    Feed(parser,
      """{"type":"assistant","message":{"id":"m1","model":"<synthetic>","role":"assistant","content":[{"type":"text","text":"Current session: 13% used"}]}}""",
      """{"type":"result","subtype":"success","is_error":false,"num_turns":0,"duration_ms":12,"result":"Current session: 13% used","session_id":"s1"}""");
    Assert.Contains("Assistant:Current session: 13% used", _out.Calls);
  }

  [Fact]
  public void SlashCommand_Compact_ShowsTheLocalCommandOutputAsInfo()
  {
    var parser = Parser();
    Feed(parser,
      """{"type":"user","message":{"role":"user","content":"<local-command-stdout>Compacted </local-command-stdout>"},"session_id":"s1"}""",
      """{"type":"result","subtype":"success","is_error":false,"num_turns":0,"duration_ms":900,"result":"","session_id":"s1"}""");
    Assert.Contains("Info:Compacted", _out.Calls);
  }

  [Fact]
  public void PlainUserText_IsNotShown()
  {
    var parser = Parser();
    Feed(parser, """{"type":"user","message":{"role":"user","content":"This session is being continued from a previous conversation."},"session_id":"s1"}""");
    Assert.DoesNotContain(_out.Calls, c => c.StartsWith("Info:", StringComparison.Ordinal));
  }
}

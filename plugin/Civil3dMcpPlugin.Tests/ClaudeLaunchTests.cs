using System.Text.Json.Nodes;
using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class ClaudeLaunchTests
{
  private static readonly ConnectorInfo M365 =
    new("claude.ai Microsoft 365", "https://microsoft365.mcp.claude.com/mcp", "connected");

  private static readonly SkillInfo Docx = new("anthropic-skills:docx", SkillInfo.ClaudeAi, "Word files", false);
  private static readonly SkillInfo Pdf = new("pdf", SkillInfo.User, null, false);
  private static readonly SkillInfo Review = new("review", SkillInfo.BuiltIn, null, false);
  private static readonly SkillInfo[] Known = { Docx, Pdf, Review };

  private static LaunchContext Launch(string drawing = "C:\\jobs\\site.dwg", string? resume = null) => new()
  {
    Prompt = "List the surfaces",
    NewConversation = resume == null,
    Drawing = drawing,
    SessionId = resume,
  };

  private static List<string> Args(
    IReadOnlyList<ConnectorInfo>? connectors = null, IReadOnlyList<SkillInfo>? skills = null, LaunchContext? launch = null) =>
    ClaudeLaunch.BuildArgs("C:\\work\\mcp-config.json", launch ?? Launch(),
      connectors ?? Array.Empty<ConnectorInfo>(), skills ?? Array.Empty<SkillInfo>(), Known);

  private static string ValueAfter(List<string> args, string flag)
  {
    int i = args.IndexOf(flag);
    Assert.True(i >= 0 && i + 1 < args.Count, $"{flag} is missing a value");
    return args[i + 1];
  }

  private static JsonNode Settings(List<string> args) => JsonNode.Parse(ValueAfter(args, "--settings"))!;

  // ---- file tools (docs/features/native-file-access.md) ----

  [Fact]
  public void FileTools_OnWithRoots_EveryReadAsks_DenyRules_AddDirs()
  {
    var launch = Launch();
    launch.FileRoots.AddRange(new[] { @"C:\jobs", @"C:\jobs\cad" });
    var args = Args(launch: launch);

    var tools = ValueAfter(args, "--tools").Split(',');
    Assert.Contains("Read", tools);
    Assert.Contains("Glob", tools);
    Assert.Contains("Grep", tools);
    Assert.Contains("Write", tools);
    Assert.Contains("Edit", tools);
    Assert.DoesNotContain("Bash", tools);

    // Every read goes to civil3d_approve, which decides by path: none is pre-approved
    var ask = AskRules(args);
    Assert.Contains("Read", ask);
    Assert.Contains("Glob", ask);
    Assert.Contains("Grep", ask);
    Assert.Contains("Write", ask);
    Assert.Contains("Edit", ask);
    var allowed = ValueAfter(args, "--allowedTools").Split(',');
    Assert.DoesNotContain("Read", allowed);
    Assert.DoesNotContain("Write", allowed);

    var deny = Settings(args)["permissions"]!["deny"]!.AsArray().Select(n => n!.ToString()).ToList();
    Assert.Contains("Read(//**/.claude/**)", deny);
    Assert.Contains("Edit(//**/.claude/**)", deny);

    var dirs = args.Select((a, i) => (a, i)).Where(x => x.a == "--add-dir").Select(x => args[x.i + 1]).ToList();
    Assert.Equal(new[] { @"C:\jobs", @"C:\jobs\cad" }, dirs);
  }

  [Fact]
  public void FileTools_OffWithoutRoots()
  {
    var args = Args();
    Assert.DoesNotContain("Read", ValueAfter(args, "--tools").Split(','));
    Assert.DoesNotContain("--add-dir", args);
    Assert.Null(Settings(args)["permissions"]!["deny"]);
  }

  [Fact]
  public void PermissionMode_IsAlwaysDefault_NeverTheUsers()
  {
    // A user's defaultMode "auto" let an outside read run without asking (spike 2026-12-30)
    Assert.Equal("default", ValueAfter(Args(), "--permission-mode"));
  }

  // ---- defaults ----

  [Fact]
  public void RunsHeadless_WithStreamingJsonAndPartialMessages()
  {
    var args = Args();
    Assert.Equal("-p", args[0]);
    Assert.Equal("stream-json", ValueAfter(args, "--output-format"));
    Assert.Contains("--verbose", args);
    Assert.Contains("--include-partial-messages", args);
    Assert.Equal("C:\\work\\mcp-config.json", ValueAfter(args, "--mcp-config"));
    Assert.DoesNotContain("--input-format", args);
  }

  [Fact]
  public void DisablesAllBuiltInTools()
  {
    Assert.Equal("AskUserQuestion", ValueAfter(Args(), "--tools"));   // only the question tool, answered in the palette
  }

  [Fact]
  public void AutoApprovesOnlyReadOnlyCivil3dTools()
  {
    var allowed = ValueAfter(Args(new[] { M365 }), "--allowedTools").Split(',');
    // (ToolSearch only loads tool definitions while a connector is on; the call it leads to still asks)
    Assert.Equal(new[] { "mcp__civil3d__civil3d_query", "mcp__civil3d__civil3d_skills", "mcp__civil3d__civil3d_lessons", "mcp__civil3d__civil3d_ask", "ToolSearch" }, allowed);   // civil3d_ask only asks
    // Drawing changes and connector tools must always reach the approval dialog
    Assert.DoesNotContain("mcp__civil3d__civil3d_execute", allowed);
    Assert.DoesNotContain(allowed, a => a.Contains("claude_ai"));
  }

  [Fact]
  public void RoutesPermissionPromptsToTheCivil3dApprovalTool()
  {
    Assert.Equal("mcp__civil3d__civil3d_approve", ValueAfter(Args(), "--permission-prompt-tool"));
  }

  [Fact]
  public void WithoutConnectorsOrSkills_UsesStrictMcpConfig_AndOnlyBaseSettings()
  {
    var args = Args();
    Assert.Contains("--strict-mcp-config", args);
    Assert.DoesNotContain("--disallowedTools", args);
    var settings = Settings(args).AsObject();
    Assert.Null(settings["allowedMcpServers"]);
    Assert.Null(settings["skillOverrides"]);
  }

  [Fact]
  public void UserHooks_AreOff()
  {
    Assert.True(Settings(Args())["disableAllHooks"]!.GetValue<bool>());
  }

  private static List<string> AskRules(List<string> args) =>
    Settings(args)["permissions"]!["ask"]!.AsArray().Select(n => n!.ToString()).ToList();

  [Fact]
  public void AskRules_OverrideTheUsersAllowRules()
  {
    // Changes always go through the palette's approval tool, even if the user's settings allow them
    var ask = AskRules(Args(new[] { M365 }));
    Assert.Contains("mcp__civil3d__civil3d_execute", ask);
    Assert.Contains("mcp__claude_ai_Microsoft_365", ask);
    // Reads run on their own unless "Require approval" covers reads
    Assert.DoesNotContain("mcp__civil3d__civil3d_query", ask);

    var strict = Launch();
    strict.ApproveReads = true;
    Assert.Contains("mcp__civil3d__civil3d_query", AskRules(Args(launch: strict)));
  }

  [Fact]
  public void SystemPrompt_MentionsLessonsAndUserOnlyButtons()
  {
    var prompt = ClaudeLaunch.SystemPrompt("site.dwg", Array.Empty<ConnectorInfo>(), Array.Empty<SkillInfo>());
    Assert.Contains("civil3d_lessons", prompt);
    Assert.Contains(".claude", prompt);
    Assert.Contains("Undo turn", prompt);
    Assert.Contains("Save as command", prompt);
  }

  [Fact]
  public void WithConnectors_UsesAnAllowlistInsteadOfStrictConfig()
  {
    var args = Args(new[] { M365 });
    Assert.DoesNotContain("--strict-mcp-config", args);

    var allowed = Settings(args)["allowedMcpServers"]!.AsArray().Select(n => n!.ToJsonString()).ToList();
    Assert.Equal(new[]
    {
      """{"serverName":"civil3d"}""",
      """{"serverUrl":"https://microsoft365.mcp.claude.com/mcp"}""",
    }, allowed);
  }

  [Fact]
  public void ResumesTheConversation_OnlyWhenASessionIdIsGiven()
  {
    Assert.DoesNotContain("--resume", Args());
    Assert.Equal("abc-123", ValueAfter(Args(launch: Launch(resume: "abc-123")), "--resume"));
  }

  // ---- questions ----

  [Fact]
  public void Questions_OfferedAlways_AndAlwaysAskThePalette()
  {
    var args = Args();
    Assert.Contains("AskUserQuestion", ValueAfter(args, "--tools").Split(','));
    // Not pre-approved: the call has to reach civil3d_approve, which shows the question
    Assert.DoesNotContain("AskUserQuestion", ValueAfter(args, "--allowedTools").Split(','));
    var ask = System.Text.Json.Nodes.JsonNode.Parse(ValueAfter(args, "--settings"))!["permissions"]!["ask"]!.AsArray().Select(n => n!.ToString());
    Assert.Contains("AskUserQuestion", ask);
    Assert.Contains("AskUserQuestion", ClaudeLaunch.SystemPrompt("a.dwg", Array.Empty<ConnectorInfo>(), NoSkills));
  }

  // ---- tool search ----

  [Fact]
  public void ToolSearch_OffWithOnlyTheCivil3dServer()
  {
    var args = Args();
    Assert.Equal("AskUserQuestion", ValueAfter(args, "--tools"));
    Assert.DoesNotContain("ToolSearch", ValueAfter(args, "--allowedTools").Split(','));
  }

  [Fact]
  public void ToolSearch_OnWhileAConnectorIsOn_AndRunsWithoutApproval()
  {
    var args = Args(connectors: new[] { M365 });
    Assert.Equal("AskUserQuestion,ToolSearch", ValueAfter(args, "--tools"));
    Assert.Contains("ToolSearch", ValueAfter(args, "--allowedTools").Split(','));
    // The connector's own tools still go to the approval dialog
    Assert.Contains(M365.ToolPrefix, ValueAfter(args, "--settings"));
  }

  [Fact]
  public void ToolSearch_WithSkills_BothTools()
  {
    Assert.Equal("AskUserQuestion,Skill,ToolSearch", ValueAfter(Args(connectors: new[] { M365 }, skills: new[] { Docx }), "--tools"));
  }

  [Fact]
  public void McpConfig_Civil3dToolsAlwaysLoad()
  {
    var config = ClaudeLaunch.BuildMcpConfig("node", "index.js", 8123);
    Assert.True(config["mcpServers"]!["civil3d"]!["alwaysLoad"]!.GetValue<bool>());
  }

  // ---- skills ----

  [Fact]
  public void WithSkills_TurnsOnTheSkillTool_AndAutoApprovesOnlyThoseSkills()
  {
    var args = Args(skills: new[] { Docx });
    Assert.Equal("AskUserQuestion,Skill", ValueAfter(args, "--tools"));
    var allowed = ValueAfter(args, "--allowedTools").Split(',');
    Assert.Contains("Skill(anthropic-skills:docx)", allowed);
    Assert.DoesNotContain(allowed, a => a.StartsWith("Skill(") && a != "Skill(anthropic-skills:docx)");
  }

  [Fact]
  public void WithSkills_HidesEveryOtherKnownSkill_ButKeepsStrictMcpConfig()
  {
    var args = Args(skills: new[] { Docx });
    Assert.Contains("--strict-mcp-config", args);
    var overrides = Settings(args)["skillOverrides"]!.AsObject();
    Assert.Equal(new[] { "pdf", "review" }, overrides.Select(p => p.Key));
    Assert.All(overrides, p => Assert.Equal("off", p.Value!.ToString()));
    Assert.Null(Settings(args)["allowedMcpServers"]);
  }

  [Fact]
  public void WithConnectorsAndSkills_PutsBothInOneSettingsArgument()
  {
    var args = Args(new[] { M365 }, new[] { Pdf });
    Assert.Single(args, a => a == "--settings");
    var settings = Settings(args);
    Assert.NotNull(settings["allowedMcpServers"]);
    Assert.NotNull(settings["skillOverrides"]);
  }

  // ---- what features add (LaunchContext) ----

  [Fact]
  public void FeatureTools_AreAddedToTheAllowAndDenyLists()
  {
    var launch = Launch();
    launch.AllowedTools.Add("mcp__civil3d__civil3d_execute");
    launch.DisallowedTools.Add("Skill");
    launch.DisallowedTools.Add("mcp__x__y");

    var args = Args(launch: launch);
    Assert.EndsWith(",mcp__civil3d__civil3d_execute", ValueAfter(args, "--allowedTools"));
    Assert.Equal("Skill,mcp__x__y", ValueAfter(args, "--disallowedTools"));
  }

  [Fact]
  public void ApproveReads_TakesQueryOffTheAutoAllowList()
  {
    var launch = Launch();
    launch.ApproveReads = true;

    var allowed = ValueAfter(Args(launch: launch), "--allowedTools").Split(',');
    Assert.Equal(new[] { "mcp__civil3d__civil3d_skills", "mcp__civil3d__civil3d_lessons", "mcp__civil3d__civil3d_ask" }, allowed);
  }

  [Fact]
  public void FeatureSettings_AreMergedIntoTheSettingsArgument()
  {
    var launch = Launch();
    launch.Settings["model"] = "opus";
    var args = Args(new[] { M365 }, launch: launch);
    var settings = Settings(args);
    Assert.Equal("opus", settings["model"]!.ToString());
    Assert.NotNull(settings["allowedMcpServers"]);
  }

  [Fact]
  public void FeatureArgs_ComeLast()
  {
    var launch = Launch(resume: "s1");
    launch.Args.AddRange(new[] { "--model", "sonnet" });
    var args = Args(launch: launch);
    Assert.Equal(new[] { "--model", "sonnet" }, args.TakeLast(2));
  }

  [Fact]
  public void FeatureSystemPrompt_IsAppendedToThePalettePrompt()
  {
    var launch = Launch();
    launch.SystemPrompt.Add("Plan first.");
    var prompt = ValueAfter(Args(launch: launch), "--append-system-prompt");
    Assert.StartsWith("You are running inside Autodesk Civil 3D", prompt);
    Assert.EndsWith(" Plan first.", prompt);
  }

  [Fact]
  public void WithImages_ThePromptGoesInAsStreamJson()
  {
    var launch = Launch();
    launch.Content.Add(Image());
    Assert.Equal("stream-json", ValueAfter(Args(launch: launch), "--input-format"));
  }

  // ---- stdin ----

  private static JsonObject Image() => new()
  {
    ["type"] = "image",
    ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/png", ["data"] = "iVBOR" },
  };

  [Fact]
  public void Stdin_IsThePlainPrompt_WithoutExtraContent()
  {
    Assert.Equal("List the surfaces", ClaudeLaunch.StdinPayload(Launch()));
  }

  [Fact]
  public void Stdin_IsOneUserMessage_WithThePromptAndImages()
  {
    var launch = Launch();
    launch.Content.Add(Image());

    var payload = ClaudeLaunch.StdinPayload(launch);
    Assert.EndsWith("\n", payload);
    Assert.Single(payload.TrimEnd('\n').Split('\n'));

    var message = JsonNode.Parse(payload)!;
    Assert.Equal("user", message["type"]!.ToString());
    Assert.Equal("user", message["message"]!["role"]!.ToString());
    var content = message["message"]!["content"]!.AsArray();
    Assert.Equal("text", content[0]!["type"]!.ToString());
    Assert.Equal("List the surfaces", content[0]!["text"]!.ToString());
    Assert.Equal("image", content[1]!["type"]!.ToString());
    Assert.Equal("iVBOR", content[1]!["source"]!["data"]!.ToString());
  }

  [Fact]
  public void Stdin_CanBeBuiltTwice()
  {
    // The content blocks are copied, not moved, so building again still works
    var launch = Launch();
    launch.Content.Add(Image());
    Assert.Equal(ClaudeLaunch.StdinPayload(launch), ClaudeLaunch.StdinPayload(launch));
  }

  // ---- system prompt ----

  private static readonly ConnectorInfo[] NoConnectors = Array.Empty<ConnectorInfo>();
  private static readonly SkillInfo[] NoSkills = Array.Empty<SkillInfo>();

  [Fact]
  public void SystemPrompt_NamesTheActiveDrawing()
  {
    Assert.Contains("The active drawing is: C:\\jobs\\site.dwg.", ValueAfter(Args(), "--append-system-prompt"));
    Assert.Contains("No drawing is open.", ClaudeLaunch.SystemPrompt("", NoConnectors, NoSkills));
  }

  [Fact]
  public void SystemPrompt_NamesTheProduct()
  {
    Assert.StartsWith("You are running inside Autodesk Civil 3D, ", ClaudeLaunch.SystemPrompt("a.dwg", NoConnectors, NoSkills));
    var launch = new LaunchContext { Prompt = "x", NewConversation = true, Drawing = "a.dwg", Product = "Autodesk Civil 3D 2027" };
    Assert.StartsWith("You are running inside Autodesk Civil 3D 2027, ", ValueAfter(Args(launch: launch), "--append-system-prompt"));
  }

  [Fact]
  public void SystemPrompt_AsksForShortStepDescriptions()
  {
    Assert.Contains("short description", ClaudeLaunch.SystemPrompt("a.dwg", NoConnectors, NoSkills));
  }

  [Fact]
  public void SystemPrompt_ListsConnectors_OnlyWhenSomeAreOn()
  {
    Assert.DoesNotContain("connectors", ClaudeLaunch.SystemPrompt("a.dwg", NoConnectors, NoSkills));
    var prompt = ClaudeLaunch.SystemPrompt("a.dwg", new[] { M365, new ConnectorInfo("bluebeam", "python s.py", "connected") }, NoSkills);
    Assert.Contains("these connectors: Microsoft 365, bluebeam.", prompt);
  }

  [Fact]
  public void SystemPrompt_ListsSkills_OnlyWhenSomeAreOn()
  {
    Assert.DoesNotContain("skills:", ClaudeLaunch.SystemPrompt("a.dwg", NoConnectors, NoSkills));
    var prompt = ClaudeLaunch.SystemPrompt("a.dwg", NoConnectors, new[] { Docx, Pdf });
    Assert.Contains("these skills: anthropic-skills:docx, pdf.", prompt);
    Assert.Contains("You have no shell, so skip skill", prompt);
  }

  // ---- MCP config ----

  [Fact]
  public void McpConfig_TurnsOnTheApprovalTool_AndPassesThePluginPort()
  {
    var config = ClaudeLaunch.BuildMcpConfig("C:\\node\\node.exe", "C:\\repo\\build\\index.js", 8123);
    var server = config["mcpServers"]!["civil3d"]!;
    Assert.Equal("C:\\node\\node.exe", server["command"]!.ToString());
    Assert.Equal("C:\\repo\\build\\index.js", server["args"]![0]!.ToString());
    Assert.Equal("1", server["env"]!["CIVIL3D_APPROVAL_TOOL"]!.ToString());
    Assert.Equal("8123", server["env"]!["CIVIL3D_PORT"]!.ToString());
  }
}

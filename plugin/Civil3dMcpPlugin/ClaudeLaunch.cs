using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>
/// Command line, MCP config and stdin for the headless Claude Code process the palette
/// starts. Kept free of AutoCAD types so it can be unit tested.
/// </summary>
internal static class ClaudeLaunch
{
  public const string DefaultProduct = "Autodesk Civil 3D";

  private static string Tool(string name) => $"mcp__{ToolNames.Civil3dServer}__{name}";

  /// <summary>Private MCP config: only this repo's server, with the approval tool turned on.</summary>
  public static JsonObject BuildMcpConfig(string node, string server, int port, IEnumerable<string>? projectTerms = null) => new()
  {
    ["mcpServers"] = new JsonObject
    {
      [ToolNames.Civil3dServer] = new JsonObject
      {
        // Loaded upfront even when tool search defers the connectors' tools: they're used in almost
        // every turn, and a search step each time would cost more than the 3k tokens they take
        ["alwaysLoad"] = true,
        ["command"] = node,
        ["args"] = new JsonArray(server),
        ["env"] = new JsonObject
        {
          ["CIVIL3D_APPROVAL_TOOL"] = "1",
          ["CIVIL3D_PORT"] = port.ToString(),
          // civil3d_lessons refuses lessons that name the active drawing's project (see LessonsBook.ProjectTerms)
          ["CIVIL3D_PROJECT_TERMS"] = string.Join("|", projectTerms ?? Enumerable.Empty<string>()),
        },
      },
    },
  };

  /// <summary>
  /// The claude command line for one turn: the palette's defaults, the connectors and skills
  /// turned on, and whatever features added to <paramref name="launch"/>. <paramref name="knownSkills"/>
  /// (default: every skill the palette knows) are the ones hidden unless turned on.
  /// </summary>
  public static List<string> BuildArgs(
    string configPath, LaunchContext launch, IReadOnlyList<ConnectorInfo> connectors, IReadOnlyList<SkillInfo> skills,
    IEnumerable<SkillInfo>? knownSkills = null)
  {
    var args = new List<string>
    {
      "-p",
      "--output-format", "stream-json",
      "--verbose",
      // Stream thinking and text as they are generated, not one block at a time
      "--include-partial-messages",
      "--mcp-config", configPath,
      // No shell or web, only MCP tools; plus Claude Code's question tool (answered in the palette's
      // question panel, through civil3d_approve), the file tools (Read, Glob, Grep, Write, Edit; see FileTools),
      // the Skill tool when skills are turned on, and tool search while a connector is on (see UsesToolSearch)
      "--tools", string.Join(",", new[] { AskQuestions.ToolName }
        .Concat(launch.FileRoots.Count > 0 ? FileTools.ReadTools.Concat(FileTools.WriteTools) : Array.Empty<string>())
        .Concat(skills.Count > 0 ? new[] { "Skill" } : Array.Empty<string>())
        .Concat(UsesToolSearch(connectors) ? new[] { ToolSearch } : Array.Empty<string>())),
      // Civil 3D reads and the chosen skills run automatically; anything else (drawing
      // changes, every connector tool, any other skill) goes through the approval dialog
      "--allowedTools", string.Join(",",
        (launch.ApproveReads
            ? new[] { Tool("civil3d_skills"), Tool("civil3d_lessons"), Tool(AskQuestions.TypedToolName) }
            : new[] { Tool("civil3d_query"), Tool("civil3d_skills"), Tool("civil3d_lessons"), Tool(AskQuestions.TypedToolName) })
          .Concat(skills.Select(s => $"Skill({s.Name})"))
          // Tool search only loads tool definitions; the connector call it leads to still asks
          .Concat(UsesToolSearch(connectors) ? new[] { ToolSearch } : Array.Empty<string>())
          .Concat(launch.AllowedTools)),
      "--permission-prompt-tool", Tool("civil3d_approve"),
      "--append-system-prompt", string.Join(" ", new[] { SystemPrompt(launch.Drawing, connectors, skills, launch.Product) }.Concat(launch.SystemPrompt)),
    };
    if (launch.DisallowedTools.Count > 0)
    {
      args.Add("--disallowedTools");
      args.Add(string.Join(",", launch.DisallowedTools));
    }
    if (launch.Content.Count > 0)
    {
      // The prompt goes in as a stream-json message so it can carry images (see StdinPayload)
      args.Add("--input-format");
      args.Add("stream-json");
    }

    var settings = new JsonObject
    {
      // The user's own Claude Code hooks are for their coding sessions, not the palette. (Auto memory
      // stays readable: palette sessions can't write it, since scripts are blocked from .claude folders.)
      ["disableAllHooks"] = true,
      // "ask" wins over "allow" in every settings file, so the user's own allow rules (e.g. for
      // civil3d_query or a connector's tools) can't skip the palette's approval dialog: these
      // tools always go to civil3d_approve, which applies the palette's approval settings
      ["permissions"] = new JsonObject
      {
        ["ask"] = new JsonArray(
          // Questions always reach civil3d_approve too, which shows them in the palette: an allow
          // rule of the user's own would otherwise run the tool with no one to answer it
          new[] { Tool("civil3d_execute"), AskQuestions.ToolName }
            .Concat(launch.ApproveReads ? new[] { Tool("civil3d_query") } : Array.Empty<string>())
            // Every file read and write reaches civil3d_approve, which decides it by path and refuses it outside
            // the project folders (this beats --add-dir's automatic access and the user's allow rules; spike 2026-12-30)
            .Concat(launch.FileRoots.Count > 0 ? FileTools.ReadTools.Concat(FileTools.WriteTools) : Array.Empty<string>())
            .Concat(connectors.Select(c => c.ToolPrefix))
            .Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
      },
    };
    if (launch.FileRoots.Count > 0)
    {
      // A second line behind the palette's own check: .claude folders and the palette's settings files
      settings["permissions"]!["deny"] = new JsonArray(FileTools.DenyRules(ClaudePaths.WorkDir).Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
      // Tell Claude Code (and so Claude) which folders it works in
      foreach (var root in launch.FileRoots)
      {
        args.Add("--add-dir");
        args.Add(root);
      }
    }
    // The palette's own permission mode, never the user's defaultMode: with "auto" a read outside the project
    // folders ran without reaching civil3d_approve (spike 2026-12-30)
    args.Add("--permission-mode");
    args.Add("default");
    if (connectors.Count == 0)
    {
      // Only the Civil 3D server: ignore every other configured MCP server and connector
      args.Add("--strict-mcp-config");
    }
    else
    {
      // Load the Civil 3D server plus only the connectors chosen in the palette
      settings["allowedMcpServers"] = ConnectorCatalog.BuildAllowlistSettings(connectors)["allowedMcpServers"]!.DeepClone();
    }
    // Hide every skill except the chosen ones
    if (SkillCatalog.BuildOverrides(skills, knownSkills) is { } overrides) settings["skillOverrides"] = overrides;
    foreach (var (key, value) in launch.Settings) settings[key] = value?.DeepClone();
    args.Add("--settings");
    args.Add(settings.ToJsonString());

    if (launch.SessionId != null)
    {
      args.Add("--resume");
      args.Add(launch.SessionId);
    }
    args.AddRange(launch.Args);
    return args;
  }

  /// <summary>Claude Code's built-in tool search, which loads deferred tools when the model asks for them.</summary>
  public const string ToolSearch = "ToolSearch";

  /// <summary>
  /// Tool search is on while a connector is on: Claude Code then keeps the connectors' tools out of the
  /// context until Claude searches for one (Microsoft 365: about 40k tokens upfront without it, a few
  /// hundred with it). Leaving ToolSearch out of --tools loads every MCP tool upfront, so with only the
  /// civil3d server (always loaded) it stays off. See docs/features/connector-tool-search.md.
  /// </summary>
  public static bool UsesToolSearch(IReadOnlyList<ConnectorInfo> connectors) => connectors.Count > 0;

  /// <summary>
  /// What goes to Claude Code's stdin: the plain prompt, or, when features added content
  /// such as images, one stream-json user message with the prompt and that content.
  /// </summary>
  public static string StdinPayload(LaunchContext launch)
  {
    if (launch.Content.Count == 0) return launch.Prompt;

    var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = launch.Prompt });
    foreach (var block in launch.Content) content.Add(block.DeepClone());
    var message = new JsonObject
    {
      ["type"] = "user",
      ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
    };
    return message.ToJsonString() + "\n";
  }

  public static string SystemPrompt(
    string drawing, IReadOnlyList<ConnectorInfo> connectors, IReadOnlyList<SkillInfo> skills, string product = DefaultProduct) =>
    $"You are running inside {product}, launched by the user from the Claude palette. " +
    (string.IsNullOrEmpty(drawing) ? "No drawing is open. " : $"The active drawing is: {drawing}. ") +
    "Use civil3d_query for reading drawing data (runs automatically), civil3d_execute for changes " +
    "(the user approves each change in a dialog), and civil3d_skills for code templates. " +
    "Give every civil3d_query and civil3d_execute call a short description (3-6 words, e.g. \"List surfaces\", " +
    "\"Add volume label\"): it is shown to the user as the step's title. " +
    (connectors.Count == 0 ? "" :
      $"The user also turned on these connectors: {string.Join(", ", connectors.Select(c => c.DisplayName))}. " +
      "Each connector tool call needs the user's approval in a dialog, so only call them when they help with the request. ") +
    (skills.Count == 0 ? "" :
      $"The user turned on these skills: {string.Join(", ", skills.Select(s => s.Name))}. " +
      "Load one with the Skill tool when the request matches it. You have no shell, so skip skill " +
      "steps that need them and tell the user what you skipped. ") +
    "When a choice the work depends on is unclear and you can't find it with civil3d_query (which of several " +
    "alignments or surfaces, a station range, a design value, one approach or another), ask: AskUserQuestion for a " +
    "choice between options, civil3d_ask when the answer is a value (a number with a unit, a station range, free " +
    "text) or an object the user picks in the drawing. One call with up to 4 questions; the user answers in the " +
    "palette and the turn carries on. Don't ask what a query can find, and don't ask to confirm a change (the approval dialog " +
    "does that). If the user skips a question, go on with your best judgment and say what you assumed. " +
    "Record Civil 3D lessons only with civil3d_lessons; never write notes or files under a .claude folder. " +
    "The palette has buttons only the user can use: Undo turn (reverts this message's drawing changes), Save as command " +
    "(saves this conversation's civil3d_execute steps as a reusable command), Commands, History and Notes (claude-notes.md project notes). " +
    "When one of them fits the request, point the user to it instead of imitating it with civil3d_execute. " +
    "Your replies appear in a narrow palette that renders Markdown (bold, italics, headings, lists, `code`, code blocks, " +
    "links and pipe tables): keep replies short, use Markdown where it helps, and keep tables to about 3 narrow columns.";
}

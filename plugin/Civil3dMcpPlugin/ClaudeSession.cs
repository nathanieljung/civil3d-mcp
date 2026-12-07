using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// Runs Claude Code headlessly (claude -p) for the CLAUDE command and streams
/// its output into the palette. The process gets a private MCP config pointing at
/// this repo's MCP server with CIVIL3D_APPROVAL_TOOL=1, so permission prompts are
/// answered by the approval dialog in Civil 3D (see ApprovalService).
///
/// The command returns immediately: Civil 3D's main thread must stay free so the
/// plugin can run Claude's queries while the process is working.
///
/// Partial so optional features can add to it in their own files; most features
/// only need the hooks in <see cref="IPaletteFeature"/>.
/// </summary>
internal static partial class ClaudeSession
{
  public const string McpServerName = "civil3d";

  private static readonly object Gate = new();
  private static Process? _process;
  private static string? _sessionId;
  private static bool _stopRequested;

  // Streaming state for the current turn (touched only by the output pump thread)
  private static readonly HashSet<string> StreamedMessages = new();
  private static readonly Dictionary<int, StreamBlock> OpenBlocks = new();
  private static int _tokensBeforeMessage;
  private static int _messageTokens;
  private static int _messageEstimate;

  private sealed class StreamBlock
  {
    public required string Type;
    public string? ToolName;
    public string? ToolUseId;
    public readonly StringBuilder Json = new();
  }

  /// <summary>Results kept for the step viewer are capped so a huge query result can't bloat the palette.</summary>
  private const int MaxResultChars = 200_000;

  public static bool IsRunning
  {
    get { lock (Gate) return _process is { HasExited: false }; }
  }

  public static void ResetConversation()
  {
    if (IsRunning) return;
    _sessionId = null;
    ClaudePalette.Post(c => c.AppendInfo("\n— New conversation —"));
  }

  public static void Stop()
  {
    lock (Gate)
    {
      if (_process is { HasExited: false } p)
      {
        _stopRequested = true;
        try { p.Kill(entireProcessTree: true); } catch { }
      }
    }
  }

  /// <summary>
  /// Start a Claude turn. Call from the main thread. <paramref name="displayText"/> is what the
  /// palette shows as "You: …" when it differs from the full prompt sent to Claude.
  /// </summary>
  public static void Start(string prompt, bool newConversation, string? displayText = null)
  {
    ClaudePalette.Show();

    if (IsRunning)
    {
      ClaudePalette.Post(c => c.AppendError("Claude is still working. Wait for it to finish or click Stop."));
      return;
    }

    if (newConversation && _sessionId != null)
    {
      _sessionId = null;
      ClaudePalette.Post(c => c.AppendInfo("\n— New conversation —"));
    }

    string drawing = App.DocumentManager.MdiActiveDocument?.Name ?? "";

    // Features add to the launch: arguments, system prompt, images, a different display text…
    var launch = new LaunchContext
    {
      Prompt = prompt,
      DisplayText = displayText,
      NewConversation = newConversation,
      Drawing = drawing,
      SessionId = _sessionId,
    };
    PaletteFeatures.ForEach(f => f.BeforeLaunch(launch));
    if (launch.Cancel)
    {
      var reason = launch.CancelReason;
      if (!string.IsNullOrWhiteSpace(reason)) ClaudePalette.Post(c => c.AppendError(reason));
      return;
    }

    ProcessStartInfo startInfo;
    try
    {
      startInfo = BuildStartInfo(launch);
    }
    catch (Exception ex)
    {
      ClaudePalette.Post(c => c.AppendError(ex.Message));
      return;
    }

    var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
    var stderr = new StringBuilder();
    process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };

    var shown = launch.DisplayText ?? launch.Prompt;
    ClaudePalette.Post(c => { c.AppendUser(shown); c.SetBusy(true); });

    try
    {
      process.Start();
    }
    catch (Exception ex)
    {
      ClaudePalette.Post(c => { c.AppendError($"Could not start Claude Code: {ex.Message}"); c.SetBusy(false); });
      return;
    }

    lock (Gate)
    {
      _process = process;
      _stopRequested = false;
    }

    StreamedMessages.Clear();
    OpenBlocks.Clear();
    _tokensBeforeMessage = _messageTokens = _messageEstimate = 0;

    process.BeginErrorReadLine();
    process.StandardInput.Write(StdinPayload(launch));
    process.StandardInput.Close();

    _ = Task.Run(() => PumpOutputAsync(process, stderr));
  }

  /// <summary>
  /// What goes to Claude Code's stdin: the plain prompt, or, when features added content
  /// such as images, one stream-json user message with the prompt and that content.
  /// </summary>
  private static string StdinPayload(LaunchContext launch)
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

  private static async Task PumpOutputAsync(Process process, StringBuilder stderr)
  {
    bool sawResult = false;
    try
    {
      string? line;
      while ((line = await process.StandardOutput.ReadLineAsync()) != null)
      {
        if (HandleEvent(line)) sawResult = true;
      }
      await process.WaitForExitAsync();
    }
    catch (Exception ex)
    {
      ClaudePalette.Post(c => c.AppendError($"Error reading Claude output: {ex.Message}"));
    }

    bool stopped;
    lock (Gate)
    {
      stopped = _stopRequested;
      if (_process == process) _process = null;
    }

    int exitCode = -1;
    try { exitCode = process.ExitCode; } catch { }
    process.Dispose();

    string errText;
    lock (stderr) errText = stderr.ToString().Trim();

    ClaudePalette.Post(c =>
    {
      if (stopped)
      {
        c.AppendInfo("Stopped.");
      }
      else if (!sawResult && exitCode != 0)
      {
        c.AppendError($"Claude Code exited with code {exitCode}." +
          (errText.Length > 0 ? "\n" + Tail(errText, 800) : ""));
      }
      c.SetBusy(false);
    });
  }

  /// <summary>Handle one stream-json event. Returns true for the final result event.</summary>
  private static bool HandleEvent(string line)
  {
    if (string.IsNullOrWhiteSpace(line)) return false;

    JsonObject? evt;
    try { evt = JsonNode.Parse(line) as JsonObject; }
    catch { return false; }
    if (evt == null) return false;

    PaletteFeatures.ForEach(f => f.OnEvent(evt));

    var type = evt["type"]?.ToString();
    switch (type)
    {
      case "system" when evt["subtype"]?.ToString() == "init":
      {
        if (evt["session_id"]?.ToString() is { Length: > 0 } sid) _sessionId = sid;
        var server = (evt["mcp_servers"] as JsonArray)?
          .OfType<JsonObject>()
          .FirstOrDefault(s => s["name"]?.ToString() == McpServerName);
        var status = server?["status"]?.ToString();
        if (status != "connected")
        {
          ClaudePalette.Post(c => c.AppendError($"Civil 3D MCP server status: {status ?? "not found"}. Check the server path and that Node.js is installed."));
        }

        // Report connectors that were turned on in the palette but can't be used
        var servers = (evt["mcp_servers"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        foreach (var connector in ConnectorCatalog.Enabled)
        {
          var connectorStatus = servers.FirstOrDefault(s => s["name"]?.ToString() == connector.Name)?["status"]?.ToString();
          var problem = connectorStatus switch
          {
            "connected" or "pending" => null,
            "needs-auth" => "needs you to sign in. Connect it in Claude Desktop or claude.ai, then click Refresh in the Connectors menu.",
            null => "did not load.",
            _ => $"status is {connectorStatus}.",
          };
          if (problem != null)
          {
            var name = connector.DisplayName;
            ClaudePalette.Post(c => c.AppendError($"Connector {name} {problem}"));
          }
        }

        // Every skill this session could see keeps the Skills menu current (including built-in ones).
        // With skills turned on, the others are hidden, so only learn from sessions that show them all.
        var sessionSkills = (evt["skills"] as JsonArray)?.Select(n => n?.ToString()).OfType<string>().ToList() ?? new List<string>();
        var enabledSkills = SkillCatalog.Enabled;
        if (enabledSkills.Count == 0) SkillCatalog.UpdateFromInit(sessionSkills);
        foreach (var skill in enabledSkills.Where(s => !sessionSkills.Contains(s.Name)))
        {
          var skillName = skill.Name;
          ClaudePalette.Post(c => c.AppendError($"Skill {skillName} was not found. Check the Skills menu (Refresh list)."));
        }
        return false;
      }

      case "stream_event":
      {
        // Ignore subagent streams; only the main conversation is shown
        if (evt["parent_tool_use_id"] is JsonValue) return false;
        if (evt["event"] is JsonObject streamEvent) HandleStreamEvent(streamEvent);
        return false;
      }

      case "assistant":
      {
        // Messages already shown live through stream events are skipped here
        var messageId = evt["message"]?["id"]?.ToString();
        if (messageId != null && StreamedMessages.Contains(messageId)) return false;

        foreach (var item in (evt["message"]?["content"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
          switch (item["type"]?.ToString())
          {
            case "thinking":
              var thinking = item["thinking"]?.ToString() ?? "";
              ClaudePalette.Post(c => c.AppendThinkingBlock(thinking));
              break;
            case "redacted_thinking":
              ClaudePalette.Post(c => c.AppendThinkingBlock(""));
              break;
            case "text":
              var text = item["text"]?.ToString()?.Trim();
              if (!string.IsNullOrEmpty(text)) ClaudePalette.Post(c => c.AppendAssistant(text));
              break;
            case "tool_use":
              var toolName = item["name"]?.ToString() ?? "tool";
              var toolInput = item["input"]?.DeepClone() as JsonObject;
              var toolId = item["id"]?.ToString();
              var summary = DescribeToolUse(toolName, toolInput);
              ClaudePalette.Post(c => c.AppendToolCall(toolName, summary, toolId, toolInput));
              break;
          }
        }
        return false;
      }

      case "user":
      {
        foreach (var item in (evt["message"]?["content"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
          if (item["type"]?.ToString() != "tool_result") continue;

          // Every result goes to its step: status and timing in the palette, full text in the step viewer
          var toolUseId = item["tool_use_id"]?.ToString();
          bool isError = item["is_error"] is JsonValue e && e.TryGetValue<bool>(out var err) && err;
          var result = ExtractText(item["content"]);
          if (result.Length > MaxResultChars) result = result[..MaxResultChars] + "\n… (truncated)";
          ClaudePalette.Post(c => c.AppendToolResult(toolUseId, result, isError));
        }
        return false;
      }

      case "result":
      {
        if (evt["session_id"]?.ToString() is { Length: > 0 } sid) _sessionId = sid;
        bool isError = evt["is_error"]?.GetValue<bool>() == true;
        var subtype = evt["subtype"]?.ToString();
        if (isError || subtype != "success")
        {
          var detail = evt["result"]?.ToString();
          ClaudePalette.Post(c => c.AppendError($"Claude stopped: {(string.IsNullOrWhiteSpace(detail) ? subtype : detail)}"));
        }
        else if (evt["duration_ms"]?.GetValue<double>() is double ms)
        {
          // Features may add to the footer, e.g. "done in 4.2s · 12.3k tokens · $0.04"
          var parts = new List<string> { $"done in {ms / 1000:0.0}s" };
          PaletteFeatures.ForEach(f => { if (f.FooterNote(evt) is { Length: > 0 } note) parts.Add(note); });
          var footer = string.Join(" · ", parts);
          ClaudePalette.Post(c => c.AppendFooter(footer));
        }
        return true;
      }
    }
    return false;
  }

  /// <summary>
  /// Handle one Anthropic streaming event (from --include-partial-messages) so thinking
  /// and replies show up live, the way Claude Code's terminal UI does.
  /// </summary>
  private static void HandleStreamEvent(JsonObject e)
  {
    switch (e["type"]?.ToString())
    {
      case "message_start":
      {
        if (e["message"]?["id"]?.ToString() is { Length: > 0 } id) StreamedMessages.Add(id);
        _tokensBeforeMessage += Math.Max(_messageTokens, _messageEstimate);
        _messageTokens = _messageEstimate = 0;
        OpenBlocks.Clear();
        ClaudePalette.Post(c => c.SetActivity(null));
        break;
      }

      case "content_block_start":
      {
        if (e["content_block"] is not JsonObject block) break;
        int index = e["index"]?.GetValue<int>() ?? 0;
        var type = block["type"]?.ToString() ?? "";
        OpenBlocks[index] = new StreamBlock { Type = type, ToolName = block["name"]?.ToString(), ToolUseId = block["id"]?.ToString() };
        switch (type)
        {
          case "thinking":
          case "redacted_thinking":
            ClaudePalette.Post(c => c.BeginThinking());
            break;
          case "tool_use":
            var tool = ShortToolName(block["name"]?.ToString() ?? "tool");
            ClaudePalette.Post(c => c.SetActivity($"Preparing {tool}"));
            break;
        }
        break;
      }

      case "content_block_delta":
      {
        if (e["delta"] is not JsonObject delta) break;
        int index = e["index"]?.GetValue<int>() ?? 0;
        switch (delta["type"]?.ToString())
        {
          case "thinking_delta":
            if (delta["estimated_tokens"] is JsonValue est && est.TryGetValue<int>(out var n)) _messageEstimate += n;
            var thinking = delta["thinking"]?.ToString() ?? "";
            _messageEstimate += thinking.Length / 4;
            ClaudePalette.Post(c => { c.AppendThinking(thinking); c.SetTokens(TurnTokens); });
            break;
          case "text_delta":
            var text = delta["text"]?.ToString() ?? "";
            _messageEstimate += text.Length / 4;
            ClaudePalette.Post(c => { c.AppendTextDelta(text); c.SetTokens(TurnTokens); });
            break;
          case "input_json_delta":
            if (OpenBlocks.TryGetValue(index, out var open)) open.Json.Append(delta["partial_json"]?.ToString());
            break;
        }
        break;
      }

      case "content_block_stop":
      {
        int index = e["index"]?.GetValue<int>() ?? 0;
        if (!OpenBlocks.Remove(index, out var block)) break;
        switch (block.Type)
        {
          case "thinking":
          case "redacted_thinking":
            ClaudePalette.Post(c => c.EndThinking());
            break;
          case "text":
            ClaudePalette.Post(c => c.EndText());
            break;
          case "tool_use":
            JsonObject? input = null;
            try { input = block.Json.Length > 0 ? JsonNode.Parse(block.Json.ToString()) as JsonObject : null; } catch { }
            var name = block.ToolName ?? "tool";
            var summary = DescribeToolUse(name, input);
            var running = $"Running {ShortToolName(name)}";
            var toolUseId = block.ToolUseId;
            ClaudePalette.Post(c => { c.AppendToolCall(name, summary, toolUseId, input); c.SetActivity(running); });
            break;
        }
        break;
      }

      case "message_delta":
      {
        if (e["usage"]?["output_tokens"] is JsonValue v && v.TryGetValue<int>(out var tokens))
        {
          _messageTokens = tokens;
          ClaudePalette.Post(c => c.SetTokens(TurnTokens));
        }
        break;
      }
    }
  }

  private static int TurnTokens => _tokensBeforeMessage + Math.Max(_messageTokens, _messageEstimate);

  private static string ShortToolName(string name) => ToolNames.Short(name);

  private static string DescribeToolUse(string name, JsonObject? input)
  {
    var shortName = ShortToolName(name);
    string? detail = input?["description"]?.ToString();
    if (detail == null && shortName == "civil3d_skills")
    {
      detail = string.Join(" ", new[] { input?["action"]?.ToString(), input?["skillName"]?.ToString(), input?["query"]?.ToString() }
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
      !System.Text.RegularExpressions.Regex.IsMatch(l, @"^(var|[\w<>\[\],\s]+)\s+\w+\s*=\s*new\s+[\w<>\[\],\s]*\(\s*\)\s*;$"));
    return statement == null ? kind : $"{kind}: {Shorten(statement.TrimEnd(';', '{', ' '))}";

    static string Shorten(string s) => s.Length <= 60 ? s : s[..60].TrimEnd() + "…";
  }

  private static string ExtractText(JsonNode? content) => content switch
  {
    JsonValue v => v.ToString(),
    JsonArray a => string.Join("\n", a.OfType<JsonObject>().Select(o => o["text"]?.ToString()).Where(t => t != null)),
    _ => content?.ToJsonString() ?? "",
  };

  private static string Tail(string text, int max) =>
    text.Length <= max ? text : "…" + text[^max..];

  private static ProcessStartInfo BuildStartInfo(LaunchContext launch)
  {
    var drawing = launch.Drawing;
    var claude = ClaudePaths.FindClaude()
      ?? throw new InvalidOperationException(
        "Could not find the Claude Code CLI (claude.exe). Install Claude Code, or set the CIVIL3D_CLAUDE_PATH environment variable.");
    var node = ClaudePaths.FindNode()
      ?? throw new InvalidOperationException(
        "Could not find Node.js (node.exe). Install Node.js, or set the CIVIL3D_NODE_PATH environment variable.");
    var server = ClaudePaths.FindMcpServer()
      ?? throw new InvalidOperationException(
        "Could not find the MCP server (build\\index.js). Run 'npm run build' in the repo, or set the CIVIL3D_MCP_SERVER environment variable.");

    var workDir = ClaudePaths.WorkDir;
    var connectors = ConnectorCatalog.Enabled;
    var skills = SkillCatalog.Enabled;

    var configPath = Path.Combine(workDir, "mcp-config.json");
    var config = new JsonObject
    {
      ["mcpServers"] = new JsonObject
      {
        [McpServerName] = new JsonObject
        {
          ["command"] = node,
          ["args"] = new JsonArray(server),
          ["env"] = new JsonObject
          {
            ["CIVIL3D_APPROVAL_TOOL"] = "1",
            ["CIVIL3D_PORT"] = PluginRuntime.Port.ToString(),
          },
        },
      },
    };
    File.WriteAllText(configPath, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    var utf8 = new UTF8Encoding(false);
    var psi = new ProcessStartInfo(claude)
    {
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardInput = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      StandardInputEncoding = utf8,
      StandardOutputEncoding = utf8,
      StandardErrorEncoding = utf8,
      WorkingDirectory = workDir,
    };

    var args = new List<string>
    {
      "-p",
      "--output-format", "stream-json",
      "--verbose",
      // Stream thinking and text as they are generated, not one block at a time
      "--include-partial-messages",
      "--mcp-config", configPath,
      // No built-in tools (shell, file edits, web), only MCP tools; plus the Skill tool
      // when skills are turned on in the palette
      "--tools", skills.Count > 0 ? "Skill" : "",
      // Civil 3D reads and the chosen skills run automatically; anything else (drawing
      // changes, every connector tool, any other skill) goes through the approval dialog
      "--allowedTools", string.Join(",",
        new[] { $"mcp__{McpServerName}__civil3d_query", $"mcp__{McpServerName}__civil3d_skills" }
          .Concat(skills.Select(s => $"Skill({s.Name})"))
          .Concat(launch.AllowedTools)),
      "--permission-prompt-tool", $"mcp__{McpServerName}__civil3d_approve",
      "--append-system-prompt", string.Join(" ", new[] { SystemPrompt(drawing, connectors, skills) }.Concat(launch.SystemPrompt)),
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

    var settings = new JsonObject();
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
    if (SkillCatalog.BuildOverrides(skills) is { } overrides) settings["skillOverrides"] = overrides;
    foreach (var (key, value) in launch.Settings) settings[key] = value?.DeepClone();
    if (settings.Count > 0)
    {
      args.Add("--settings");
      args.Add(settings.ToJsonString());
    }
    if (launch.SessionId != null)
    {
      args.Add("--resume");
      args.Add(launch.SessionId);
    }
    args.AddRange(launch.Args);
    foreach (var a in args) psi.ArgumentList.Add(a);

    return psi;
  }

  private static string SystemPrompt(string drawing, IReadOnlyList<ConnectorInfo> connectors, IReadOnlyList<SkillInfo> skills) =>
    "You are running inside Autodesk Civil 3D 2025, launched by the user from the CLAUDE command. " +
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
      "Load one with the Skill tool when the request matches it. You have no file or shell tools, so skip skill " +
      "steps that need them and tell the user what you skipped. ") +
    "Your replies appear in a narrow palette: keep them short, use plain text, avoid tables and heavy Markdown.";
}

/// <summary>Locates claude.exe, node.exe and the MCP server script.</summary>
internal static class ClaudePaths
{
  /// <summary>Working folder for palette sessions (MCP config, palette settings).</summary>
  public static string WorkDir
  {
    get
    {
      var dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Civil3dMcp", "claude");
      Directory.CreateDirectory(dir);
      return dir;
    }
  }

  public static string? FindClaude() =>
    FromEnv("CIVIL3D_CLAUDE_PATH")
    ?? FindOnPath("claude.exe")
    ?? FirstExisting(
      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "npm", "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe"),
      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe"),
      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe"));

  public static string? FindNode() =>
    FromEnv("CIVIL3D_NODE_PATH")
    ?? FindOnPath("node.exe")
    ?? FirstExisting(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"));

  /// <summary>Walks up from the plugin DLL to find the repo's build\index.js.</summary>
  public static string? FindMcpServer()
  {
    var fromEnv = FromEnv("CIVIL3D_MCP_SERVER");
    if (fromEnv != null) return fromEnv;

    var dir = Path.GetDirectoryName(typeof(ClaudePaths).Assembly.Location);
    for (int i = 0; i < 8 && dir != null; i++)
    {
      var candidate = Path.Combine(dir, "build", "index.js");
      if (File.Exists(candidate)) return candidate;
      dir = Path.GetDirectoryName(dir);
    }
    return null;
  }

  private static string? FromEnv(string name)
  {
    var value = Environment.GetEnvironmentVariable(name);
    return !string.IsNullOrWhiteSpace(value) && File.Exists(value) ? value : null;
  }

  private static string? FindOnPath(string exe) =>
    (Environment.GetEnvironmentVariable("PATH") ?? "")
      .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
      .Select(d => { try { return Path.Combine(d.Trim(), exe); } catch { return null; } })
      .FirstOrDefault(p => p != null && File.Exists(p));

  private static string? FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);
}

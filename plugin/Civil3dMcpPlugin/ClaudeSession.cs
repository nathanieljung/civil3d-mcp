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
/// </summary>
internal static class ClaudeSession
{
  private const string McpServerName = "civil3d";

  private static readonly object Gate = new();
  private static Process? _process;
  private static string? _sessionId;
  private static bool _stopRequested;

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

  /// <summary>Start a Claude turn. Call from the main thread.</summary>
  public static void Start(string prompt, bool newConversation)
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

    ProcessStartInfo startInfo;
    try
    {
      startInfo = BuildStartInfo(drawing);
    }
    catch (Exception ex)
    {
      ClaudePalette.Post(c => c.AppendError(ex.Message));
      return;
    }

    var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
    var stderr = new StringBuilder();
    process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };

    ClaudePalette.Post(c => { c.AppendUser(prompt); c.SetBusy(true); });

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

    process.BeginErrorReadLine();
    process.StandardInput.Write(prompt);
    process.StandardInput.Close();

    _ = Task.Run(() => PumpOutputAsync(process, stderr));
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
        return false;
      }

      case "assistant":
      {
        foreach (var item in (evt["message"]?["content"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
          switch (item["type"]?.ToString())
          {
            case "text":
              var text = item["text"]?.ToString()?.Trim();
              if (!string.IsNullOrEmpty(text)) ClaudePalette.Post(c => c.AppendAssistant(text));
              break;
            case "tool_use":
              var summary = DescribeToolUse(item["name"]?.ToString() ?? "tool", item["input"] as JsonObject);
              ClaudePalette.Post(c => c.AppendTool(summary));
              break;
          }
        }
        return false;
      }

      case "user":
      {
        foreach (var item in (evt["message"]?["content"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
          if (item["type"]?.ToString() == "tool_result" && item["is_error"]?.GetValue<bool>() == true)
          {
            var msg = Tail(ExtractText(item["content"]), 400);
            ClaudePalette.Post(c => c.AppendError("  Tool error: " + msg));
          }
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
          ClaudePalette.Post(c => c.AppendTool($"done in {ms / 1000:0.0}s"));
        }
        return true;
      }
    }
    return false;
  }

  private static string DescribeToolUse(string name, JsonObject? input)
  {
    var shortName = name.Replace($"mcp__{McpServerName}__", "");
    string? detail = input?["description"]?.ToString();
    if (detail == null && shortName == "civil3d_skills")
    {
      detail = string.Join(" ", new[] { input?["action"]?.ToString(), input?["skillName"]?.ToString(), input?["query"]?.ToString() }
        .Where(s => !string.IsNullOrEmpty(s)));
    }
    return string.IsNullOrWhiteSpace(detail) ? $"→ {shortName}" : $"→ {shortName}: {detail}";
  }

  private static string ExtractText(JsonNode? content) => content switch
  {
    JsonValue v => v.ToString(),
    JsonArray a => string.Join("\n", a.OfType<JsonObject>().Select(o => o["text"]?.ToString()).Where(t => t != null)),
    _ => content?.ToJsonString() ?? "",
  };

  private static string Tail(string text, int max) =>
    text.Length <= max ? text : "…" + text[^max..];

  private static ProcessStartInfo BuildStartInfo(string drawing)
  {
    var claude = ClaudePaths.FindClaude()
      ?? throw new InvalidOperationException(
        "Could not find the Claude Code CLI (claude.exe). Install Claude Code, or set the CIVIL3D_CLAUDE_PATH environment variable.");
    var node = ClaudePaths.FindNode()
      ?? throw new InvalidOperationException(
        "Could not find Node.js (node.exe). Install Node.js, or set the CIVIL3D_NODE_PATH environment variable.");
    var server = ClaudePaths.FindMcpServer()
      ?? throw new InvalidOperationException(
        "Could not find the MCP server (build\\index.js). Run 'npm run build' in the repo, or set the CIVIL3D_MCP_SERVER environment variable.");

    var workDir = Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Civil3dMcp", "claude");
    Directory.CreateDirectory(workDir);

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
      "--mcp-config", configPath,
      "--strict-mcp-config",
      // No built-in tools (shell, file edits, web): only the Civil 3D tools
      "--tools", "",
      // Reads run automatically; anything else goes through the approval dialog
      "--allowedTools", $"mcp__{McpServerName}__civil3d_query,mcp__{McpServerName}__civil3d_skills",
      "--permission-prompt-tool", $"mcp__{McpServerName}__civil3d_approve",
      "--append-system-prompt", SystemPrompt(drawing),
    };
    if (_sessionId != null)
    {
      args.Add("--resume");
      args.Add(_sessionId);
    }
    foreach (var a in args) psi.ArgumentList.Add(a);

    return psi;
  }

  private static string SystemPrompt(string drawing) =>
    "You are running inside Autodesk Civil 3D 2025, launched by the user from the CLAUDE command. " +
    (string.IsNullOrEmpty(drawing) ? "No drawing is open. " : $"The active drawing is: {drawing}. ") +
    "Use civil3d_query for reading drawing data (runs automatically), civil3d_execute for changes " +
    "(the user approves each change in a dialog, so give it a clear description), and civil3d_skills for code templates. " +
    "Your replies appear in a narrow palette: keep them short, use plain text, avoid tables and heavy Markdown.";
}

/// <summary>Locates claude.exe, node.exe and the MCP server script.</summary>
internal static class ClaudePaths
{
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

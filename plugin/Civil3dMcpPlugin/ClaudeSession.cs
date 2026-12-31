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
/// The command line (<see cref="ClaudeLaunch"/>) and the output parsing
/// (<see cref="ClaudeStreamParser"/>) live in AutoCAD-free files so they can be unit tested.
///
/// Partial so optional features can add to it in their own files; most features
/// only need the hooks in <see cref="IPaletteFeature"/>.
/// </summary>
internal static partial class ClaudeSession
{
  public const string McpServerName = ToolNames.Civil3dServer;

  private static readonly object Gate = new();
  private static Process? _process;
  private static string? _sessionId;
  private static bool _stopRequested;

  public static bool IsRunning
  {
    get { lock (Gate) return _process is { HasExited: false }; }
  }

  /// <summary>A conversation is under way (Claude Code gave a session id), so /compact has something to work on.</summary>
  public static bool HasSession => _sessionId != null;

  public static void ResetConversation()
  {
    if (IsRunning) return;
    _sessionId = null;
    ApprovalPolicy.EndConversation();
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
  public static void Start(string prompt, bool newConversation, string? displayText = null, bool passThrough = false)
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
      Product = Product,
      SessionId = _sessionId,
      PassThrough = passThrough,
    };
    // Claude Code's file tools: reads limited to the folders queries may read, writes to the drawing's own folders
    // (docs/features/native-file-access.md)
    if (!passThrough)
    {
      var (roots, writeRoots) = FileRoots();
      launch.FileRoots.AddRange(roots);
      FileTools.Roots = roots;
      FileTools.WriteRoots = writeRoots;
      // Files the palette can't handle are pointed at the connectors that are on
      FileTools.Connectors = ConnectorCatalog.Enabled.Select(c => c.DisplayName).ToList();
      if (roots.Count > 0) launch.SystemPrompt.Add(FileTools.SystemPromptLine(roots, writeRoots, FileTools.Connectors, ClaudePaths.WorkDir));
    }
    // A slash command goes to Claude Code exactly as typed, and only features that say so (model, history)
    // take part: the others would add lessons, selections or an attached view, or use up one-time state
    PaletteFeatures.ForEach(f => { if (!passThrough || f.AppliesToSlashCommands) f.BeforeLaunch(launch); });
    if (launch.Cancel)
    {
      var reason = launch.CancelReason;
      if (!string.IsNullOrWhiteSpace(reason)) ClaudePalette.Post(c => c.AppendError(reason));
      return;
    }

    var connectors = ConnectorCatalog.Enabled;
    var skills = SkillCatalog.Enabled;

    ProcessStartInfo startInfo;
    try
    {
      startInfo = BuildStartInfo(launch, connectors, skills);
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

    process.BeginErrorReadLine();
    process.StandardInput.Write(ClaudeLaunch.StdinPayload(launch));
    process.StandardInput.Close();

    var parser = new ClaudeStreamParser(new PaletteOutput(), connectors, skills)
    {
      EventReceived = evt => PaletteFeatures.ForEach(f => f.OnEvent(evt)),
      SkillsSeen = SkillCatalog.UpdateFromInit,
      UnexpectedServers = names =>
      {
        // Their tools could run under the user's own allow rules: end the turn before any tool call
        ClaudePalette.Post(c => c.AppendError(
          $"Stopped: {string.Join(", ", names)} loaded although it's turned off in the Connectors menu. " +
          "Click Refresh in the Connectors menu, then send your message again."));
        PluginLog.Write($"unexpected MCP servers in palette session: {string.Join(", ", names)}");
        Stop();
      },
      FooterNotes = evt =>
      {
        var notes = new List<string?>();
        PaletteFeatures.ForEach(f => notes.Add(f.FooterNote(evt)));
        return notes;
      },
    };
    _ = Task.Run(() => PumpOutputAsync(process, parser, stderr));
  }

  private static async Task PumpOutputAsync(Process process, ClaudeStreamParser parser, StringBuilder stderr)
  {
    bool sawResult = false;
    try
    {
      string? line;
      while ((line = await process.StandardOutput.ReadLineAsync()) != null)
      {
        if (parser.HandleLine(line)) sawResult = true;
        if (parser.SessionId != null) _sessionId = parser.SessionId;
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
          (errText.Length > 0 ? "\n" + ClaudeStreamParser.Tail(errText, 800) : ""));
      }
      c.SetBusy(false);
    });
  }

  /// <summary>"Autodesk Civil 3D 2027", from the install folder (e.g. C:\Program Files\Autodesk\AutoCAD 2027).</summary>
  private static string Product => _product ??= FindProduct();
  private static string? _product;

  private static string FindProduct()
  {
    try
    {
      var folder = Path.GetFileName(Path.GetDirectoryName(Environment.ProcessPath) ?? "");
      var year = System.Text.RegularExpressions.Regex.Match(folder, @"\b20\d\d\b");
      if (year.Success) return $"{ClaudeLaunch.DefaultProduct} {year.Value}";
    }
    catch
    {
      // Fall back to no year
    }
    return ClaudeLaunch.DefaultProduct;
  }

  private static string DescribeToolUse(string name, JsonObject? input) => ClaudeStreamParser.DescribeToolUse(name, input);

  /// <summary>
  /// The folders the file tools may read: the same as a query's (the active drawing's folder and 3 parents, its
  /// xrefs' folders, allowedReadFolders and the work folder), existing ones only. Writes: the drawing's and xrefs'
  /// folders only (see <see cref="FileTools.WriteRoots"/>). Main thread (reads the block table).
  /// </summary>
  private static (List<string> Read, List<string> Write) FileRoots()
  {
    var xrefs = new List<string>();
    string? drawing = null;
    try
    {
      var doc = App.DocumentManager.MdiActiveDocument;
      drawing = doc?.Name;
      if (doc != null)
      {
        using var tr = doc.Database.TransactionManager.StartOpenCloseTransaction();
        var bt = (Autodesk.AutoCAD.DatabaseServices.BlockTable)tr.GetObject(doc.Database.BlockTableId, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead);
        foreach (Autodesk.AutoCAD.DatabaseServices.ObjectId id in bt)
          if (tr.GetObject(id, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead) is Autodesk.AutoCAD.DatabaseServices.BlockTableRecord btr
              && btr.IsFromExternalReference && !string.IsNullOrEmpty(btr.PathName))
            xrefs.Add(btr.PathName);
        tr.Commit();
      }
    }
    catch (Exception ex)
    {
      PluginLog.Write("File tools: couldn't read the xref folders: " + ex.Message);
    }
    var work = ClaudePaths.WorkDir;
    var read = ScriptFileAccess.AllowedRoots(drawing, xrefs, ScriptFileAccess.ConfiguredFolders(work), work)
      .Where(Directory.Exists).ToList();
    var write = ScriptFileAccess.AllowedRoots(drawing, xrefs, Array.Empty<string>(), workDir: "")
      .Where(Directory.Exists).ToList();
    return (read, write);
  }

  private static ProcessStartInfo BuildStartInfo(
    LaunchContext launch, IReadOnlyList<ConnectorInfo> connectors, IReadOnlyList<SkillInfo> skills)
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

    var workDir = ClaudePaths.WorkDir;
    var configPath = Path.Combine(workDir, "mcp-config.json");
    var config = ClaudeLaunch.BuildMcpConfig(node, server, PluginRuntime.Port, LessonsBook.ProjectTerms(launch.Drawing));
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
    foreach (var a in ClaudeLaunch.BuildArgs(configPath, launch, connectors, skills)) psi.ArgumentList.Add(a);
    // Heavy modeling scripts can run for many minutes: let Claude Code wait for the MCP server's own
    // limits (CIVIL3D_RUN_TIMEOUT, 30 min by default) rather than its own, unless the user set one
    if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MCP_TOOL_TIMEOUT")))
      psi.Environment["MCP_TOOL_TIMEOUT"] = "3600000";
    return psi;
  }

  /// <summary>Sends parser output to the palette on the UI thread.</summary>
  private sealed class PaletteOutput : IClaudeOutput
  {
    public void Info(string text) => ClaudePalette.Post(c => c.AppendInfo(text));
    public void Error(string text) => ClaudePalette.Post(c => c.AppendError(text));
    public void Assistant(string text) => ClaudePalette.Post(c => c.AppendAssistant(text));
    public void ToolCall(string name, string summary, string? id, JsonObject? input) =>
      ClaudePalette.Post(c => c.AppendToolCall(name, summary, id, input));
    public void ToolResult(string? id, string result, bool isError) =>
      ClaudePalette.Post(c => c.AppendToolResult(id, result, isError));
    public void Footer(string text) => ClaudePalette.Post(c => c.AppendFooter(text));
    public void BeginThinking() => ClaudePalette.Post(c => c.BeginThinking());
    public void AppendThinking(string delta) => ClaudePalette.Post(c => c.AppendThinking(delta));
    public void EndThinking() => ClaudePalette.Post(c => c.EndThinking());
    public void ThinkingBlock(string text) => ClaudePalette.Post(c => c.AppendThinkingBlock(text));
    public void TextDelta(string delta) => ClaudePalette.Post(c => c.AppendTextDelta(delta));
    public void EndText() => ClaudePalette.Post(c => c.EndText());
    public void Activity(string? activity) => ClaudePalette.Post(c => c.SetActivity(activity));
    public void Tokens(int tokens) => ClaudePalette.Post(c => c.SetTokens(tokens));
  }
}

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>A connector or MCP server known to Claude Code (from `claude mcp list`).</summary>
internal sealed record ConnectorInfo(string Name, string Target, string Status)
{
  public const string ClaudeAiPrefix = "claude.ai ";

  /// <summary>claude.ai connectors are remote (an https URL); local servers are commands.</summary>
  public bool IsRemote => Target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                       || Target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

  public bool IsClaudeAi => Name.StartsWith(ClaudeAiPrefix, StringComparison.Ordinal);
  public bool IsConnected => Status == "connected";
  public bool NeedsAuth => Status == "needs-auth";
  public string DisplayName => IsClaudeAi ? Name[ClaudeAiPrefix.Length..] : Name;

  /// <summary>Claude Code's prefix for this server's tools, which also names the whole server in permission rules ("mcp__claude_ai_Microsoft_365").</summary>
  public string ToolPrefix => "mcp__" + Regex.Replace(Name, "[^A-Za-z0-9_-]", "_");

  /// <summary>
  /// Rough size of one tool's name, description and schema in the model's context, once loaded
  /// (measured: Microsoft 365's 47 tools took 39.8k, docs/features/connector-tool-search.md).
  /// </summary>
  public const int TokensPerTool = 850;

  /// <summary>"≈51k tokens" for a connector with 60 tools, or "" when its tools haven't been counted yet.</summary>
  public static string CostText(int? toolCount) =>
    toolCount is > 0 and var n ? "≈" + FormatTokens(n * TokensPerTool) + " tokens" : "";

  private static string FormatTokens(int tokens) => tokens >= 1000 ? $"{tokens / 1000.0:0.#}k" : tokens.ToString();
}

/// <summary>
/// The connectors the palette can turn on for Claude, and which ones the user has
/// turned on. The list comes from `claude mcp list` (slow: it health-checks every
/// server), so it is cached in a settings file and refreshed on request.
/// Which connectors are on is saved too, so they stay on across Civil 3D sessions: with tool search
/// (see ClaudeLaunch.UsesToolSearch) a connector's tools load only when Claude looks one up, so one
/// left on costs little. The tool counts are saved, to show each one's cost once loaded.
/// </summary>
internal static class ConnectorCatalog
{
  private const string SettingsFile = "palette-settings.json";

  private static readonly object Gate = new();
  private static List<ConnectorInfo> _known = new();
  private static readonly HashSet<string> _enabled = new(StringComparer.Ordinal);
  private static Dictionary<string, int> _toolCounts = new(StringComparer.Ordinal);
  private static bool _loaded;
  private static Task? _refresh;

  /// <summary>Raised (on a background thread) when a refresh finishes.</summary>
  public static event Action? Changed;

  public static bool IsRefreshing { get { lock (Gate) return _refresh is { IsCompleted: false }; } }

  public static string? LastError { get; private set; }

  /// <summary>Known connectors, excluding the palette's own civil3d server.</summary>
  public static IReadOnlyList<ConnectorInfo> Known
  {
    get { EnsureLoaded(); lock (Gate) return _known.ToList(); }
  }

  public static bool HasList { get { EnsureLoaded(); lock (Gate) return _known.Count > 0; } }

  public static bool IsEnabled(string name) { EnsureLoaded(); lock (Gate) return _enabled.Contains(name); }

  /// <summary>Connectors that are turned on and still in the known list.</summary>
  public static IReadOnlyList<ConnectorInfo> Enabled
  {
    get { EnsureLoaded(); lock (Gate) return _known.Where(c => _enabled.Contains(c.Name)).ToList(); }
  }

  public static void SetEnabled(string name, bool enabled)
  {
    EnsureLoaded();
    lock (Gate)
    {
      if (enabled ? _enabled.Add(name) : _enabled.Remove(name)) Save();
    }
  }

  public static void DisableAll()
  {
    EnsureLoaded();
    lock (Gate)
    {
      if (_enabled.Count == 0) return;
      _enabled.Clear();
      Save();
    }
  }

  /// <summary>How many tools the connector had the last time it was loaded; null if it never has been.</summary>
  public static int? ToolCount(string name)
  {
    EnsureLoaded();
    lock (Gate) return _toolCounts.TryGetValue(name, out var n) ? n : null;
  }

  /// <summary>
  /// Learn each connector's tool count from the tool names in a session's init event
  /// (mcp__server__tool). Only connectors that were loaded can be counted.
  /// </summary>
  public static void RecordToolCounts(IEnumerable<string> toolNames, IEnumerable<ConnectorInfo> loaded)
  {
    var counts = CountTools(toolNames, loaded);
    if (counts.Count == 0) return;
    EnsureLoaded();
    var changed = false;
    lock (Gate)
    {
      foreach (var (name, n) in counts)
      {
        if (_toolCounts.TryGetValue(name, out var old) && old == n) continue;
        _toolCounts[name] = n;
        changed = true;
      }
      if (changed) Save();
    }
    if (changed) Changed?.Invoke();
  }

  internal static Dictionary<string, int> CountTools(IEnumerable<string> toolNames, IEnumerable<ConnectorInfo> loaded)
  {
    var names = toolNames.ToList();
    var counts = new Dictionary<string, int>(StringComparer.Ordinal);
    foreach (var c in loaded)
    {
      var prefix = c.ToolPrefix + "__";
      var n = names.Count(t => t.StartsWith(prefix, StringComparison.Ordinal));
      if (n > 0) counts[c.Name] = n;
    }
    return counts;
  }

  /// <summary>Re-read the connector list from Claude Code in the background.</summary>
  public static void Refresh()
  {
    lock (Gate)
    {
      if (_refresh is { IsCompleted: false }) return;
      _refresh = Task.Run(RefreshCoreAsync);
    }
  }

  private static async Task RefreshCoreAsync()
  {
    try
    {
      var list = await RunMcpListAsync();
      EnsureLoaded();
      lock (Gate)
      {
        _known = list;
        Save();
      }
      LastError = null;
    }
    catch (Exception ex)
    {
      LastError = ex.Message;
    }
    Changed?.Invoke();
  }

  private static async Task<List<ConnectorInfo>> RunMcpListAsync()
  {
    var claude = ClaudePaths.FindClaude()
      ?? throw new InvalidOperationException("Could not find the Claude Code CLI (claude.exe).");

    var psi = new ProcessStartInfo(claude)
    {
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      StandardOutputEncoding = new UTF8Encoding(false),
      WorkingDirectory = ClaudePaths.WorkDir,
    };
    psi.ArgumentList.Add("mcp");
    psi.ArgumentList.Add("list");

    using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start Claude Code.");
    var stdoutTask = process.StandardOutput.ReadToEndAsync();
    _ = process.StandardError.ReadToEndAsync();

    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
    try
    {
      await process.WaitForExitAsync(timeout.Token);
    }
    catch (OperationCanceledException)
    {
      try { process.Kill(entireProcessTree: true); } catch { }
      throw new TimeoutException("Listing connectors took too long.");
    }

    return Parse(await stdoutTask);
  }

  // e.g. "claude.ai Microsoft 365: https://microsoft365.mcp.claude.com/mcp - ✔ Connected"
  private static readonly Regex Line = new(@"^(?<name>.+?): (?<target>.+) - (?<status>\S+ .+)$");

  internal static List<ConnectorInfo> Parse(string output)
  {
    var result = new List<ConnectorInfo>();
    foreach (var raw in output.Split('\n'))
    {
      var m = Line.Match(raw.Trim());
      if (!m.Success) continue;
      var name = m.Groups["name"].Value.Trim();
      if (name == ToolNames.Civil3dServer) continue; // the palette always runs its own civil3d server

      var statusText = m.Groups["status"].Value;
      var status =
        statusText.Contains("Connected", StringComparison.OrdinalIgnoreCase) ? "connected" :
        statusText.Contains("authentication", StringComparison.OrdinalIgnoreCase) ? "needs-auth" :
        statusText.Contains("Pending", StringComparison.OrdinalIgnoreCase) ? "pending" :
        "failed";
      result.Add(new ConnectorInfo(name, m.Groups["target"].Value.Trim(), status));
    }

    // claude.ai connectors first, then local servers; alphabetical within each
    return result.OrderBy(c => c.IsClaudeAi ? 0 : 1).ThenBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
  }

  /// <summary>
  /// Claude Code settings that load only the civil3d server and the enabled connectors.
  /// claude.ai connectors are matched by URL, local servers by name.
  /// </summary>
  public static JsonObject BuildAllowlistSettings(IEnumerable<ConnectorInfo> enabled)
  {
    var allowed = new JsonArray(new JsonObject { ["serverName"] = ToolNames.Civil3dServer });
    foreach (var c in enabled)
    {
      allowed.Add(c.IsRemote
        ? new JsonObject { ["serverUrl"] = c.Target }
        : new JsonObject { ["serverName"] = c.Name });
    }
    return new JsonObject { ["allowedMcpServers"] = allowed };
  }

  // ---- Persistence -----------------------------------------------------

  private static string SettingsPath => Path.Combine(ClaudePaths.WorkDir, SettingsFile);

  private static void EnsureLoaded()
  {
    lock (Gate)
    {
      if (_loaded) return;
      _loaded = true;
      try
      {
        if (!File.Exists(SettingsPath)) return;
        if (JsonNode.Parse(File.ReadAllText(SettingsPath)) is not JsonObject root) return;

        foreach (var name in (root["enabledConnectors"] as JsonArray ?? new JsonArray()).Select(n => n?.ToString()))
          if (!string.IsNullOrEmpty(name)) _enabled.Add(name);
        _toolCounts = (root["toolCounts"] as JsonObject)?
          .Where(kv => kv.Value is JsonValue v && v.TryGetValue<int>(out var n) && n > 0)
          .ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<int>(), StringComparer.Ordinal)
          ?? new Dictionary<string, int>(StringComparer.Ordinal);
        _known = (root["knownConnectors"] as JsonArray ?? new JsonArray())
          .OfType<JsonObject>()
          .Select(o => new ConnectorInfo(o["name"]?.ToString() ?? "", o["target"]?.ToString() ?? "", o["status"]?.ToString() ?? ""))
          .Where(c => c.Name.Length > 0 && c.Target.Length > 0)
          .ToList();
      }
      catch
      {
        // A damaged settings file just means starting with nothing enabled
      }
    }
  }

  private static void Save()
  {
    try
    {
      var root = new JsonObject
      {
        ["enabledConnectors"] = new JsonArray(_enabled.OrderBy(n => n, StringComparer.Ordinal).Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()),
        ["toolCounts"] = new JsonObject(_toolCounts.OrderBy(kv => kv.Key)
          .Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)JsonValue.Create(kv.Value)))),
        ["knownConnectors"] = new JsonArray(_known.Select(c => (JsonNode)new JsonObject
        {
          ["name"] = c.Name,
          ["target"] = c.Target,
          ["status"] = c.Status,
        }).ToArray()),
      };
      File.WriteAllText(SettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    catch
    {
      // Not fatal: the choice still applies for this Civil 3D session
    }
  }
}

/// <summary>Readable names for tool ids such as mcp__claude_ai_Microsoft_365__outlook_send_mail.</summary>
internal static class ToolNames
{
  /// <summary>Name of this repo's MCP server in the palette's private MCP config.</summary>
  public const string Civil3dServer = "civil3d";

  public static string Short(string toolName)
  {
    if (!toolName.StartsWith("mcp__", StringComparison.Ordinal)) return toolName;
    var parts = toolName.Split("__", 3);
    if (parts.Length < 3) return toolName;
    if (parts[1] == ToolNames.Civil3dServer) return parts[2];
    var server = parts[1].StartsWith("claude_ai_", StringComparison.Ordinal) ? parts[1]["claude_ai_".Length..] : parts[1];
    return $"{server.Replace('_', ' ')}: {parts[2]}";
  }
}

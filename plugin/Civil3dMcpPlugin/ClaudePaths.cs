namespace Civil3DMcpPlugin;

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

  /// <summary>
  /// The folder the plugin was built into. Civil3dMcpLoader runs a copy of the plugin from a temp
  /// folder (so the build output isn't locked) and passes the real folder here; otherwise it's
  /// the folder of this DLL.
  /// </summary>
  public static string? PluginDirectory =>
    AppDomain.CurrentDomain.GetData("Civil3dMcp.PluginDirectory") as string
    ?? Path.GetDirectoryName(typeof(ClaudePaths).Assembly.Location);

  /// <summary>Walks up from the plugin DLL to find the repo's build\index.js.</summary>
  public static string? FindMcpServer()
  {
    var fromEnv = FromEnv("CIVIL3D_MCP_SERVER");
    if (fromEnv != null) return fromEnv;

    var dir = PluginDirectory;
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

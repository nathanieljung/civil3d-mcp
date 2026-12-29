using System.Text.Json;
using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>
/// Records the script that is running, so a Civil 3D crash can be traced to it: the script's
/// title and code are written to running-script.json before it runs and the file is deleted when
/// it returns. If the file is still there when the plugin loads, Civil 3D closed mid-script; the
/// file moves to crashes\ for review. No AutoCAD types, so it's unit tested.
/// </summary>
internal static class ScriptCrashMarker
{
  public const string MarkerFile = "running-script.json";
  public const string CrashFolder = "crashes";

  /// <summary>The crash found when the plugin loaded, shown once by the palette.</summary>
  public static CrashReport? Pending { get; set; }

  internal sealed record CrashReport(string Title, bool ReadOnly, DateTime Started, string SavedTo);

  public static void Begin(string workDir, string title, bool readOnly, string code)
  {
    try
    {
      var marker = new JsonObject
      {
        ["title"] = title,
        ["readOnly"] = readOnly,
        ["started"] = DateTime.Now.ToString("o"),
        ["code"] = code,
      };
      File.WriteAllText(Path.Combine(workDir, MarkerFile), marker.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    catch
    {
      // A marker is a diagnostic aid: never block the script
    }
  }

  public static void End(string workDir)
  {
    try { File.Delete(Path.Combine(workDir, MarkerFile)); } catch { }
  }

  /// <summary>A marker left by a crash, moved to crashes\; null when the last script returned.</summary>
  public static CrashReport? Recover(string workDir)
  {
    var marker = Path.Combine(workDir, MarkerFile);
    try
    {
      if (!File.Exists(marker)) return null;
      string title = "a script";
      bool readOnly = false;
      DateTime started = File.GetLastWriteTime(marker);
      try
      {
        if (JsonNode.Parse(File.ReadAllText(marker)) is JsonObject root)
        {
          title = root["title"]?.ToString() is { Length: > 0 } t ? t : title;
          readOnly = root["readOnly"]?.GetValue<bool>() ?? false;
          if (DateTime.TryParse(root["started"]?.ToString(), out var s)) started = s;
        }
      }
      catch { /* a half-written marker still means a crash */ }

      var folder = Path.Combine(workDir, CrashFolder);
      Directory.CreateDirectory(folder);
      var saved = Path.Combine(folder, $"{started:yyyy-MM-dd HHmmss}.json");
      File.Move(marker, saved, overwrite: true);
      return new CrashReport(title, readOnly, started, saved);
    }
    catch
    {
      return null;
    }
  }
}

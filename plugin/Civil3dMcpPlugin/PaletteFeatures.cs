using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;

namespace Civil3DMcpPlugin;

/// <summary>
/// An optional palette feature (undo, prompt library, model picker…). Each feature lives in
/// its own file and is found by reflection, so adding one doesn't touch the palette, the
/// session or the conversation log. Every member has a default that does nothing.
/// </summary>
internal interface IPaletteFeature
{
  /// <summary>Position among the features (toolbar order, launch order). Lower comes first.</summary>
  int Order => 100;

  /// <summary>Once, when the plugin loads (main thread), e.g. to register commands.</summary>
  void OnPluginLoaded() { }

  /// <summary>
  /// Once, when the palette is created (UI thread): add toolbar items and input accessories,
  /// subscribe to the conversation's events.
  /// </summary>
  void Attach(ClaudePaletteControl palette) { }

  /// <summary>
  /// True when <see cref="BeforeLaunch"/> should also run for a Claude Code slash command (/context, /cost,
  /// /compact). Most features add content or use up one-time state (an attached view, a pending note), which
  /// a command must not consume, so the default is false.
  /// </summary>
  bool AppliesToSlashCommands => false;

  /// <summary>Before each Claude turn starts (main thread): add arguments, settings, system prompt or content.</summary>
  void BeforeLaunch(LaunchContext launch) { }

  /// <summary>
  /// Commands this feature adds to the message box's "/" list. Read each time the list opens, so a
  /// command's preview can show current state. Palette commands win over saved commands with the same name.
  /// </summary>
  IEnumerable<SlashCommand> SlashCommands => Array.Empty<SlashCommand>();

  /// <summary>Every stream-json event from Claude Code (output thread: post to the UI to touch controls).</summary>
  void OnEvent(JsonObject evt) { }

  /// <summary>Extra text for the turn's "done in 4.2s" footer, from the final result event (output thread).</summary>
  string? FooterNote(JsonObject resultEvent) => null;
}

/// <summary>A write to the drawing, reported by <see cref="CivilExecution"/> (main thread, in the command context).</summary>
internal sealed class WriteOperation
{
  public required Document Document { get; init; }

  /// <summary>The C# code being run, when the write comes from executeCode.</summary>
  public string? Code { get; init; }

  /// <summary>Set once the write finished: true when the transaction was committed.</summary>
  public bool Committed { get; internal set; }

  /// <summary>Somewhere for features to keep their own state between start and end.</summary>
  public Dictionary<string, object> Data { get; } = new();
}

/// <summary>Finds the features and calls them, keeping one feature's failure from breaking the palette.</summary>
internal static class PaletteFeatures
{
  private static IReadOnlyList<IPaletteFeature>? _all;

  public static IReadOnlyList<IPaletteFeature> All => _all ??= Discover();

  private static IReadOnlyList<IPaletteFeature> Discover()
  {
    var list = new List<IPaletteFeature>();
    foreach (var type in typeof(IPaletteFeature).Assembly.GetTypes()
               .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IPaletteFeature).IsAssignableFrom(t))
               .OrderBy(t => t.FullName, StringComparer.Ordinal))
    {
      try
      {
        if (Activator.CreateInstance(type, nonPublic: true) is IPaletteFeature feature) list.Add(feature);
      }
      catch (Exception ex)
      {
        PluginLog.Write($"palette feature {type.Name} failed to load: {ex.Message}");
      }
    }
    return list.OrderBy(f => f.Order).ToList();
  }

  /// <summary>Call every feature; a feature that throws is reported in the palette and skipped.</summary>
  public static void ForEach(Action<IPaletteFeature> action)
  {
    foreach (var feature in All)
    {
      try
      {
        action(feature);
      }
      catch (Exception ex)
      {
        var name = feature.GetType().Name;
        ClaudePalette.Post(c => c.AppendError($"{name}: {ex.Message}"));
      }
    }
  }
}

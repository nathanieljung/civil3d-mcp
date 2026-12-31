using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>Everything about the Claude Code process for one turn that a feature may adjust.</summary>
internal sealed class LaunchContext
{
  /// <summary>The prompt text sent to Claude.</summary>
  public required string Prompt { get; set; }

  /// <summary>What the palette shows as "You: …" (defaults to the prompt).</summary>
  public string? DisplayText { get; set; }

  public required bool NewConversation { get; init; }

  /// <summary>Full path of the active drawing ("" when none is open).</summary>
  public required string Drawing { get; init; }

  /// <summary>The product Claude is told it runs in, e.g. "Autodesk Civil 3D 2027".</summary>
  public string Product { get; init; } = ClaudeLaunch.DefaultProduct;

  /// <summary>The Claude Code session this turn continues (null for a new conversation).</summary>
  public string? SessionId { get; set; }

  /// <summary>Extra content blocks (e.g. images) sent with the prompt.</summary>
  public List<JsonObject> Content { get; } = new();

  /// <summary>Extra sentences for the system prompt.</summary>
  public List<string> SystemPrompt { get; } = new();

  /// <summary>Extra command-line arguments.</summary>
  public List<string> Args { get; } = new();

  /// <summary>Extra tools that run without approval (--allowedTools).</summary>
  public List<string> AllowedTools { get; } = new();

  /// <summary>
  /// The folders Claude Code's file tools may read this turn: the drawing's project folders, as for queries (writes
  /// are narrower, see <see cref="FileTools.WriteRoots"/>). Empty: no file tools. See <see cref="FileTools"/>.
  /// </summary>
  public List<string> FileRoots { get; } = new();

  /// <summary>civil3d_query asks for approval too, instead of running automatically.</summary>
  public bool ApproveReads { get; set; }

  /// <summary>This turn carries out a plan the user approved (Plan first's Go).</summary>
  public bool PlanApproved { get; set; }

  /// <summary>Tools Claude can't use this turn (--disallowedTools).</summary>
  public List<string> DisallowedTools { get; } = new();

  /// <summary>Merged into the --settings JSON.</summary>
  public JsonObject Settings { get; } = new();

  /// <summary>
  /// This turn sends a Claude Code slash command (/context, /cost, /compact) as it is, with no model turn.
  /// Only features with <see cref="IPaletteFeature.AppliesToSlashCommands"/> run for it.
  /// </summary>
  public bool PassThrough { get; init; }

  /// <summary>Set to stop the turn from starting; <see cref="CancelReason"/> is shown as an error.</summary>
  public bool Cancel { get; set; }
  public string? CancelReason { get; set; }
}

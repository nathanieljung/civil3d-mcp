using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using Turn = Civil3DMcpPlugin.ConversationLog.Turn;
using TurnAction = Civil3DMcpPlugin.ConversationLog.TurnAction;

namespace Civil3DMcpPlugin;

/// <summary>
/// "Plan first": while the toggle is on, Claude may read the drawing but not change it,
/// and answers with a numbered plan. The plan turn gets "Go" (run the plan, with the usual
/// approvals) and "Adjust plan" links.
/// </summary>
internal sealed class PlanFirstFeature : IPaletteFeature
{
  private const string SettingsFile = "palette-plan.json";
  private const string PlanKey = "planFirst";
  private const string LinksKey = "planFirst.links";
  private const string ExecuteTool = "mcp__" + ClaudeSession.McpServerName + "__civil3d_execute";

  private ClaudePaletteControl? _palette;
  private ToolStripButton? _button;
  private bool _enabled;
  private bool _pendingPlan;   // set by BeforeLaunch, attached to the turn in TurnStarted
  private bool _allowOnce;     // "Go": the next launch may change the drawing

  public int Order => 30;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    _enabled = Load();

    _button = new ToolStripButton("Plan first")
    {
      CheckOnClick = true,
      Checked = _enabled,
      ToolTipText = "Claude reads the drawing and replies with a numbered plan instead of making changes.\n" +
                    "Click Go under the plan to carry it out (each change still asks for your approval).",
    };
    _button.CheckedChanged += (_, _) =>
    {
      _enabled = _button.Checked;
      Save(_enabled);
    };
    palette.AddToolbarItem(_button);

    palette.Conversation.TurnStarted += OnTurnStarted;
    palette.Conversation.TurnEnded += OnTurnEnded;
    palette.BusyChanged += _ => UpdateLinks();
  }

  public void BeforeLaunch(LaunchContext launch)
  {
    bool allow = _allowOnce;
    _allowOnce = false;
    _pendingPlan = _enabled && !allow;
    if (!_pendingPlan) return;

    launch.DisallowedTools.Add(ExecuteTool);
    launch.SystemPrompt.Add(
      "The user turned on \"Plan first\": do not change the drawing in this turn (civil3d_execute is unavailable). " +
      "Inspect the drawing with civil3d_query as needed, then reply with a short numbered plan of the changes you " +
      "would make, and end by asking the user to approve or adjust it.");
  }

  private void OnTurnStarted(Turn turn)
  {
    if (_pendingPlan) turn.Data[PlanKey] = true;
    _pendingPlan = false;
  }

  private void OnTurnEnded(Turn turn)
  {
    if (_palette == null || !turn.Data.ContainsKey(PlanKey)) return;
    // No reply (stopped, failed): nothing to approve
    if (turn.TextShown.Length == 0) return;

    var log = _palette.Conversation;
    var go = log.AddAction(turn, "Go", Go);
    var adjust = log.AddAction(turn, "Adjust plan", Adjust);
    turn.Data[LinksKey] = new[] { go, adjust };
    UpdateLinks();
  }

  private void Go(Turn turn)
  {
    if (_palette == null || _palette.IsBusy) return;
    Retire(turn);
    _allowOnce = true;
    _palette.Send("Go ahead with the plan.");
  }

  private void Adjust(Turn turn)
  {
    if (_palette == null) return;
    Retire(turn);
    _palette.InputText = "Change the plan: ";
    _palette.FocusInput();
  }

  /// <summary>A plan's links are used once.</summary>
  private void Retire(Turn turn)
  {
    if (turn.Data.TryGetValue(LinksKey, out var value) && value is TurnAction[] links)
    {
      foreach (var link in links) link.Enabled = false;
      turn.Data.Remove(LinksKey);
      _palette?.Conversation.Refresh(turn);
    }
  }

  /// <summary>"Go" can't start a turn while Claude is busy.</summary>
  private void UpdateLinks()
  {
    if (_palette == null) return;
    bool busy = _palette.IsBusy;
    foreach (var turn in _palette.Conversation.Turns)
    {
      if (!turn.Data.TryGetValue(LinksKey, out var value) || value is not TurnAction[] links) continue;
      var go = links[0];
      if (go.Enabled == !busy) continue;
      go.Enabled = !busy;
      _palette.Conversation.Refresh(turn);
    }
  }

  // ---- Persistence -----------------------------------------------------------

  private static string SettingsPath => Path.Combine(ClaudePaths.WorkDir, SettingsFile);

  private static bool Load()
  {
    try
    {
      return File.Exists(SettingsPath)
             && JsonNode.Parse(File.ReadAllText(SettingsPath)) is JsonObject root
             && root["planFirst"] is JsonValue v && v.TryGetValue<bool>(out var on) && on;
    }
    catch
    {
      return false;
    }
  }

  private static void Save(bool enabled)
  {
    try
    {
      var root = new JsonObject { ["planFirst"] = enabled };
      File.WriteAllText(SettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    catch
    {
      // Not fatal: the toggle still applies for this Civil 3D session
    }
  }
}

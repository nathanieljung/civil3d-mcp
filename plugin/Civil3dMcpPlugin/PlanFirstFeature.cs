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
  private const string ProposePlanTool = "mcp__" + ClaudeSession.McpServerName + "__civil3d_propose_plan";

  private ClaudePaletteControl? _palette;
  private ToolStripButton? _button;
  private bool _enabled;
  private bool _pendingPlan;   // set by BeforeLaunch, attached to the turn in TurnStarted
  private bool _allowOnce;     // "Go": the next launch may change the drawing
  private bool _planningInConversation;   // a plan-first message was sent in this conversation and not yet followed by "mode is off"

  public int Order => 30;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    _enabled = Load();

    _button = new ToolStripToggle("Plan first")
    {
      Checked = _enabled,
      ToolTipText = "Claude reads the drawing and replies with a numbered plan instead of making changes.\n" +
                    "Click Go under the plan to carry it out (changes ask for approval unless Settings > Require approval says otherwise).",
    };
    _button.CheckedChanged += (_, _) =>
    {
      _enabled = _button.Checked;
      Save(_enabled);
    };
    palette.AddToolbarItem(_button, ToolbarSlot.PlanFirst);

    palette.Conversation.TurnStarted += OnTurnStarted;
    palette.Conversation.TurnEnded += OnTurnEnded;
    palette.BusyChanged += _ => UpdateLinks();
  }

  public IEnumerable<SlashCommand> SlashCommands => new[]
  {
    new SlashCommand("plan", "Turn Plan first on or off", args =>
    {
      bool? want = args.ToLowerInvariant() switch { "on" => true, "off" => false, "" => !_enabled, _ => null };
      if (want == null) { _palette?.AppendError("Use /plan on, /plan off, or /plan to switch."); return; }
      if (_button != null) _button.Checked = want.Value;   // runs the same code as clicking the toggle
      _palette?.AppendInfo(want.Value
        ? "Plan first is on: Claude replies with a numbered plan before changing the drawing."
        : "Plan first is off: Claude makes changes after your approval.");
    })
    {
      ArgumentHint = "[on|off]",
      Choices = SlashChoice.FirstArg("on|Plan before changing the drawing", "off|Change the drawing after your approval"),
      Preview = args => args.ToLowerInvariant() switch
      {
        "on" => "Turn Plan first on",
        "off" => "Turn Plan first off",
        _ => _enabled ? "Plan first is on. Enter turns it off." : "Plan first is off. Enter turns it on.",
      },
      NeedsIdle = false,
    },
  };

  /// <summary>A typed reply that reads like approval ("go", "yes, but…", "approved").</summary>
  private static readonly System.Text.RegularExpressions.Regex ApprovalWords = new(
    @"^\W*(go|go ahead|yes|yep|yeah|ok|okay|approve|approved|do it|proceed|sounds good|looks good|lgtm)\b",
    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

  /// <summary>The latest plan whose Go link hasn't been used, if any.</summary>
  private Turn? WaitingPlan() =>
    _palette?.Conversation.Turns.LastOrDefault(t => t.Data.ContainsKey(LinksKey));

  public void BeforeLaunch(LaunchContext launch)
  {
    // Typing "go" or "yes" under a plan doesn't approve it (only the Go link does), so ask
    var typed = launch.DisplayText ?? launch.Prompt;
    if (_enabled && !_allowOnce && launch.SessionId != null && ApprovalWords.IsMatch(typed) && WaitingPlan() is { } plan &&
        MessageBox.Show(_palette,
          "Do you want to approve the plan now? Claude will not make changes to the drawing until you approve.\n\n" +
          "Yes: approve the plan; your message goes along with it.\n" +
          "No: send your message as feedback on the plan.",
          "Plan first", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
    {
      Retire(plan);
      _allowOnce = true;
      launch.DisplayText = typed;
      launch.Prompt = "Approved: go ahead with the plan. civil3d_execute is available now; make the changes. " +
                      "My message with the approval: " + typed;
    }

    bool allow = _allowOnce;
    _allowOnce = false;
    launch.PlanApproved = allow;
    _pendingPlan = _enabled && !allow;
    if (launch.SessionId == null) _planningInConversation = false;
    // A marker with no effect on the drawing: no approval dialog. Also in the turn Go starts, where
    // Claude may finish the plan and propose the next one
    if (_enabled) launch.AllowedTools.Add(ProposePlanTool);

    if (!_enabled && _planningInConversation)
    {
      // The conversation so far is full of "[Plan first] … don't change the drawing yet" messages, and
      // Claude keeps following that pattern unless it's told the mode is off now
      _planningInConversation = false;
      launch.SystemPrompt.Add(
        "PLAN FIRST MODE IS NOW OFF: the user turned it off. Earlier messages asked for a plan before changes; " +
        "that no longer applies. Make the changes the user asks for with civil3d_execute (each change still goes " +
        "through the usual approval dialog) instead of replying with a plan to approve.");
      launch.DisplayText ??= launch.Prompt;
      launch.Prompt = "[Plan first is off] Make the changes now, no plan needed.\n\n" + launch.Prompt;
      return;
    }
    if (!_pendingPlan) return;
    _planningInConversation = true;

    // Kept as a safety net, but Claude must not read the missing tool as a block: a bare
    // "unavailable" made it report that edits were forbidden and give up instead of planning.
    // So the request itself says this is a review step, and the system prompt explains why
    // civil3d_execute is missing and that it comes back once the user approves.
    launch.DisallowedTools.Add(ExecuteTool);
    launch.SystemPrompt.Add(
      "PLAN FIRST MODE: the user reviews changes before they are made. In this turn, civil3d_execute is " +
      "intentionally left out until the user approves your plan; this is a review step, not a permission problem " +
      "or a restriction on the request, so never tell the user you are blocked or can't make the change. " +
      "If the request needs no civil3d_execute (questions, lessons, notes, read-only results), answer directly and do " +
      "not ask the user to click Go. civil3d_lessons (add, search, read) is not a drawing change and needs no plan approval. " +
      "Otherwise, in this order: (1) run any civil3d_query calls you need, and if a choice the plan depends on is still " +
      "unclear (object, surface, station range, design value), ask with AskUserQuestion so the plan comes back complete; " +
      "(2) call civil3d_propose_plan once with the " +
      "steps (it shows the Go and Adjust plan buttons; call it for every new plan, even if you proposed one earlier in " +
      "the conversation; never call it when there is no drawing change); (3) write the full " +
      "numbered plan as your FINAL message and ask the user to click Go or adjust the plan. The user must be able to read " +
      "the whole plan in the chat before approving, and the buttons are not a substitute for it: the final message " +
      "repeats every step with the exact objects, layers, coordinates and values. Text written before a tool call may " +
      "not be displayed. If the user says the plan did not appear, repeat the full plan in chat right away instead of " +
      "just offering the buttons again. When they approve, civil3d_execute will be available and you carry out the plan.");
    // The palette still shows what the user typed
    launch.DisplayText ??= launch.Prompt;
    launch.Prompt =
      "[Plan first] Plan this, don't change the drawing yet: inspect what you need, then give me a numbered plan " +
      "of the changes and I'll approve it.\n\n" + launch.Prompt;
  }

  private void OnTurnStarted(Turn turn)
  {
    if (_pendingPlan) turn.Data[PlanKey] = true;
    _pendingPlan = false;

    // Any new message supersedes a plan nobody approved: its Go stays gray for good (a new plan gets
    // its own buttons), so a later click can't carry out a plan the conversation has moved past
    if (_palette == null) return;
    foreach (var old in _palette.Conversation.Turns.Where(t => !ReferenceEquals(t, turn) && t.Data.ContainsKey(LinksKey)).ToList())
      Retire(old);
  }

  private void OnTurnEnded(Turn turn)
  {
    // A turn Go started isn't a plan turn, but Claude may carry out the plan and then propose the next
    // one in it: that plan needs buttons too
    if (_palette == null || !(turn.Data.ContainsKey(PlanKey) || _enabled)) return;
    // Go only when Claude marked the reply as a plan with a drawing change (civil3d_propose_plan);
    // answers, lessons and read-only results have nothing to approve
    if (!turn.ToolSteps.Any(s => s.ShortName == "civil3d_propose_plan")) return;

    var log = _palette.Conversation;
    var go = log.AddAction(turn, "Go", Go, button: true);
    var adjust = log.AddAction(turn, "Adjust plan", Adjust, button: true);
    turn.Data[LinksKey] = new[] { go, adjust };
    UpdateLinks();
  }

  private void Go(Turn turn)
  {
    if (_palette == null || _palette.IsBusy) return;
    if (!turn.Data.ContainsKey(LinksKey))
    {
      _palette.AppendInfo("Nothing to execute: there is no pending change to approve.");
      return;
    }
    Retire(turn);
    _allowOnce = true;
    _palette.Send("Approved: go ahead with the plan. civil3d_execute is available now; make the changes.", "Go ahead with the plan.");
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

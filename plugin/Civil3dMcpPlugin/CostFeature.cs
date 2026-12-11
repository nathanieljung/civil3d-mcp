using System.Drawing;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// What each message costs, and an optional spending cap per message.
/// Each task's footer gets "context 48.2k · output 1.2k · $0.04": how big the conversation is
/// (what the last model call read), what Claude wrote, and the cost. The "Cost" toolbar menu
/// shows the full token breakdown and totals for the conversation and this Civil 3D session, and
/// sets the cap (claude --max-budget-usd, which stops the message when it is reached).
///
/// Why not the result's input total: every tool call sends the whole context to the model again,
/// so a message with 15 tool calls reads the context 15 times. That total is right for billing,
/// but almost all of it is cheap cache reads and it says nothing about the context's size.
///
/// The user's Claude plan (Settings) decides what is shown: on a Pro, Max, Team or Enterprise
/// seat usage is included, so only tokens are shown and no dollar cap is applied.
/// </summary>
internal sealed class CostFeature : IPaletteFeature, ISettingsProvider
{
  /// <summary>The user's Claude plan, as saved.</summary>
  private enum Plan { NotSet, ProMax, TeamEnterprise, PayPerUse }

  private static readonly (Plan Plan, string Label, string Hint)[] Plans =
  {
    (Plan.ProMax, "Claude Pro or Max", "Usage is included in the subscription. Heavy use counts toward its usage limits."),
    (Plan.TeamEnterprise, "Claude Team or Enterprise seat", "Usage is included in your seat. Heavy use counts toward its usage limits."),
    (Plan.PayPerUse, "Pay per use", "An API key, Console credits or usage-based billing: each message is billed."),
    (Plan.NotSet, "Not sure", "Shows estimated costs at API prices; they may not be what you pay."),
  };

  private const string PlanSection = "Claude plan";

  private const string SettingsFile = "palette-cost.json";
  private static readonly decimal[] CapChoices = { 0.25m, 0.50m, 1m, 2m };

  private readonly object _gate = new();
  private decimal? _cap;
  private double _conversationCost;
  private double _sessionCost;
  private int _conversationMessages;
  private double _conversationTokens;
  private double _sessionTokens;
  private TokenUse _conversationUse;  // breakdown of _conversationTokens
  private double _context;            // input of the latest model call: the conversation's size
  private double? _contextWindow;     // the model's limit, when Claude Code reports it
  private Plan _plan = Plan.NotSet;
  private string? _sessionId;      // the Claude Code conversation the totals belong to
  private decimal? _capThisTurn;   // the cap the running message was started with
  private ToolStripDropDownButton? _button;

  public int Order => 40;

  public CostFeature() => Load();

  public void Attach(ClaudePaletteControl palette)
  {
    var menu = new ContextMenuStrip { ShowItemToolTips = true };
    _button = new ToolStripDropDownButton { DropDown = menu, ToolTipText = "What Claude has cost, and a spending cap per message" };
    menu.Opening += (_, _) => Rebuild(menu);
    menu.ItemClicked += (_, e) =>
    {
      switch (e.ClickedItem?.Tag)
      {
        case CapChoice c:
          lock (_gate) _cap = c.Amount;
          break;
        case CustomCap:
          // Let the menu close before showing the dialog
          palette.BeginInvoke(() => AskCustomCap(palette));
          return;
        case ChangePlan:
          palette.BeginInvoke(() => SettingsFeature.Open(PlanSection));
          return;
        default:
          return;
      }
      Save();
      UpdateButton();
    };
    UpdateButton();
    palette.AddToolbarItem(_button, ToolbarSlot.Usage);
  }

  /// <summary>Usage is included in the plan: show tokens, not dollars, and apply no cap.</summary>
  private bool Included
  {
    get { lock (_gate) return _plan is Plan.ProMax or Plan.TeamEnterprise; }
  }

  public void BeforeLaunch(LaunchContext launch)
  {
    decimal? cap;
    bool included = Included;
    lock (_gate)
    {
      cap = included ? null : _cap;
      _capThisTurn = cap;
      // A new conversation starts its total from zero
      if (launch.SessionId == null) ResetConversation();
    }
    if (cap != null) launch.Args.AddRange(new[] { "--max-budget-usd", cap.Value.ToString(CultureInfo.InvariantCulture) });
  }

  public void OnEvent(JsonObject evt)
  {
    switch (evt["type"]?.ToString())
    {
      case "system" when evt["subtype"]?.ToString() == "init":
      {
        // A different session (New, or a resumed older conversation) has its own total
        var sid = evt["session_id"]?.ToString();
        lock (_gate)
        {
          if (sid != null && _sessionId != null && sid != _sessionId) ResetConversation();
          _sessionId = sid ?? _sessionId;
        }
        break;
      }

      // Each model call's usage. A subagent's calls (parent_tool_use_id set) have their own context.
      case "assistant" when evt["parent_tool_use_id"] is null:
      {
        if (evt["message"]?["usage"] is JsonObject usage && TokensRead(usage) is > 0 and var read)
        {
          lock (_gate) _context = read;
          UiThread.Post(UpdateButton);
        }
        break;
      }

      case "result":
      {
        // Counted for every result, including messages stopped by an error or the cap
        var use = evt["usage"] is JsonObject usage ? TokenUse.From(usage) : default;
        double tokens = use.Total;
        double cost = Number(evt["total_cost_usd"]) ?? 0;
        double? window = ContextWindow(evt);
        lock (_gate)
        {
          _conversationUse += use;
          if (window != null) _contextWindow = window;
          _conversationCost += cost;
          _sessionCost += cost;
          _conversationTokens += tokens;
          _sessionTokens += tokens;
          _conversationMessages++;
        }
        UiThread.Post(UpdateButton);

        if (evt["subtype"]?.ToString() == "error_max_budget_usd")
        {
          decimal? cap;
          lock (_gate) cap = _capThisTurn;
          var limit = cap is { } c ? $" of {Money(c)}" : "";
          ClaudePalette.Post(p => p.AppendError(
            $"Claude stopped at your spending cap{limit} for this message. Raise or remove the cap in the Cost menu, then ask it to continue."));
        }
        break;
      }
    }
  }

  public string? FooterNote(JsonObject resultEvent)
  {
    var parts = new List<string>();
    double context;
    double? window;
    lock (_gate) { context = _context; window = ContextWindow(resultEvent) ?? _contextWindow; }
    if (context > 0) parts.Add("context " + ContextText(context, window));
    if (resultEvent["usage"] is JsonObject usage && TokensWritten(usage) is > 0 and var written)
      parts.Add($"output {Tokens(written)}");
    // On an included plan a dollar figure would read as a bill
    if (!Included && Number(resultEvent["total_cost_usd"]) is double cost) parts.Add(Money((decimal)cost));
    return parts.Count == 0 ? null : string.Join(" · ", parts);
  }

  /// <summary>"48.2k", or "48.2k (24%)" when the model's context window is known.</summary>
  private static string ContextText(double context, double? window) =>
    Tokens(context) + (window is > 0 and var w ? $" ({Math.Min(100, context / w * 100):0}%)" : "");

  /// <summary>The model's context window from the result's modelUsage, when reported.</summary>
  private static double? ContextWindow(JsonObject resultEvent)
  {
    if (resultEvent["modelUsage"] is not JsonObject models) return null;
    double? best = null;
    foreach (var (_, model) in models)
    {
      if (model is JsonObject m && Number(m["contextWindow"]) is > 0 and var w) best = Math.Max(best ?? 0, w);
    }
    return best;
  }

  /// <summary>Tokens read, including cached context.</summary>
  private static double TokensRead(JsonObject usage) =>
    (Number(usage["input_tokens"]) ?? 0) + (Number(usage["cache_creation_input_tokens"]) ?? 0) + (Number(usage["cache_read_input_tokens"]) ?? 0);

  /// <summary>Claude's output, including thinking.</summary>
  private static double TokensWritten(JsonObject usage) => Number(usage["output_tokens"]) ?? 0;

  private void ResetConversation()
  {
    _conversationCost = 0;
    _conversationTokens = 0;
    _conversationMessages = 0;
    _conversationUse = default;
    _context = 0;
  }

  /// <summary>A usage block split the way it is billed.</summary>
  private readonly record struct TokenUse(double Input, double CacheWrite, double CacheRead, double Output)
  {
    public double Total => Input + CacheWrite + CacheRead + Output;

    public static TokenUse From(JsonObject usage) => new(
      Number(usage["input_tokens"]) ?? 0,
      Number(usage["cache_creation_input_tokens"]) ?? 0,
      Number(usage["cache_read_input_tokens"]) ?? 0,
      Number(usage["output_tokens"]) ?? 0);

    public static TokenUse operator +(TokenUse a, TokenUse b) =>
      new(a.Input + b.Input, a.CacheWrite + b.CacheWrite, a.CacheRead + b.CacheRead, a.Output + b.Output);
  }

  // ---- Settings --------------------------------------------------------------

  public int SettingsOrder => 10;

  public SettingsSection CreateSettings()
  {
    Plan current;
    lock (_gate) current = _plan;

    var panel = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    panel.Controls.Add(new Label
    {
      Text = "Which plan does your Claude Code login use? This only changes what the palette shows: " +
             "plans that include usage show tokens instead of dollar estimates.",
      AutoSize = true,
      MaximumSize = new Size(380, 0),
      Margin = new Padding(0, 0, 0, 6),
    });
    var buttons = new List<(RadioButton Button, Plan Plan)>();
    foreach (var (plan, label, hint) in Plans)
    {
      var radio = new RadioButton { Text = label, AutoSize = true, Checked = plan == current, Margin = new Padding(0, 2, 0, 0) };
      panel.Controls.Add(radio);
      panel.Controls.Add(new Label
      {
        Text = hint,
        AutoSize = true,
        MaximumSize = new Size(360, 0),
        ForeColor = SystemColors.GrayText,
        Margin = new Padding(18, 0, 0, 4),
      });
      buttons.Add((radio, plan));
    }

    return new SettingsSection
    {
      Title = PlanSection,
      Content = panel,
      Apply = () =>
      {
        var chosen = buttons.FirstOrDefault(b => b.Button.Checked).Plan;
        lock (_gate) _plan = chosen;
        Save();
        UpdateButton();
      },
    };
  }

  // ---- Menu ------------------------------------------------------------------

  private sealed record CapChoice(decimal? Amount);
  private sealed record CustomCap;

  private sealed record ChangePlan;

  private void Rebuild(ContextMenuStrip menu)
  {
    double conversation, session, conversationTokens, sessionTokens, context;
    double? window;
    TokenUse use;
    int messages;
    decimal? cap;
    Plan plan;
    lock (_gate)
    {
      conversation = _conversationCost; session = _sessionCost; messages = _conversationMessages; cap = _cap;
      conversationTokens = _conversationTokens; sessionTokens = _sessionTokens; plan = _plan;
      use = _conversationUse; context = _context; window = _contextWindow;
    }

    var items = menu.Items;
    items.Clear();
    string Count(int n) => n > 0 ? $" ({n} message{(n == 1 ? "" : "s")})" : "";

    // How big the conversation is, and where this conversation's tokens went
    if (context > 0)
    {
      items.Add(Heading("Context", menu.Font));
      items.Add(Info($"{Tokens(context)} tokens" + (window is > 0 and var w ? $" of {Tokens(w)} ({Math.Min(100, context / w * 100):0}%)" : "")));
      items.Add(new ToolStripSeparator());
    }
    if (use.Total > 0)
    {
      items.Add(Heading("Tokens this conversation", menu.Font));
      items.Add(Info($"New input: {Tokens(use.Input)}"));
      items.Add(Info($"Context cached: {Tokens(use.CacheWrite)}"));
      items.Add(Info($"Context re-read from cache: {Tokens(use.CacheRead)}"));
      items.Add(Info($"Output (incl. thinking): {Tokens(use.Output)}"));
      items.Add(Note("Every tool call re-reads the whole context, so re-reads add up fast.\nThey cost about a tenth of new input."));
      items.Add(new ToolStripSeparator());
    }

    if (plan is Plan.ProMax or Plan.TeamEnterprise)
    {
      var name = Plans.First(p => p.Plan == plan).Label;
      items.Add(Heading("Used", menu.Font));
      items.Add(Info($"This conversation: {Tokens(conversationTokens)} tokens" + Count(messages)));
      items.Add(Info($"Since Civil 3D started: {Tokens(sessionTokens)} tokens"));
      items.Add(new ToolStripSeparator());
      items.Add(Note($"Included in your {name} plan: no per-message cost.\nHeavy use counts toward the plan's usage limits."));
      items.Add(new ToolStripMenuItem("Change plan…") { Tag = new ChangePlan() });
      return;
    }

    items.Add(Heading("Spent", menu.Font));
    items.Add(Info($"This conversation: {Money((decimal)conversation)}" + (messages > 0 ? $" ({messages} message{(messages == 1 ? "" : "s")})" : "")));
    items.Add(Info($"Since Civil 3D started: {Money((decimal)session)}"));

    items.Add(new ToolStripSeparator());
    items.Add(Heading("Spending cap per message", menu.Font));
    items.Add(new ToolStripMenuItem("None") { Tag = new CapChoice(null), Checked = cap == null });
    foreach (var amount in CapChoices)
    {
      items.Add(new ToolStripMenuItem(Money(amount)) { Tag = new CapChoice(amount), Checked = cap == amount });
    }
    bool custom = cap != null && !CapChoices.Contains(cap.Value);
    items.Add(new ToolStripMenuItem(custom ? $"Custom ({Money(cap!.Value)})…" : "Custom…") { Tag = new CustomCap(), Checked = custom });

    items.Add(new ToolStripSeparator());
    items.Add(Note("Costs are Claude Code's estimates at list prices.\nA message that reaches the cap stops early."));
    items.Add(new ToolStripMenuItem(plan == Plan.NotSet ? "On a Pro, Max, Team or Enterprise plan? Set your plan…" : "Change plan…")
    {
      Tag = new ChangePlan(),
      ToolTipText = "Plans that include usage show tokens instead of dollar estimates.",
    });
  }

  private void AskCustomCap(ClaudePaletteControl palette)
  {
    decimal? current;
    lock (_gate) current = _cap;

    using var form = new Form
    {
      Text = "Spending cap",
      FormBorderStyle = FormBorderStyle.FixedDialog,
      StartPosition = FormStartPosition.CenterParent,
      MinimizeBox = false,
      MaximizeBox = false,
      ShowInTaskbar = false,
      ClientSize = new Size(300, 110),
      Font = new Font("Segoe UI", 9f),
    };
    var label = new Label { Text = "Most a single message may spend, in US dollars:", Location = new Point(12, 12), AutoSize = true };
    var box = new TextBox
    {
      Location = new Point(12, 36),
      Width = 276,
      Text = (current ?? 1m).ToString("0.00", CultureInfo.InvariantCulture),
    };
    var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(132, 72), Width = 75 };
    var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(213, 72), Width = 75 };
    form.Controls.AddRange(new Control[] { label, box, ok, cancel });
    form.AcceptButton = ok;
    form.CancelButton = cancel;
    DialogTheme.Apply(form);

    while (form.ShowDialog(palette) == DialogResult.OK)
    {
      var text = box.Text.Trim().TrimStart('$');
      if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ||
          decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out amount))
      {
        if (amount > 0)
        {
          lock (_gate) _cap = Math.Max(0.01m, Math.Round(amount, 2));
          Save();
          UpdateButton();
          return;
        }
      }
      MessageBox.Show(form, "Enter an amount greater than zero, e.g. 0.75.", "Spending cap", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
  }

  private void UpdateButton()
  {
    if (_button == null) return;
    double conversation, context;
    double? window;
    decimal? cap;
    bool included = Included;
    lock (_gate) { conversation = _conversationCost; cap = _cap; context = _context; window = _contextWindow; }
    if (included)
    {
      // e.g. "context 48.2k (24%)": how big the conversation is
      _button.Text = context > 0 ? "context " + ContextText(context, window) : "Usage";
      _button.ToolTipText = "How much of the model's context the conversation uses; the menu has token totals (included in your plan)";
      return;
    }
    _button.ToolTipText = "What Claude has cost, and a spending cap per message";
    // e.g. "$0.31 (cap $1.00)": the conversation so far, and the cap when one is set
    var text = conversation > 0 ? Money((decimal)conversation) : "Cost";
    if (cap != null) text += $" (cap {Money(cap.Value)})";
    _button.Text = text;
  }

  private static ToolStripMenuItem Heading(string text, Font font) =>
    new(text) { Enabled = false, Font = new Font(font, FontStyle.Bold) };

  /// <summary>A line that reads normally but does nothing when clicked.</summary>
  private static ToolStripMenuItem Info(string text) => new(text) { ForeColor = SystemColors.ControlText };

  private static ToolStripMenuItem Note(string text) =>
    new(text) { Enabled = false, Font = new Font("Segoe UI", 8f, FontStyle.Italic) };

  private static double? Number(JsonNode? node) =>
    node is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

  private static string Tokens(double n) => n < 1000 ? ((int)n).ToString(CultureInfo.InvariantCulture) : (n / 1000).ToString("0.0", CultureInfo.InvariantCulture) + "k";

  /// <summary>"$0.04", or "$0.004" for amounts under a cent so tiny messages don't read as free.</summary>
  private static string Money(decimal amount) =>
    "$" + (amount > 0 && amount < 0.01m ? amount.ToString("0.000", CultureInfo.InvariantCulture) : amount.ToString("0.00", CultureInfo.InvariantCulture));

  // ---- Persistence -----------------------------------------------------------

  private static string SettingsPath => Path.Combine(ClaudePaths.WorkDir, SettingsFile);

  private void Load()
  {
    try
    {
      if (!File.Exists(SettingsPath) || JsonNode.Parse(File.ReadAllText(SettingsPath)) is not JsonObject root) return;
      if (root["capUsd"] is JsonValue v && v.TryGetValue<decimal>(out var cap) && cap > 0) _cap = cap;
      if (root["plan"] is JsonValue p && p.TryGetValue<string>(out var plan) && Enum.TryParse<Plan>(plan, out var parsed)) _plan = parsed;
    }
    catch
    {
      // A damaged settings file just means no cap
    }
  }

  private void Save()
  {
    try
    {
      JsonObject root;
      lock (_gate) root = new JsonObject { ["capUsd"] = _cap, ["plan"] = _plan.ToString() };
      File.WriteAllText(SettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    catch
    {
      // Not fatal: the cap still applies for this Civil 3D session
    }
  }
}

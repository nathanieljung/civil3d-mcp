using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// "Require approval" in the Settings dialog (which scripts and connector tools ask first, see
/// <see cref="ApprovalPolicy"/>), and a chip above the input whenever drawing scripts aren't on
/// Standard, or the user approved every change for the rest of the conversation.
/// </summary>
internal sealed class ApprovalSettingsFeature : IPaletteFeature, ISettingsProvider
{
  private static readonly (ApprovalMode Mode, string Label, string Hint)[] Modes =
  {
    (ApprovalMode.Strict, "Strict", "Every script and file read asks, including ones that only read the drawing. Connector tools follow their own setting below."),
    (ApprovalMode.Standard, "Standard", "Reading the drawing runs automatically; every change asks. (Default)"),
    (ApprovalMode.TrustPlans, "Trust approved plans", "After you click Go on a Plan first plan, its changes run without asking. Other changes ask."),
    (ApprovalMode.Off, "Off", "Changes run without asking. Use Undo in Civil 3D to reverse them."),
  };

  private static readonly (ConnectorApproval Mode, string Label)[] ConnectorModes =
  {
    (ConnectorApproval.Always, "Ask for every connector tool"),
    (ConnectorApproval.ChangesOnly, "Let reads run (search, list, get); ask before sending, creating, changing or deleting"),
  };

  private const string Section = "Require approval";
  private const string SettingsFile = "palette-approval.json";

  private readonly InputChip _chip = new();
  private string? _sessionId;   // the conversation "approve all" belongs to

  /// <summary>After Plan first (30), which marks the launches it approved.</summary>
  public int Order => 35;

  public int SettingsOrder => 7;

  public ApprovalSettingsFeature() => Load();

  public void Attach(ClaudePaletteControl palette)
  {
    // ✕ ends "approve all", or puts drawing scripts back on Standard; the text opens the settings
    _chip.Dismissed += () =>
    {
      if (ApprovalPolicy.ApprovingConversation)
      {
        ApprovalPolicy.Revoke();
        return;
      }
      ApprovalPolicy.Configure(ApprovalMode.Standard, ApprovalPolicy.Connectors, ApprovalPolicy.AskForRisky);
      Save();
    };
    _chip.TextClicked += () => SettingsFeature.Open(Section);
    palette.AddInputAccessory(_chip);
    ApprovalPolicy.Changed += () => UiThread.Post(UpdateChip);
    UpdateChip();
  }

  public void BeforeLaunch(LaunchContext launch)
  {
    // A new conversation, or a different one resumed: "approve all" was for the old one
    if (launch.SessionId == null || launch.SessionId != _sessionId) ApprovalPolicy.EndConversation();
    ApprovalPolicy.BeginTurn(launch.PlanApproved);

    if (ApprovalPolicy.Mode == ApprovalMode.Strict)
    {
      launch.ApproveReads = true;
      launch.SystemPrompt.Add("The user approves every civil3d_query call too, so batch your reads into few calls.");
    }
    else if (ApprovalPolicy.Mode == ApprovalMode.Off)
    {
      launch.SystemPrompt.Add(
        "The user turned approval off: most civil3d_execute calls run without a dialog (risky ones still ask). " +
        "Make only the changes asked for, and check with the user before deleting objects or changing many at once.");
    }
    if (ApprovalPolicy.Connectors == ConnectorApproval.ChangesOnly)
    {
      launch.SystemPrompt.Add("Connector tools that only read (search, list, get) run without a dialog; ones that send, create, change or delete ask.");
    }
  }

  public void OnEvent(JsonObject evt)
  {
    if (evt["type"]?.ToString() == "system" && evt["subtype"]?.ToString() == "init" && evt["session_id"]?.ToString() is { } sid)
    {
      if (_sessionId != null && sid != _sessionId) ApprovalPolicy.EndConversation();
      _sessionId = sid;
    }
  }

  // ---- Chip ------------------------------------------------------------------

  private void UpdateChip()
  {
    var mode = ApprovalPolicy.Mode;
    bool approvingAll = ApprovalPolicy.ApprovingConversation;
    bool show = approvingAll || mode != ApprovalMode.Standard;
    _chip.Visible = show;
    if (!show) return;

    var (text, tip) =
      approvingAll ? ("Approving all changes", "You approved every change for the rest of this conversation (risky scripts still ask).\nClick ✕ to be asked again.")
      : mode == ApprovalMode.Off ? ("Approval off", "Changes run without asking.\nClick ✕ to go back to Standard (every change asks).")
      : mode == ApprovalMode.TrustPlans ? ("Plans run without asking", "Changes after Go on a plan run without asking.\nClick ✕ to go back to Standard (every change asks).")
      : ("Strict approval", "Every script and file read asks first." +
         (ApprovalPolicy.Connectors == ConnectorApproval.ChangesOnly ? "\nConnector reads still run without asking (their own setting)." : "") +
         "\nClick ✕ to go back to Standard (reads run automatically).");
    _chip.SetText(text, tip + "\nClick the text for approval settings.");
    _chip.SetActive(true);
  }

  // ---- Settings --------------------------------------------------------------

  public SettingsSection CreateSettings()
  {
    var panel = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    Label Text(string text, bool hint = false, Padding? margin = null) => new()
    {
      Text = text,
      AutoSize = true,
      MaximumSize = new Size(hint ? 360 : 380, 0),
      ForeColor = hint ? SystemColors.GrayText : SystemColors.ControlText,
      Margin = margin ?? new Padding(0, 0, 0, 6),
    };

    // Drawing scripts
    panel.Controls.Add(Text("When should Claude ask before running a script in the drawing?"));
    var modeGroup = new Panel { AutoSize = true, Margin = Padding.Empty };
    var modeList = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
    modeGroup.Controls.Add(modeList);
    var modeButtons = new List<(RadioButton Button, ApprovalMode Mode)>();
    foreach (var (mode, label, hint) in Modes)
    {
      var radio = new RadioButton { Text = label, AutoSize = true, Checked = mode == ApprovalPolicy.Mode, Margin = new Padding(0, 2, 0, 0) };
      modeList.Controls.Add(radio);
      modeList.Controls.Add(Text(hint, hint: true, new Padding(18, 0, 0, 4)));
      modeButtons.Add((radio, mode));
    }
    panel.Controls.Add(modeGroup);

    var risky = new ToggleCheckBox
    {
      Text = "Always ask for risky scripts",
      AutoSize = true,
      Checked = ApprovalPolicy.AskForRisky,
      Margin = new Padding(0, 4, 0, 0),
    };
    panel.Controls.Add(risky);
    panel.Controls.Add(Text(
      "Deleting or purging objects, changing many objects in a loop, saving or opening drawings, running commands, " +
      "changing system variables or writing files asks even when approval is lowered.", hint: true, new Padding(18, 0, 0, 8)));

    // Connector tools (their own radio group)
    panel.Controls.Add(Text("Connector tools (Outlook, SharePoint, …):"));
    var connectorGroup = new Panel { AutoSize = true, Margin = Padding.Empty };
    var connectorList = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
    connectorGroup.Controls.Add(connectorList);
    var connectorButtons = new List<(RadioButton Button, ConnectorApproval Mode)>();
    foreach (var (mode, label) in ConnectorModes)
    {
      var radio = new RadioButton { Text = label, AutoSize = true, MaximumSize = new Size(380, 0), Checked = mode == ApprovalPolicy.Connectors, Margin = new Padding(0, 2, 0, 2) };
      connectorList.Controls.Add(radio);
      connectorButtons.Add((radio, mode));
    }
    panel.Controls.Add(connectorGroup);
    panel.Controls.Add(Text("Reads are judged by the tool's name; anything unclear asks. This applies in every mode above, " +
      "Strict included: to have connector reads ask too, choose \"Ask for every connector tool\". Applies from your next message.",
      hint: true, new Padding(0, 4, 0, 0)));

    return new SettingsSection
    {
      Title = Section,
      Content = panel,
      Apply = () =>
      {
        ApprovalPolicy.Configure(
          modeButtons.FirstOrDefault(b => b.Button.Checked).Mode,
          connectorButtons.FirstOrDefault(b => b.Button.Checked).Mode,
          risky.Checked);
        Save();
      },
    };
  }

  // ---- Persistence -----------------------------------------------------------

  private static string SettingsPath => Path.Combine(ClaudePaths.WorkDir, SettingsFile);

  private static void Load()
  {
    var mode = ApprovalMode.Standard;
    var connectors = ConnectorApproval.Always;
    bool risky = true;
    try
    {
      if (File.Exists(SettingsPath) && JsonNode.Parse(File.ReadAllText(SettingsPath)) is JsonObject root)
      {
        if (root["requireApproval"] is JsonValue m && m.TryGetValue<string>(out var text) && Enum.TryParse<ApprovalMode>(text, out var parsed)) mode = parsed;
        if (root["connectors"] is JsonValue c && c.TryGetValue<string>(out var ctext) && Enum.TryParse<ConnectorApproval>(ctext, out var cparsed)) connectors = cparsed;
        if (root["askForRisky"] is JsonValue r && r.TryGetValue<bool>(out var rv)) risky = rv;
      }
    }
    catch
    {
      // A damaged settings file means the defaults: changes ask
    }
    ApprovalPolicy.Configure(mode, connectors, risky);
  }

  private static void Save()
  {
    try
    {
      var root = new JsonObject
      {
        ["requireApproval"] = ApprovalPolicy.Mode.ToString(),
        ["connectors"] = ApprovalPolicy.Connectors.ToString(),
        ["askForRisky"] = ApprovalPolicy.AskForRisky,
      };
      File.WriteAllText(SettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    catch
    {
      // Not fatal: the setting still applies for this Civil 3D session
    }
  }
}

using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>Which drawing scripts show the approval dialog ("Require approval" in Settings).</summary>
internal enum ApprovalMode
{
  /// <summary>Every script asks, including civil3d_query reads.</summary>
  Strict,
  /// <summary>Reads run; every change asks.</summary>
  Standard,
  /// <summary>Changes made after Go on a Plan first plan run without asking; other changes ask.</summary>
  TrustPlans,
  /// <summary>Changes run without asking.</summary>
  Off,
}

/// <summary>Which connector tool calls show the approval dialog.</summary>
internal enum ConnectorApproval
{
  /// <summary>Every connector tool asks.</summary>
  Always,
  /// <summary>Tools that only read (search, list, get…) run; ones that send, create, change or delete ask.</summary>
  ChangesOnly,
}

/// <summary>What the dialog's buttons approve.</summary>
internal enum ApprovalScope { Once, RestOfMessage, RestOfConversation }

/// <summary>
/// Decides, for each permission request from Claude Code, whether to show the approval dialog.
/// Reads its settings and the per-turn and per-conversation approvals given in the dialog.
/// Thread-safe: requests arrive on the server thread, settings change on the UI thread.
/// </summary>
internal static class ApprovalPolicy
{
  private static readonly object Gate = new();
  private static ApprovalMode _mode = ApprovalMode.Standard;
  private static ConnectorApproval _connectors = ConnectorApproval.Always;
  private static bool _askForRisky = true;
  private static bool _planApprovedTurn;
  private static bool _restOfMessage;
  private static bool _restOfConversation;

  /// <summary>Settings or a dialog approval changed what asks (any thread).</summary>
  public static event Action? Changed;

  public static ApprovalMode Mode { get { lock (Gate) return _mode; } }
  public static ConnectorApproval Connectors { get { lock (Gate) return _connectors; } }
  public static bool AskForRisky { get { lock (Gate) return _askForRisky; } }

  /// <summary>The user approved every drawing change for the rest of this conversation.</summary>
  public static bool ApprovingConversation { get { lock (Gate) return _restOfConversation; } }

  /// <summary>Approval is below the default somewhere (for the toolbar badge).</summary>
  public static bool Lowered
  {
    get
    {
      lock (Gate)
        return _mode is ApprovalMode.TrustPlans or ApprovalMode.Off || _restOfConversation ||
               _connectors == ConnectorApproval.ChangesOnly || (!_askForRisky && _mode != ApprovalMode.Strict);
    }
  }

  public static void Configure(ApprovalMode mode, ConnectorApproval connectors, bool askForRisky)
  {
    lock (Gate) { _mode = mode; _connectors = connectors; _askForRisky = askForRisky; }
    Changed?.Invoke();
  }

  /// <summary>A turn starts: approvals for the previous message end.</summary>
  public static void BeginTurn(bool planApproved)
  {
    lock (Gate) { _planApprovedTurn = planApproved; _restOfMessage = false; }
  }

  /// <summary>New conversation (or a different one resumed): "approve all" ends.</summary>
  public static void EndConversation()
  {
    bool was;
    lock (Gate) { was = _restOfConversation; _restOfConversation = _restOfMessage = false; }
    if (was) Changed?.Invoke();
  }

  /// <summary>The user chose a wider approval in the dialog.</summary>
  public static void Grant(ApprovalScope scope)
  {
    lock (Gate)
    {
      if (scope == ApprovalScope.RestOfMessage) _restOfMessage = true;
      else if (scope == ApprovalScope.RestOfConversation) _restOfConversation = true;
      else return;
    }
    if (scope == ApprovalScope.RestOfConversation) Changed?.Invoke();
  }

  /// <summary>The user asked to be asked again (toolbar badge).</summary>
  public static void Revoke()
  {
    lock (Gate) _restOfConversation = _restOfMessage = false;
    Changed?.Invoke();
  }

  /// <summary>
  /// Whether a tool call asks. <see cref="Decision.Reason"/> says why it asks when approval was
  /// otherwise lowered (a risky script); <see cref="Decision.CanWiden"/> is false for tools the
  /// dialog's "approve the rest" buttons don't cover (connectors, skills).
  /// </summary>
  public static Decision Decide(string toolName, string? code)
  {
    var shortName = ToolNames.Short(toolName);
    lock (Gate)
    {
      bool widened = _restOfMessage || _restOfConversation;
      switch (shortName)
      {
        case "civil3d_execute":
        {
          bool lowered = widened || _mode == ApprovalMode.Off || (_mode == ApprovalMode.TrustPlans && _planApprovedTurn);
          if (!lowered) return Decision.AskUser();
          var risk = _askForRisky ? RiskOf(code) : null;
          return risk == null ? Decision.Auto() : Decision.AskUser($"this script {risk}");
        }
        case "civil3d_query":
          // Only asks in Strict, where it isn't auto-allowed
          return widened ? Decision.Auto() : Decision.AskUser();
      }
      if (toolName.StartsWith("mcp__", StringComparison.Ordinal) && !toolName.StartsWith("mcp__" + ToolNames.Civil3dServer + "__", StringComparison.Ordinal))
      {
        return _connectors == ConnectorApproval.ChangesOnly && IsReadOnlyTool(toolName)
          ? Decision.Auto()
          : Decision.AskUser(canWiden: false);
      }
      return Decision.AskUser(canWiden: false);
    }
  }

  /// <summary>
  /// Whether a file write (Write or Edit, already checked by path in <see cref="FileTools.DecideWrite"/>) asks.
  /// Follows the drawing-change mode, like civil3d_execute: Strict and Standard ask, Off and an approved plan's turn
  /// don't, and "approve the rest" covers it. <paramref name="risk"/> ("replaces an existing file") asks anyway
  /// when "Always ask for risky scripts" is on.
  /// </summary>
  public static Decision DecideWrite(string? risk)
  {
    lock (Gate)
    {
      bool lowered = _restOfMessage || _restOfConversation || _mode == ApprovalMode.Off || (_mode == ApprovalMode.TrustPlans && _planApprovedTurn);
      if (!lowered) return Decision.AskUser();
      return _askForRisky && risk != null ? Decision.AskUser($"this {risk}") : Decision.Auto();
    }
  }

  internal readonly record struct Decision(bool Ask, string? Reason, bool CanWiden)
  {
    public static Decision Auto() => new(false, null, false);
    public static Decision AskUser(string? reason = null, bool canWiden = true) => new(true, reason, canWiden);
  }

  // ---- Risky scripts -----------------------------------------------------------

  private static readonly (Regex Pattern, string Risk)[] RiskPatterns =
  {
    (Rx(@"\.\s*Erase\s*\(|\bDelete\w*\s*\("), "deletes objects"),
    (Rx(@"\bPurge\s*\("), "purges objects from the drawing"),
    (Rx(@"\b(DetachXref|BindXrefs|UnloadXrefs)\b"), "detaches, binds or unloads xrefs"),
    (Rx(@"\bSaveAs\b|\.\s*Save\s*\(|CloseAndSave|CloseAndDiscard|DocumentManager\s*\.\s*(Add|Open)"), "saves, closes or opens drawings"),
    (Rx(@"SendStringToExecute|\.\s*Command(Async)?\s*\(|PostCommand"), "runs AutoCAD commands"),
    (Rx(@"SetSystemVariable"), "changes system variables"),
    (Rx(@"\bFile\s*\.\s*(Write|Append|Create|Copy|Move|Replace|Open)|\bDirectory\s*\.\s*(Create|Move)|StreamWriter|FileStream"), "writes files"),
    // A loop whose body opens objects for write: changes many objects at once
    (Rx(@"\b(foreach|for)\s*\([^)]*\)\s*\{[^{}]*OpenMode\s*\.\s*ForWrite", RegexOptions.Singleline), "changes many objects in a loop"),
    (Rx(@"\bSelectAll\s*\("), "changes every object a selection finds"),
    // Section view band edits crashed Civil 3D and are blocked outright (ScriptGuard). Profile view
    // band edits have worked, but it's the same kind of API, so they ask
    (Rx(@"\bSet(Top|Bottom)BandItems\s*\(|\bProfile[12]Id\s*=(?!=)|\bGet(Top|Bottom)BandItems\s*\([\s\S]*\.\s*(RemoveAll|RemoveAt|Add)\s*\("), "edits profile view bands, an API that has crashed Civil 3D on section views"),
  };

  private static Regex Rx(string pattern, RegexOptions extra = RegexOptions.None) =>
    new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | extra, TimeSpan.FromSeconds(1));

  /// <summary>Why a script is risky ("deletes objects"), or null when nothing stands out.</summary>
  public static string? RiskOf(string? code)
  {
    if (string.IsNullOrWhiteSpace(code)) return null;
    foreach (var (pattern, risk) in RiskPatterns)
    {
      try { if (pattern.IsMatch(code)) return risk; }
      catch (RegexMatchTimeoutException) { return "could not be checked"; }
    }
    return null;
  }

  // ---- Connector tools -----------------------------------------------------------

  private static readonly HashSet<string> ChangeWords = new(StringComparer.OrdinalIgnoreCase)
  {
    "send", "create", "update", "delete", "remove", "upload", "move", "rename", "copy", "post", "reply", "forward",
    "modify", "trash", "untrash", "set", "add", "edit", "write", "insert", "append", "respond", "share", "unshare",
    "publish", "complete", "assign", "archive", "submit", "merge", "close", "cancel", "approve", "invite", "schedule",
    "draft", "batch", "import", "export", "save", "put", "patch", "run", "execute", "start", "stop", "sync", "change",
    "authenticate", "certify", "uncertify", "follow", "flatten", "rotate", "split", "extract",
  };

  private static readonly HashSet<string> ReadWords = new(StringComparer.OrdinalIgnoreCase)
  {
    "search", "list", "get", "read", "find", "fetch", "query", "view", "describe", "lookup", "check", "count",
    "preview", "info", "status", "summary", "render", "compare", "index", "availability", "me", "transcript",
  };

  /// <summary>
  /// A connector tool that only reads, judged by its name (outlook_email_search, get_meeting):
  /// a reading word and no changing word. Unknown names count as changes, so they ask.
  /// </summary>
  public static bool IsReadOnlyTool(string toolName)
  {
    var action = toolName.Split("__").Last();
    var words = Regex.Split(Regex.Replace(action, "([a-z])([A-Z])", "$1_$2"), "[^A-Za-z]+").Where(w => w.Length > 0).ToList();
    if (words.Any(ChangeWords.Contains)) return false;
    return words.Any(ReadWords.Contains);
  }
}

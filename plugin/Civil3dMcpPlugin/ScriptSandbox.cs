using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>
/// Security sandbox that validates C# code before execution.
/// Blocks potentially dangerous operations while allowing full Civil 3D API access.
/// </summary>
public static class ScriptSandbox
{
  /// <summary>Patterns that indicate dangerous operations.</summary>
  private static readonly (string Pattern, string Reason)[] BlockedPatterns = new[]
  {
    (@"System\.Diagnostics\.Process", "Process execution is not allowed"),
    (@"System\.IO\.File\.Delete", "File deletion is not allowed"),
    (@"System\.IO\.Directory\.Delete", "Directory deletion is not allowed"),
    (@"System\.Net\.Http", "HTTP requests are not allowed"),
    (@"System\.Net\.Sockets", "Socket operations are not allowed"),
    (@"System\.Reflection\.Assembly\.Load", "Dynamic assembly loading is not allowed"),
    (@"System\.Runtime\.InteropServices", "P/Invoke is not allowed"),
    (@"Environment\.Exit", "Process termination is not allowed"),
    (@"Registry\.", "Registry access is not allowed"),
    (@"Process\.Start", "Process execution is not allowed"),
    (@"AppDomain\.CreateDomain", "Creating AppDomains is not allowed"),
    (@"\bProcessStartInfo\b|\bnew\s+(System\.Diagnostics\.)?Process\s*\(", "Process execution is not allowed"),
    (@"\bWebClient\b|\bWebRequest\b|\bHttpClient\b|\bTcpClient\b|\bSystem\.Net\b", "Network access is not allowed"),
    (@"^\s*#\s*(r|load)\b", "#r and #load are not allowed: scripts can use only the assemblies Civil 3D already loaded"),
    (@"(^|[\\/""])\.claude([\\/""]|$)", "Scripts can't touch the .claude folder (Claude Code settings and memory). Record lessons with civil3d_lessons instead"),
  };

  /// <summary>
  /// Extra patterns blocked for read-only (civil3d_query) requests. Changes made
  /// through the outer transaction are rolled back automatically, so these target
  /// the ways a script could persist changes *outside* that transaction. MCP clients
  /// may auto-approve read-only calls, so this path must not be able to write.
  /// </summary>
  private static readonly (string Pattern, string Reason)[] ReadOnlyBlockedPatterns = new[]
  {
    (@"\.\s*Commit\s*\(", "Committing a transaction. In a query, call Abort() or just dispose the transaction instead, also for a side Database opened with ReadDwgFile"),
    (@"StartOpenCloseTransaction", "Open/close transactions bypass rollback. Use TransactionManager.StartTransaction() and Abort() it instead"),
    (@"\.\s*Open\s*\(\s*OpenMode", "Direct ObjectId.Open bypasses the transaction"),
    (@"\bSaveAs\b|\.\s*Save\s*\(|CloseAndSave|CloseAndDiscard", "Saving or closing drawings"),
    (@"SendStringToExecute|\.\s*Command(Async)?\s*\(|PostCommand", "Running AutoCAD commands"),
    (@"SetSystemVariable", "Changing system variables"),
    (@"DocumentManager\s*\.\s*(Add|Open)", "Opening or creating drawings"),
    (@"\bFile\s*\.\s*(Write|Append|Create|Copy|Move|Replace|Open)|\bDirectory\s*\.\s*(Create|Move)|StreamWriter|FileStream", "Writing files"),
    (@"System\s*\.\s*Reflection|\bGetMethod\s*\(|\bInvokeMember\b|\bdynamic\b", "Reflection/dynamic dispatch. Filter objects before projecting them to anonymous types instead of reading them back with dynamic; to learn a method's parameter types, call it with wrong argument types and read the CS1503/CS7036 error"),
    (@"\bApplication\s*\.\s*Quit", "Quitting the application"),
    (@"\bGetSectionSources\s*\(", "SampleLineGroup.GetSectionSources() opens the group for write and crashed Civil 3D (eNotOpenForWrite) from a query. Use civil3d_execute and open the group ForWrite"),
  };

  /// <summary>
  /// Validate code for a read-only request: base rules plus write-escape rules.
  /// </summary>
  public static void ValidateReadOnly(string code)
  {
    Validate(code);

    foreach (var (pattern, reason) in ReadOnlyBlockedPatterns)
    {
      if (Regex.IsMatch(code, pattern, RegexOptions.IgnoreCase))
      {
        throw new JsonRpcDispatchException(
          "CIVIL3D.READONLY_VIOLATION",
          $"Blocked in read-only query: {reason}. (A change that must persist needs civil3d_execute, which asks for approval.) Pattern: {pattern}"
        );
      }
    }
  }

  /// <summary>
  /// Validate code against the sandbox rules.
  /// Throws JsonRpcDispatchException if blocked patterns are found.
  /// </summary>
  public static void Validate(string code)
  {
    if (string.IsNullOrWhiteSpace(code))
    {
      throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        "Code cannot be empty."
      );
    }

    foreach (var (pattern, reason) in BlockedPatterns)
    {
      if (Regex.IsMatch(code, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline))
      {
        throw new JsonRpcDispatchException(
          "CIVIL3D.SANDBOX_VIOLATION",
          $"Script blocked: {reason}. Pattern: {pattern}"
        );
      }
    }
  }
}

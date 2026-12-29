using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;

namespace Civil3DMcpPlugin;

/// <summary>
/// Compiles and executes C# code snippets using Roslyn.
/// Provides full access to AutoCAD + Civil 3D APIs through ScriptContext globals.
/// Includes script caching for performance.
/// </summary>
public static class RoslynExecutor
{
  /// <summary>Compiled scripts that passed <see cref="ScriptGuard"/>, by mode and full code.</summary>
  private static readonly ConcurrentDictionary<(bool ReadOnly, string Code), Script<object>> _scriptCache = new();

  /// <summary>Max script execution time (default 120 seconds).</summary>
  public static TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(120);

  /// <summary>
  /// Build ScriptOptions with all necessary references and imports.
  /// </summary>
  private static ScriptOptions BuildOptions()
  {
    // Collect assemblies from the current AppDomain (Civil 3D loads everything)
    var loadedAssemblies = AppDomain.CurrentDomain.GetAssemblies()
      .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
      .ToArray();

    var options = ScriptOptions.Default
      .WithReferences(loadedAssemblies)
      .WithImports(
        // System
        "System",
        "System.Linq",
        "System.Collections.Generic",
        "System.Text",
        // AutoCAD
        "Autodesk.AutoCAD.ApplicationServices",
        "Autodesk.AutoCAD.DatabaseServices",
        "Autodesk.AutoCAD.EditorInput",
        "Autodesk.AutoCAD.Geometry",
        "Autodesk.AutoCAD.Runtime",
        // Civil 3D
        "Autodesk.Civil",
        "Autodesk.Civil.ApplicationServices",
        "Autodesk.Civil.DatabaseServices",
        "Autodesk.Civil.Settings",
        // Sheet set helpers (RenumberRule...) for the SheetSets global
        "Civil3DMcpPlugin.SheetSetModel"
      )
      .WithAllowUnsafe(false)
      // #r and #load resolve nothing: only the assemblies Civil 3D already loaded are usable
      .WithMetadataResolver(ScriptGuard.NoMetadataReferences.Instance)
      .WithSourceResolver(ScriptGuard.NoSourceReferences.Instance);

    return options;
  }

  /// <summary>
  /// Execute a C# code snippet with the given ScriptContext as globals.
  /// </summary>
  /// <param name="code">C# code to execute</param>
  /// <param name="context">Globals (Document, CivilDoc, Database, Transaction, Editor)</param>
  /// <param name="readOnly">A civil3d_query: stricter rules (no file access except the read helpers, no exports)</param>
  /// <returns>The script's return value, or null</returns>
  public static async Task<object?> ExecuteAsync(string code, ScriptContext context, bool readOnly = false)
  {
    // Fast text rules first: clear errors before compiling
    if (readOnly) ScriptSandbox.ValidateReadOnly(code);
    else ScriptSandbox.Validate(code);

    if (!_scriptCache.TryGetValue((readOnly, code), out var script))
    {
      // Entity/DBObject aliases: both AutoCAD and Civil 3D define them (see ScriptAliases)
      script = CSharpScript.Create<object>(ScriptAliases.Apply(code), BuildOptions(), typeof(ScriptContext));
      var diagnostics = script.Compile(); // Pre-compile for better error messages

      // Symbol rules on what the code actually binds to (a script that doesn't compile fails below anyway)
      if (!diagnostics.Any(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error) &&
          ScriptGuard.FindViolation(script.GetCompilation(), readOnly) is { } violation)
      {
        throw new JsonRpcDispatchException(
          readOnly ? "CIVIL3D.READONLY_VIOLATION" : "CIVIL3D.SANDBOX_VIOLATION",
          readOnly
            ? $"Blocked in read-only query: {violation}. (A change that must persist needs civil3d_execute, which asks for approval.)"
            : $"Script blocked: {violation}.");
      }
      _scriptCache.TryAdd((readOnly, code), script);
    }

    // Execute with timeout
    using var cts = new CancellationTokenSource(Timeout);

    try
    {
      var result = await script.RunAsync(context, cts.Token);
      return result.ReturnValue;
    }
    catch (OperationCanceledException)
    {
      throw new JsonRpcDispatchException(
        "CIVIL3D.TIMEOUT",
        $"Script execution timed out after {Timeout.TotalSeconds}s."
      );
    }
    catch (CompilationErrorException ex)
    {
      var errors = string.Join("\n", ex.Diagnostics.Select(d => d.ToString()));
      throw new JsonRpcDispatchException(
        "CIVIL3D.COMPILATION_ERROR",
        $"C# compilation failed:\n{errors}"
      );
    }
  }

  /// <summary>Clear the script cache.</summary>
  public static void ClearCache()
  {
    _scriptCache.Clear();
  }
}

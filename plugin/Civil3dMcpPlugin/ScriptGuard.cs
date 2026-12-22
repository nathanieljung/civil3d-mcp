using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Civil3DMcpPlugin;

/// <summary>
/// Second sandbox pass, after Roslyn compiles a script: every name in the script is resolved
/// to the symbol it binds to and checked by namespace and type, so aliases (<c>using P =
/// System.Diagnostics.Process</c>), <c>var</c> and unqualified names can't slip past the text
/// rules in <see cref="ScriptSandbox"/>. No AutoCAD types, so it's unit tested.
/// </summary>
internal static class ScriptGuard
{
  /// <summary>Why the compiled script is blocked, or null when it may run.</summary>
  public static string? FindViolation(Compilation compilation, bool readOnly)
  {
    foreach (var tree in compilation.SyntaxTrees)
    {
      var root = tree.GetCompilationUnitRoot();
      if (root.GetReferenceDirectives().Count > 0 || root.GetLoadDirectives().Count > 0)
        return "#r and #load are not allowed: scripts can use only the assemblies Civil 3D already loaded";

      var model = compilation.GetSemanticModel(tree);
      foreach (var node in root.DescendantNodes())
      {
        string? reason = node switch
        {
          LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.StringLiteralExpression) => CheckText(lit.Token.ValueText),
          InterpolatedStringTextSyntax text => CheckText(text.TextToken.ValueText),
          InvocationExpressionSyntax call => CheckComObject(call, Bind(model, call)),
          AssignmentExpressionSyntax assign => CheckSectionBandAssignment(Bind(model, assign.Left)),
          SimpleNameSyntax or BaseObjectCreationExpressionSyntax => CheckSymbol(Bind(model, node), readOnly),
          _ => null,
        };
        if (reason != null) return reason;
      }
    }
    return null;
  }

  private static ISymbol? Bind(SemanticModel model, SyntaxNode node)
  {
    var info = model.GetSymbolInfo(node);
    return info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
  }

  /// <summary>COM classes by ProgID: Autodesk's (sheet sets, AutoCAD) only. Others such as WScript.Shell can start programs.</summary>
  private static readonly Regex AllowedProgId = new(@"^(AcSm|AutoCAD\.|AeccXUi)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

  private static string? CheckComObject(InvocationExpressionSyntax call, ISymbol? symbol)
  {
    if (symbol is not IMethodSymbol { Name: "GetTypeFromProgID" or "GetTypeFromCLSID" } method ||
        method.ContainingType is not { } type || FullName(type) != "System.Type")
      return null;
    if (method.Name == "GetTypeFromProgID" &&
        call.ArgumentList.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax { Token.Value: string progId } &&
        AllowedProgId.IsMatch(progId))
      return null;
    return "COM objects can only be created from Autodesk ProgIDs written as a string literal (e.g. \"AcSmComponents.AcSmSheetSetMgr.26\")";
  }

  // ---- Section view bands -----------------------------------------------------------

  private const string SectionBands =
    "Editing section view bands through the API crashed Civil 3D with no error dialog (RemoveAll/Add on the band items, " +
    "then setting Section1Id/Section2Id), so scripts can't do it. Creating the view and setting its style, layer and " +
    "ranges is fine. For bands, apply a band set with SectionView.Bands.ImportBandSetStyle(bandSetStyleId), or ask the " +
    "user to set them in the UI";

  private static readonly HashSet<string> SectionBandEdits = new(StringComparer.Ordinal)
  {
    "Autodesk.Civil.DatabaseServices.SectionViewBandItemCollection.Add",
    "Autodesk.Civil.DatabaseServices.SectionViewBandItemCollection.Insert",
    "Autodesk.Civil.DatabaseServices.SectionViewBandItemCollection.Remove",
    "Autodesk.Civil.DatabaseServices.SectionViewBandItemCollection.RemoveAt",
    "Autodesk.Civil.DatabaseServices.SectionViewBandItemCollection.RemoveAll",
    "Autodesk.Civil.DatabaseServices.SectionViewBandItemCollection.Clear",
    "Autodesk.Civil.DatabaseServices.SectionViewBandSet.SetBottomBandItems",
    "Autodesk.Civil.DatabaseServices.SectionViewBandSet.SetTopBandItems",
  };

  /// <summary>Setting which sections a section view band shows (Section1Id = ...).</summary>
  private static string? CheckSectionBandAssignment(ISymbol? target) =>
    target is IPropertySymbol { Name: "Section1Id" or "Section2Id" } p && p.ContainingType is { } t &&
    FullName(t) == "Autodesk.Civil.DatabaseServices.SectionViewBandItem"
      ? SectionBands
      : null;

  // ---- Text ----------------------------------------------------------------------

  private static readonly Regex ClaudeFolder = new(@"(^|[\\/])\.claude([\\/]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

  /// <summary>Claude Code's own folder (settings, memory): scripts must never read or write it.</summary>
  private static string? CheckText(string text) =>
    ClaudeFolder.IsMatch(text)
      ? "Scripts can't touch the .claude folder (Claude Code settings and memory). Record lessons with civil3d_lessons instead"
      : null;

  // ---- Symbols ---------------------------------------------------------------------

  /// <summary>Namespaces (and their children) no script may use.</summary>
  private static readonly string[] BlockedNamespaces =
  {
    "System.Net", "System.Runtime.InteropServices", "Microsoft.Win32", "System.Reflection.Emit",
  };

  /// <summary>Types no script may use, by full name.</summary>
  private static readonly HashSet<string> BlockedTypes = new(StringComparer.Ordinal)
  {
    "System.Diagnostics.Process", "System.Diagnostics.ProcessStartInfo",
    "Microsoft.VisualBasic.Interaction", "System.Runtime.Loader.AssemblyLoadContext",
  };

  /// <summary>Members no script may call: Type.Member.</summary>
  private static readonly HashSet<string> BlockedMembers = new(StringComparer.Ordinal)
  {
    "System.Environment.Exit", "System.Environment.FailFast",
    "System.AppDomain.CreateDomain", "System.AppDomain.Load", "System.AppDomain.ExecuteAssembly",
    "System.IO.File.Delete", "System.IO.Directory.Delete", "System.IO.FileInfo.Delete", "System.IO.DirectoryInfo.Delete",
    // Reflection that reaches a blocked type or member by name
    "System.Type.GetType", "System.Type.InvokeMember", "System.Reflection.MethodBase.Invoke",
    "System.Reflection.MethodInfo.Invoke", "System.Reflection.ConstructorInfo.Invoke", "System.Delegate.CreateDelegate",
    "System.Reflection.Assembly.Load", "System.Reflection.Assembly.LoadFrom", "System.Reflection.Assembly.LoadFile",
    "System.Reflection.Assembly.UnsafeLoadFrom", "System.Reflection.Assembly.GetType", "System.Reflection.Module.GetType",
    "System.Reflection.MethodInfo.CreateDelegate",
  };

  /// <summary>File-system types a query may not use; it reads files through ReadText/ReadLines/OpenSideDatabase instead.</summary>
  private static readonly HashSet<string> QueryBlockedTypes = new(StringComparer.Ordinal)
  {
    "System.IO.File", "System.IO.Directory", "System.IO.FileInfo", "System.IO.DirectoryInfo", "System.IO.FileSystemInfo",
    "System.IO.FileStream", "System.IO.DriveInfo", "System.IO.FileSystemWatcher",
  };

  /// <summary>Members a query may not call (crash Civil 3D, or reach around the rollback).</summary>
  private static readonly Dictionary<string, string> QueryBlockedMembers = new(StringComparer.Ordinal)
  {
    ["System.Reflection.PropertyInfo.GetValue"] = ReflectionValue,
    ["System.Reflection.PropertyInfo.SetValue"] = ReflectionValue,
    ["System.Reflection.FieldInfo.GetValue"] = ReflectionValue,
    ["System.Reflection.FieldInfo.SetValue"] = ReflectionValue,
    ["Autodesk.Civil.DatabaseServices.SampleLineGroup.GetSectionSources"] =
      "SampleLineGroup.GetSectionSources() opens the group for write and crashed Civil 3D (eNotOpenForWrite) when called from a query. " +
      "Use civil3d_execute and open the group ForWrite",
    ["Autodesk.AutoCAD.DatabaseServices.Database.ReadDwgFile"] =
      "In a query, open other drawings with OpenSideDatabase(path) (dispose it when done), which only reads project folders",
    ["Civil3DMcpPlugin.SheetSetModel.SheetSetTools.ApplyRenumber"] =
      "SheetSets.ApplyRenumber saves the sheet set, so it needs civil3d_execute (asks for approval). Show the user PreviewRenumber's Table first",
    ["Civil3DMcpPlugin.SheetSetModel.SheetSetTools.ApplySheetEdits"] =
      "SheetSets.ApplySheetEdits saves the sheet set, so it needs civil3d_execute (asks for approval). Show the user PreviewSheetEdits's Table first",
    ["Civil3DMcpPlugin.SheetSetModel.SheetSetTools.ApplyPropertyEdits"] =
      "SheetSets.ApplyPropertyEdits saves the sheet set, so it needs civil3d_execute (asks for approval). Show the user PreviewPropertyEdits's Table first",
    ["Civil3DMcpPlugin.SheetSetModel.SheetSetTools.RefreshPalette"] =
      "SheetSets.RefreshPalette raises Sheet Set Manager events (an experiment), so it needs civil3d_execute (asks for approval)",
    ["Civil3DMcpPlugin.SheetSetModel.SheetSetTools.ApplyChanges"] =
      "SheetSets.ApplyChanges changes the sheet set, so it needs civil3d_execute (asks for approval). Show the user PreviewChanges's Table first",
    ["Civil3DMcpPlugin.SheetSetModel.SheetSetTools.CreateSheetSet"] =
      "SheetSets.CreateSheetSet writes a new .dst, so it needs civil3d_execute (asks for approval)",
    ["Civil3DMcpPlugin.SheetSetModel.SheetSetTools.DeleteSheetSet"] =
      "SheetSets.DeleteSheetSet deletes a .dst, so it needs civil3d_execute (asks for approval, then the user confirms in a dialog)",
  };

  private const string ReflectionValue =
    "Reading or setting values through reflection (PropertyInfo/FieldInfo.GetValue) crashed Civil 3D on Civil objects. " +
    "Use the typed property, or GetProperties() only to list names";

  /// <summary>Why a symbol the script binds to is blocked, or null.</summary>
  internal static string? CheckSymbol(ISymbol? symbol, bool readOnly)
  {
    if (symbol is null or IAliasSymbol) return symbol is IAliasSymbol alias ? CheckSymbol(alias.Target, readOnly) : null;
    if (symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ILabelSymbol or IDiscardSymbol) return null;

    var type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
    var ns = (symbol as INamespaceSymbol ?? type?.ContainingNamespace ?? symbol.ContainingNamespace)?.ToDisplayString() ?? "";

    foreach (var blocked in BlockedNamespaces)
    {
      if (ns == blocked || ns.StartsWith(blocked + ".", StringComparison.Ordinal))
        return blocked switch
        {
          "System.Net" => "Network access is not allowed",
          "Microsoft.Win32" => "Registry access is not allowed",
          _ => $"{blocked} is not allowed",
        };
    }

    // A type and every type nested in it (Process.GetProcesses, ProcessStartInfo...)
    for (var t = type; t != null; t = t.ContainingType)
    {
      var full = FullName(t);
      if (BlockedTypes.Contains(full))
        return full.StartsWith("System.Diagnostics.Process", StringComparison.Ordinal) ? "Starting or controlling processes is not allowed" : $"{full} is not allowed";
    }

    if (type == null || symbol is INamedTypeSymbol) return readOnly && type != null && QueryBlockedTypes.Contains(FullName(type)) ? QueryFiles : null;

    // Activator.CreateInstance(typeof(X)) is fine; the overloads that take type or assembly names reach any type
    if (FullName(type) == "System.Activator" && symbol is IMethodSymbol { Parameters: [{ Type.SpecialType: SpecialType.System_String }, ..] })
      return "Activator with a type or assembly name is not allowed; pass a Type instead";

    var member = FullName(type) + "." + symbol.Name;
    if (SectionBandEdits.Contains(member)) return SectionBands;
    if (BlockedMembers.Contains(member)) return $"{type.Name}.{symbol.Name} is not allowed in scripts";
    // Overrides and derived types (RuntimeMethodInfo.Invoke...) count as their base member
    for (var b = type.BaseType; b != null; b = b.BaseType)
      if (BlockedMembers.Contains(FullName(b) + "." + symbol.Name)) return $"{b.Name}.{symbol.Name} is not allowed in scripts";

    if (!readOnly) return null;

    if (QueryBlockedTypes.Contains(FullName(type))) return QueryFiles;
    for (var b = type; b != null; b = b.BaseType)
      if (QueryBlockedMembers.TryGetValue(FullName(b) + "." + symbol.Name, out var why)) return why;

    if (symbol is IMethodSymbol method)
    {
      // new StreamReader(path) / new StreamWriter(path) open files directly
      if (method.MethodKind == MethodKind.Constructor && ns == "System.IO" && type.Name is "StreamReader" or "StreamWriter" &&
          method.Parameters.FirstOrDefault()?.Type.SpecialType == SpecialType.System_String)
        return QueryFiles;

      // Civil 3D / AutoCAD methods that write a file to a path (Baseline.ExportTransitions, Database.SaveAs, DxfOut...)
      if (ns.StartsWith("Autodesk.", StringComparison.Ordinal) && WritesToPath(method))
        return $"{type.Name}.{method.Name} writes a file, which a read-only query can't do. Use civil3d_execute (asks for approval)";
    }
    return null;
  }

  private const string QueryFiles =
    "Queries can't use System.IO file access directly. Read text files with ReadText(path) or ReadLines(path) and other drawings " +
    "with OpenSideDatabase(path); these read the drawing's project folders. Anything else needs civil3d_execute";

  private static readonly Regex WriteVerb = new(@"^(Export|Write|Save|DxfOut|Wblock)", RegexOptions.CultureInvariant);

  /// <summary>Messages to the command line, not files.</summary>
  private static readonly HashSet<string> NotFileWrites = new(StringComparer.Ordinal) { "WriteMessage" };

  private static bool WritesToPath(IMethodSymbol method) =>
    WriteVerb.IsMatch(method.Name) && !NotFileWrites.Contains(method.Name) &&
    method.Parameters.Any(p => p.Type.SpecialType == SpecialType.System_String);

  private static string FullName(INamedTypeSymbol type) =>
    type.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat
      .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted)
      .WithGenericsOptions(SymbolDisplayGenericsOptions.None));

  // ---- #r / #load ----------------------------------------------------------------

  /// <summary>Resolves no #r reference, so a script can't load a DLL from disk.</summary>
  internal sealed class NoMetadataReferences : MetadataReferenceResolver
  {
    public static readonly NoMetadataReferences Instance = new();
    public override ImmutableArray<PortableExecutableReference> ResolveReference(string reference, string? baseFilePath, MetadataReferenceProperties properties) =>
      ImmutableArray<PortableExecutableReference>.Empty;
    public override bool Equals(object? other) => other is NoMetadataReferences;
    public override int GetHashCode() => 1;
  }

  /// <summary>Resolves no #load file.</summary>
  internal sealed class NoSourceReferences : SourceReferenceResolver
  {
    public static readonly NoSourceReferences Instance = new();
    public override string? NormalizePath(string path, string? baseFilePath) => null;
    public override string? ResolveReference(string path, string? baseFilePath) => null;
    public override Stream OpenRead(string resolvedPath) => throw new FileNotFoundException(resolvedPath);
    public override bool Equals(object? other) => other is NoSourceReferences;
    public override int GetHashCode() => 2;
  }
}

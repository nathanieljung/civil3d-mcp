using Civil3DMcpPlugin;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Xunit;

namespace Civil3DMcpPlugin
{
  /// <summary>Stand-in for the plugin's exception (PluginRuntime.cs needs AutoCAD).</summary>
  public sealed class JsonRpcDispatchException : Exception
  {
    public JsonRpcDispatchException(string code, string message) : base(message) => Code = code;
    public string Code { get; }
  }
}

namespace Civil3dMcpPlugin.Tests
{
  public class ScriptGuardTests
  {
    /// <summary>Just enough of the Autodesk API, with the real namespaces, for the guard to bind to.</summary>
    private const string AutodeskStubs = """
      namespace Autodesk.AutoCAD.DatabaseServices
      {
        public class Database { public void ReadDwgFile(string path) {} public void SaveAs(string path) {} public void DxfOut(string path, int precision) {} }
        public class ObjectId { public object GetObject() => null; }
      }
      namespace Autodesk.AutoCAD.EditorInput { public class Editor { public void WriteMessage(string message) {} } }
      namespace Autodesk.Civil.DatabaseServices
      {
        public class Baseline { public void ExportTransitions(string path) {} public string Name => ""; }
        public class SampleLineGroup { public object GetSectionSources() => null; }
        public class SectionViewBandItem { public Autodesk.AutoCAD.DatabaseServices.ObjectId Section1Id { get; set; } }
        public class SectionViewBandItemCollection { public void RemoveAll() {} public void Add(int type, string style) {} public SectionViewBandItem this[int i] => null; public int Count => 0; }
        public class ProfileViewBandItem { public Autodesk.AutoCAD.DatabaseServices.ObjectId Profile1Id { get; set; } }
        public class ProfileViewBandItemCollection { public void RemoveAll() {} }
      }
      namespace Civil3DMcpPlugin.SheetSetModel
      {
        public class SheetSetTools
        {
          public object PreviewRenumber(object rule) => null; public object ApplyRenumber(object rule, string token) => null;
          public object PreviewSheetEdits(object edits) => null; public object ApplySheetEdits(object edits, string token) => null;
          public object RefreshPalette(int eventCode = 21) => null;
          public object PreviewPropertyEdits(object edits) => null; public object ApplyPropertyEdits(object edits, string token) => null;
          public object Help() => null;
          public object PreviewChanges(object change) => null; public object ApplyChanges(object change, string token) => null;
          public object CreateSheetSet(string path, string name) => null; public object DeleteSheetSet(string path) => null;
        }
      }
      """;

    private static readonly MetadataReference Stubs = BuildStubs();

    private static MetadataReference BuildStubs()
    {
      var compilation = CSharpCompilation.Create("AutodeskStubs",
        new[] { CSharpSyntaxTree.ParseText(AutodeskStubs) },
        new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
      using var ms = new MemoryStream();
      var emit = compilation.Emit(ms);
      Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
      return MetadataReference.CreateFromImage(ms.ToArray());
    }

    private static readonly Lazy<System.Reflection.Assembly[]> LoadedAssemblies = new(() =>
    {
      foreach (var t in new[] { typeof(System.Net.WebClient), typeof(System.Diagnostics.Process), typeof(System.Net.Http.HttpClient),
                                typeof(Microsoft.Win32.Registry), typeof(Enumerable), typeof(System.ComponentModel.Component), typeof(Uri) })
        _ = t.Assembly;
      foreach (var name in new[] { "System.Runtime", "System.Linq", "System.ComponentModel.Primitives", "System.Collections", "System.Net.Primitives" })
        try { System.Reflection.Assembly.Load(name); } catch { }
      return AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location)).ToArray();
    });

    private static string? Violation(string code, bool readOnly)
    {
      var options = ScriptOptions.Default
        .AddReferences(Stubs)
        // Like the plugin: every assembly already loaded
        .AddReferences(LoadedAssemblies.Value)
        .WithImports("System", "System.IO", "System.Linq", "System.Collections.Generic",
          "Autodesk.AutoCAD.DatabaseServices", "Autodesk.AutoCAD.EditorInput", "Autodesk.Civil.DatabaseServices")
        .WithMetadataResolver(ScriptGuard.NoMetadataReferences.Instance)
        .WithSourceResolver(ScriptGuard.NoSourceReferences.Instance);
      var script = CSharpScript.Create<object>(code, options);
      var errors = script.Compile().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
      // #r that resolves nothing is a compile error: blocked either way
      if (errors.Count > 0 && !code.TrimStart().StartsWith('#')) Assert.Fail("Test script doesn't compile: " + string.Join("\n", errors));
      return ScriptGuard.FindViolation(script.GetCompilation(), readOnly);
    }

    [Theory]
    [InlineData("var c = new System.Net.WebClient(); return c.DownloadString(\"http://x\");")]
    [InlineData("using P = System.Diagnostics.Process; P.Start(\"cmd.exe\"); return null;")]
    [InlineData("var psi = new System.Diagnostics.ProcessStartInfo(\"cmd.exe\"); return psi;")]
    [InlineData("return System.Diagnostics.Process.GetProcesses().Length;")]
    [InlineData("var h = new System.Net.Http.HttpClient(); return h;")]
    [InlineData("return Microsoft.Win32.Registry.CurrentUser;")]
    [InlineData("var t = Type.GetType(\"System.Diagnostics.Process\"); return t;")]
    [InlineData("return Activator.CreateInstance(\"mscorlib\", \"System.Object\");")]
    [InlineData("return Activator.CreateInstance(Type.GetTypeFromProgID(\"WScript.Shell\"));")]
    [InlineData("var id = \"AcSm\" + \"x\"; return Type.GetTypeFromProgID(id);")]
    [InlineData("var m = typeof(string).GetMethod(\"Trim\", new Type[0]); return m.Invoke(\" a \", null);")]
    [InlineData("File.Delete(@\"C:\\temp\\x.txt\"); return null;")]
    [InlineData("File.WriteAllText(@\"C:\\Users\\x\\.claude\\projects\\p\\memory\\MEMORY.md\", \"note\"); return null;")]
    [InlineData("var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), \".claude\"); return dir;")]
    public void Blocked_InEveryMode(string code)
    {
      Assert.NotNull(Violation(code, readOnly: false));
      Assert.NotNull(Violation(code, readOnly: true));
    }

    [Fact]
    public void ReferenceDirective_Blocked()
    {
      Assert.NotNull(Violation("#r \"C:\\\\temp\\\\evil.dll\"\nreturn 1;", readOnly: true));
    }

    [Theory]
    [InlineData("new Baseline().ExportTransitions(@\"C:\\temp\\t.csv\"); return null;", "writes a file")]
    [InlineData("new Database().SaveAs(@\"C:\\temp\\x.dwg\"); return null;", "writes a file")]
    [InlineData("new Database().DxfOut(@\"C:\\temp\\x.dxf\", 16); return null;", "writes a file")]
    [InlineData("return new SampleLineGroup().GetSectionSources();", "GetSectionSources")]
    [InlineData("var p = typeof(Baseline).GetProperty(\"Name\"); return p.GetValue(new Baseline());", "reflection")]
    [InlineData("return File.ReadAllText(@\"C:\\Windows\\win.ini\");", "ReadText")]
    [InlineData("return File.Exists(@\"C:\\temp\\x\");", "ReadText")]
    [InlineData("var r = new StreamReader(@\"C:\\temp\\x\"); return r.ReadToEnd();", "ReadText")]
    [InlineData("new Database().ReadDwgFile(@\"C:\\temp\\x.dwg\"); return null;", "OpenSideDatabase")]
    [InlineData("return new Civil3DMcpPlugin.SheetSetModel.SheetSetTools().ApplyRenumber(null, \"abc\");", "civil3d_execute")]
    [InlineData("return new Civil3DMcpPlugin.SheetSetModel.SheetSetTools().ApplySheetEdits(null, \"abc\");", "civil3d_execute")]
    [InlineData("return new Civil3DMcpPlugin.SheetSetModel.SheetSetTools().RefreshPalette();", "civil3d_execute")]
    [InlineData("return new Civil3DMcpPlugin.SheetSetModel.SheetSetTools().ApplyPropertyEdits(null, \"abc\");", "civil3d_execute")]
    [InlineData("return new Civil3DMcpPlugin.SheetSetModel.SheetSetTools().ApplyChanges(null, \"abc\");", "civil3d_execute")]
    [InlineData("return new Civil3DMcpPlugin.SheetSetModel.SheetSetTools().CreateSheetSet(\"a.dst\", \"A\");", "civil3d_execute")]
    [InlineData("return new Civil3DMcpPlugin.SheetSetModel.SheetSetTools().DeleteSheetSet(\"a.dst\");", "civil3d_execute")]
    public void Blocked_InQueriesOnly(string code, string reasonPart)
    {
      var why = Violation(code, readOnly: true);
      Assert.NotNull(why);
      Assert.Contains(reasonPart, why!, StringComparison.OrdinalIgnoreCase);
      Assert.Null(Violation(code, readOnly: false));
    }

    [Theory]
    [InlineData("return typeof(Baseline).GetProperties().Select(p => p.Name).ToList();")]
    [InlineData("var process = 3; return process + 1;")]
    [InlineData("return \"Process.Start is blocked\";")]
    [InlineData("new Editor().WriteMessage(\"hello\"); return null;")]
    [InlineData("return Path.Combine(\"a\", \"b.txt\");")]
    [InlineData("var r = new StringReader(\"a\\nb\"); return r.ReadLine();")]
    [InlineData("return new object().GetType().Name;")]
    [InlineData("return new ObjectId().GetObject();")]
    [InlineData("return Activator.CreateInstance(typeof(object));")]
    [InlineData("return Type.GetTypeFromProgID(\"AcSmComponents.AcSmSheetSetMgr.26\");")]
    [InlineData("return new Civil3DMcpPlugin.SheetSetModel.SheetSetTools().PreviewRenumber(null);")]
    [InlineData("return new Civil3DMcpPlugin.SheetSetModel.SheetSetTools().PreviewSheetEdits(null);")]
    [InlineData("return new Civil3DMcpPlugin.SheetSetModel.SheetSetTools().PreviewPropertyEdits(null);")]
    [InlineData("return new Civil3DMcpPlugin.SheetSetModel.SheetSetTools().Help();")]
    public void Allowed_InQueries(string code)
    {
      Assert.Null(Violation(code, readOnly: true));
    }

    [Theory]
    [InlineData("new SectionViewBandItemCollection().RemoveAll(); return null;")]
    [InlineData("new SectionViewBandItemCollection().Add(1, \"Data\"); return null;")]
    [InlineData("var item = new SectionViewBandItem(); item.Section1Id = new ObjectId(); return null;")]
    public void SectionViewBandEdits_Blocked(string code)
    {
      var why = Violation(code, readOnly: false);
      Assert.NotNull(why);
      Assert.Contains("ImportBandSetStyle", why!);
    }

    [Theory]
    [InlineData("var c = new SectionViewBandItemCollection(); return c.Count;")]
    [InlineData("var item = new SectionViewBandItem(); return item.Section1Id;")]
    [InlineData("new ProfileViewBandItemCollection().RemoveAll(); new ProfileViewBandItem().Profile1Id = new ObjectId(); return null;")]
    public void BandReads_AndProfileViewBands_Allowed(string code)
    {
      Assert.Null(Violation(code, readOnly: false));
    }

    // ---- Text rules (first pass) --------------------------------------------------------

    [Theory]
    [InlineData("var c = new WebClient();")]
    [InlineData("var p = new Process();")]
    [InlineData("#r \"evil.dll\"\nreturn 1;")]
    [InlineData("File.AppendAllText(@\"C:\\Users\\x\\.claude\\MEMORY.md\", \"x\");")]
    public void Sandbox_TextRules(string code)
    {
      Assert.Throws<JsonRpcDispatchException>(() => ScriptSandbox.Validate(code));
    }

    [Fact]
    public void Sandbox_QueryBlocksGetSectionSources()
    {
      Assert.Throws<JsonRpcDispatchException>(() => ScriptSandbox.ValidateReadOnly("var s = slg.GetSectionSources();"));
      ScriptSandbox.Validate("var s = slg.GetSectionSources();"); // fine in execute
    }

    // ---- File access ------------------------------------------------------------------

    [Fact]
    public void FileAccess_ProjectFoldersOnly()
    {
      var project = Path.Combine(Path.GetTempPath(), "c3dtest", "Project 1", "CAD", "Sheets");
      var drawing = Path.Combine(project, "C-101.dwg");
      var work = Path.Combine(Path.GetTempPath(), "c3dwork");
      var roots = ScriptFileAccess.AllowedRoots(drawing, new[] { @"..\Xrefs\Base.dwg" }, Array.Empty<string>(), work);

      Assert.Null(ScriptFileAccess.Check(Path.Combine(project, "notes.txt"), roots));
      Assert.Null(ScriptFileAccess.Check(Path.Combine(project, "..", "Xrefs", "Base.dwg"), roots));
      Assert.Null(ScriptFileAccess.Check(Path.Combine(work, "civil3d-tool-lessons.md"), roots));
      Assert.NotNull(ScriptFileAccess.Check(@"C:\Windows\win.ini", roots));
      Assert.NotNull(ScriptFileAccess.Check(Path.Combine(project, ".claude", "MEMORY.md"), roots));
      // A sibling folder that only shares a prefix isn't inside the root
      Assert.NotNull(ScriptFileAccess.Check(Path.Combine(work + "-other", "x.txt"), roots));
    }

    [Fact]
    public void FileAccess_ProjectWiseDocumentFolder_DoesNotWalkUp()
    {
      // Each ProjectWise document has its own folder; the ones above hold every project's local copies
      var drawing = @"C:\pwworking\central01\d5561641\C-101.dwg";
      var roots = ScriptFileAccess.AllowedRoots(drawing, new[] { @"C:\pwworking\central01\d4570979\Base.dwg" }, Array.Empty<string>(), workDir: "");
      Assert.Equal(new[] { @"C:\pwworking\central01\d5561641", @"C:\pwworking\central01\d4570979" }, roots);
      Assert.NotNull(ScriptFileAccess.Check(@"C:\pwworking\central01\d9999999\other-project.csv", roots));
    }

    [Theory]
    [InlineData(@"C:\pwworking\central01\d5561641", true)]
    [InlineData(@"D:\PW\ds\dms04512", true)]
    [InlineData(@"C:\Projects\Acme\CAD", false)]
    [InlineData(@"C:\Projects\d1", false)]
    [InlineData(@"C:\Projects\design2024", false)]
    public void FileAccess_RecognizesProjectWiseDocumentFolders(string dir, bool expected) =>
      Assert.Equal(expected, ScriptFileAccess.IsProjectWiseDocumentFolder(dir));

    [Fact]
    public void FileAccess_RefusalGivesTheSettingsFilesFullPath()
    {
      var problem = ScriptFileAccess.Check(@"C:\Windows\win.ini", new[] { @"C:\Projects\Acme" }, @"C:\Users\u\AppData\Local\Civil3dMcp\claude");
      Assert.Contains(@"C:\Users\u\AppData\Local\Civil3dMcp\claude\palette-files.json", problem);
    }

    [Fact]
    public void FileAccess_NeverWholeProfileOrDrive()
    {
      var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
      var drawing = Path.Combine(profile, "Documents", "x.dwg");
      var roots = ScriptFileAccess.AllowedRoots(drawing, Array.Empty<string>(), Array.Empty<string>(), Path.Combine(Path.GetTempPath(), "c3dwork"));
      Assert.DoesNotContain(roots, r => r.Equals(profile, StringComparison.OrdinalIgnoreCase));
      Assert.DoesNotContain(roots, r => r.Equals(Path.Combine(profile, "Documents"), StringComparison.OrdinalIgnoreCase));
      Assert.DoesNotContain(roots, r => r.Length <= 3);
      Assert.NotNull(ScriptFileAccess.Check(Path.Combine(profile, "secrets.txt"), roots));
    }
  }
}

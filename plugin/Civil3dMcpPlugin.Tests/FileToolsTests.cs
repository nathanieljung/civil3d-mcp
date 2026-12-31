using System.Text.Json.Nodes;
using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class FileToolsTests
{
  private const string Work = @"C:\Users\u\AppData\Local\Civil3dMcp\claude";
  private static readonly string[] Roots = { @"C:\Projects\Acme\CAD", @"C:\Projects\Acme", Work };

  private static JsonObject In(string json) => JsonNode.Parse(json)!.AsObject();

  [Theory]
  [InlineData("Read", """{"file_path":"C:\\Projects\\Acme\\CAD\\points.csv"}""", @"C:\Projects\Acme\CAD\points.csv")]
  [InlineData("Glob", """{"pattern":"*.pdf","path":"C:\\Projects\\Acme"}""", @"C:\Projects\Acme")]
  [InlineData("Glob", """{"pattern":"C:\\Other\\**\\*.csv"}""", @"C:\Other")]
  [InlineData("Glob", """{"pattern":"**/*.csv"}""", Work)]
  [InlineData("Grep", """{"pattern":"C-10"}""", Work)]
  public void TargetPath(string tool, string input, string expected) =>
    Assert.Equal(expected, FileTools.TargetPath(tool, In(input), Work));

  [Fact]
  public void Decide_AllowsInside_AsksInStrict()
  {
    var input = In("""{"file_path":"C:\\Projects\\Acme\\Specs\\spec.pdf"}""");
    Assert.Equal(FileTools.Verdict.Allow, FileTools.Decide("Read", input, Roots, Work, strict: false).Verdict);
    Assert.Equal(FileTools.Verdict.Ask, FileTools.Decide("Read", input, Roots, Work, strict: true).Verdict);
  }

  [Theory]
  [InlineData("Read", """{"file_path":"C:\\Other\\secret.txt"}""", "outside the drawing's project folders")]
  [InlineData("Glob", """{"pattern":"C:\\Other\\**\\*.csv"}""", "outside the drawing's project folders")]
  [InlineData("Read", """{"file_path":"C:\\Projects\\Acme\\.claude\\settings.json"}""", ".claude folders")]
  [InlineData("Read", """{"file_path":"C:\\Users\\u\\AppData\\Local\\Civil3dMcp\\claude\\palette-settings.json"}""", "settings files")]
  [InlineData("Read", """{"file_path":"C:\\Users\\u\\AppData\\Local\\Civil3dMcp\\claude\\mcp-config.json"}""", "settings files")]
  [InlineData("Read", """{"file_path":"C:\\Projects\\Acme\\CAD\\..\\..\\..\\Other\\x.txt"}""", "without \"..\"")]
  [InlineData("Read", """{}""", "needs a path")]
  public void Decide_Refuses_WithAReason(string tool, string input, string reason)
  {
    var (verdict, why) = FileTools.Decide(tool, In(input), Roots, Work, strict: false);
    Assert.Equal(FileTools.Verdict.Deny, verdict);
    Assert.Contains(reason, why);
  }

  [Fact]
  public void Decide_WorkFolderNotesAndLessonsStayReadable()
  {
    var input = In("""{"file_path":"C:\\Users\\u\\AppData\\Local\\Civil3dMcp\\claude\\civil3d-tool-lessons.md"}""");
    Assert.Equal(FileTools.Verdict.Allow, FileTools.Decide("Read", input, Roots, Work, strict: false).Verdict);
  }

  [Theory]
  [InlineData(@"C:\Users\u\work", "//c/Users/u/work")]
  [InlineData(@"D:\P", "//d/P")]
  [InlineData(@"\\server\share\x", null)]
  public void RulePath(string path, string? rule) => Assert.Equal(rule, FileTools.RulePath(path));

  [Fact]
  public void DenyRules_OnlyClaudeFolders()
  {
    // Claude Code applies deny rules before civil3d_approve, with a generic message that hid the palette's reason
    // for the work folder (2026-12-31); the palette's own check covers it
    Assert.Equal(new[] { "Read(//**/.claude/**)", "Edit(//**/.claude/**)" }, FileTools.DenyRules());
  }

  // ---- writes (phase 2) ----

  private static readonly string[] WriteRoots = { @"C:\Projects\Acme\CAD", @"C:\Projects\Acme" };

  [Theory]
  [InlineData("Write", """{"file_path":"C:\\Projects\\Acme\\CAD\\sheet-index.csv","content":"a"}""")]
  [InlineData("Edit", """{"file_path":"C:\\Projects\\Acme\\notes.md","old_string":"a","new_string":"b"}""")]
  public void DecideWrite_AllowsInsideTheDrawingsFolders(string tool, string input) =>
    Assert.Equal(FileTools.Verdict.Allow, FileTools.DecideWrite(tool, In(input), WriteRoots, Work).Verdict);

  [Theory]
  [InlineData("""{"file_path":"C:\\Other\\x.csv"}""", "outside the folders Claude may change files in")]
  [InlineData("""{"file_path":"C:\\Users\\u\\AppData\\Local\\Civil3dMcp\\claude\\civil3d-tool-lessons.md"}""", "palette's own folder")]
  [InlineData("""{"file_path":"C:\\Users\\u\\AppData\\Local\\Civil3dMcp\\claude\\files\\x.txt"}""", "palette's own folder")]
  [InlineData("""{"file_path":"C:\\Projects\\Acme\\.claude\\settings.json"}""", ".claude folders")]
  [InlineData("""{"file_path":"C:\\Projects\\Acme\\CAD\\..\\..\\..\\x.txt"}""", "without \"..\"")]
  [InlineData("""{"file_path":"notes.md"}""", "full file path")]
  [InlineData("""{}""", "full file path")]
  public void DecideWrite_Refuses_WithAReason(string input, string reason)
  {
    var (verdict, why) = FileTools.DecideWrite("Write", In(input), WriteRoots, Work);
    Assert.Equal(FileTools.Verdict.Deny, verdict);
    Assert.Contains(reason, why);
  }

  [Fact]
  public void DecideWrite_UnsavedDrawing_SaysSaveFirst()
  {
    var (verdict, why) = FileTools.DecideWrite("Write", In("""{"file_path":"C:\\Projects\\x.csv"}"""), Array.Empty<string>(), Work);
    Assert.Equal(FileTools.Verdict.Deny, verdict);
    Assert.Contains("save the drawing first", why);
  }


  // ---- file kinds: native files, text, and the rest pointed at connectors ----

  private static readonly string[] NoConnectors = Array.Empty<string>();
  private static readonly string[] TwoConnectors = { "Microsoft 365", "Bluebeam" };
  private static readonly byte[] TextBytes = "a,b\r\n1,2\r\n"u8.ToArray();
  private static readonly byte[] ZipBytes = { 0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00 };

  [Theory]
  [InlineData("Write", @"C:\P\base.dwg", "Civil 3D native drawing file", "civil3d_execute")]
  [InlineData("Edit", @"C:\P\Template.DWT", "Civil 3D native drawing file", "civil3d_execute")]
  [InlineData("Read", @"C:\P\base.dwg", "Civil 3D native drawing file", "civil3d_query")]
  [InlineData("Write", @"C:\P\Sheets.dst", "Civil 3D native sheet set file", "SheetSets.Help()")]
  public void KindProblem_NativeFiles_PointToTheCivil3dTools(string tool, string path, string kind, string pointer)
  {
    var why = FileTools.KindProblem(tool, path, head: null, TwoConnectors);
    Assert.Contains(kind, why);
    Assert.Contains(pointer, why);
    Assert.DoesNotContain("Connectors on", why);
  }

  [Theory]
  [InlineData("Write", @"C:\P\index.csv", null)]
  [InlineData("Write", @"C:\P\notes", null)]
  [InlineData("Read", @"C:\P\plans.pdf", null)]
  [InlineData("Read", @"C:\P\photo.JPG", null)]
  public void KindProblem_TextAndWhatReadOpens_AreFine(string tool, string path, string? expected) =>
    Assert.Equal(expected, FileTools.KindProblem(tool, path, head: null, TwoConnectors));

  [Fact]
  public void KindProblem_ExistingFiles_AreJudgedByTheirBytes()
  {
    // A text file with an odd extension is text; a binary file with a text-looking one isn't
    Assert.Null(FileTools.KindProblem("Edit", @"C:\P\points.pnts", TextBytes, NoConnectors));
    Assert.NotNull(FileTools.KindProblem("Edit", @"C:\P\data.txt", ZipBytes.Concat(new byte[] { 0 }).ToArray(), NoConnectors));
  }

  [Fact]
  public void KindProblem_OtherBinaryKinds_PointToTheConnectorsOn()
  {
    var create = FileTools.KindProblem("Write", @"C:\P\report.xlsx", head: null, TwoConnectors)!;
    Assert.Contains("can't create .xlsx files", create);
    Assert.Contains("Connectors on: Microsoft 365, Bluebeam", create);
    Assert.Contains("Search their tools", create);
    Assert.Contains("CSV", create);

    var read = FileTools.KindProblem("Read", @"C:\P\specs.docx", new byte[] { 0x50, 0x4B, 0, 0 }, TwoConnectors)!;
    Assert.Contains("can't read .docx files", read);
    Assert.Contains("Connectors on", read);
  }

  [Fact]
  public void KindProblem_NoConnectorsOn_SaysSoAndPointsToTheMenu()
  {
    var why = FileTools.KindProblem("Write", @"C:\P\markup.pdf", head: null, NoConnectors)!;
    Assert.Contains("No connectors are on", why);
    Assert.Contains("Connectors menu", why);
  }

  [Fact]
  public void SystemPromptLine_NamesNativeFilesAndTheConnectorsOn()
  {
    var on = FileTools.SystemPromptLine(Roots, WriteRoots, TwoConnectors, Work);
    Assert.Contains("Civil 3D native files (.dwg, .dwt, .dst, …)", on);
    Assert.Contains("(Microsoft 365, Bluebeam)", on);
    Assert.Contains("ask the user to attach a file", on);
    // A query script that unzipped an .xlsx was tried in the palette test (2026-12-31)
    Assert.Contains("don't write civil3d_query or civil3d_execute scripts to open them", on);
    Assert.Contains("say which connectors you checked", on);
    Assert.Contains("You have no shell", on);
    var off = FileTools.SystemPromptLine(Roots, WriteRoots, NoConnectors, Work);
    Assert.Contains("none are on now", off);
    Assert.Contains("until the drawing is saved", FileTools.SystemPromptLine(Roots, Array.Empty<string>(), NoConnectors, Work));
    // Where the settings file is, so Claude doesn't guess
    Assert.Contains(Work + @"\palette-files.json", on);
    Assert.DoesNotContain("ProjectWise", on);
  }

  [Fact]
  public void SystemPromptLine_ProjectWise_SaysWrittenFilesAreLocalOnly()
  {
    string[] pw = { @"C:\pwworking\central01\d5561641" };
    Assert.Contains("only on this computer until the user adds it to ProjectWise", FileTools.SystemPromptLine(pw, pw, NoConnectors, Work));
  }

  [Fact]
  public void Decide_OutsideRead_GivesTheSettingsFilesFullPath()
  {
    var (_, why) = FileTools.Decide("Read", In("""{"file_path":"C:\\Other\\x.txt"}"""), Roots, Work, strict: false);
    Assert.Contains(Work + @"\palette-files.json", why);
  }

  [Fact]
  public void DescribeWrite_NewFile_ShowsTheContent()
  {
    var view = FileTools.DescribeWrite("Write", In("""{"file_path":"C:\\P\\a.csv","content":"x,y\n1,2\n"}"""), existing: null);
    Assert.Equal("Claude wants to create a file", view.Heading);
    Assert.Equal("New file, 2 lines", view.Summary);
    Assert.Equal("x,y\n1,2\n", view.Body);
    Assert.Null(view.Risk);
  }

  [Fact]
  public void DescribeWrite_Replace_ShowsADiff_AndIsRisky()
  {
    var view = FileTools.DescribeWrite("Write", In("""{"file_path":"C:\\P\\a.csv","content":"x,y\n1,3\n"}"""), existing: "x,y\r\n1,2\r\n");
    Assert.Equal("Claude wants to replace a file", view.Heading);
    Assert.Equal("  x,y\r\n- 1,2\r\n+ 1,3", view.Body);
    Assert.NotNull(view.Risk);
  }

  [Fact]
  public void DescribeWrite_Edit_DiffsTheTwoStrings()
  {
    var view = FileTools.DescribeWrite("Edit", In("""{"file_path":"C:\\P\\a.md","old_string":"A\nB","new_string":"A\nC","replace_all":true}"""), existing: "whatever");
    Assert.Equal("Claude wants to change a file", view.Heading);
    Assert.Contains("every match", view.Summary);
    Assert.Equal("  A\r\n- B\r\n+ C", view.Body);
    Assert.Null(view.Risk);
  }

  [Fact]
  public void LineDiff_FoldsLongUnchangedRuns()
  {
    var before = string.Join("\n", Enumerable.Range(1, 20).Select(i => $"line {i}"));
    var after = before.Replace("line 10", "line ten");
    var diff = FileTools.LineDiff(before, after, context: 2).Split("\r\n");
    Assert.Equal(new[]
    {
      "  … 7 unchanged lines", "  line 8", "  line 9", "- line 10", "+ line ten", "  line 11", "  line 12", "  … 8 unchanged lines",
    }, diff);
  }

  [Fact]
  public void LineDiff_InsertedAndRemovedLines()
  {
    Assert.Equal("  a\r\n+ b\r\n  c", FileTools.LineDiff("a\nc", "a\nb\nc"));
    Assert.Equal("  a\r\n- b\r\n  c", FileTools.LineDiff("a\nb\nc", "a\nc"));
    Assert.Equal("(no changes)", FileTools.LineDiff("a\n", "a"));
  }

  [Theory]
  [InlineData("Read", """{"file_path":"C:\\P\\points.csv"}""", "points.csv")]
  [InlineData("Write", """{"file_path":"C:\\P\\index.csv","content":""}""", "Write index.csv")]
  [InlineData("Edit", """{"file_path":"C:\\P\\notes.md"}""", "Edit notes.md")]
  [InlineData("Read", """{"file_path":"C:\\P\\plans.pdf","pages":"3-5"}""", "plans.pdf (pages 3-5)")]
  [InlineData("Glob", """{"pattern":"*.pdf","path":"C:\\P\\Specs"}""", "Find *.pdf in Specs")]
  [InlineData("Grep", """{"pattern":"C-10","path":"C:\\P"}""", "Search for \"C-10\" in P")]
  public void StepText(string tool, string input, string text) => Assert.Equal(text, FileTools.StepText(tool, In(input)));
}

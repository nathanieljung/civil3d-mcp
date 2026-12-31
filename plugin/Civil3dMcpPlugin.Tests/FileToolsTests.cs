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
  public void DenyRules_CoverClaudeFoldersAndPaletteFiles()
  {
    var rules = FileTools.DenyRules(Work);
    Assert.Contains("Read(//**/.claude/**)", rules);
    Assert.Contains("Read(//c/Users/u/AppData/Local/Civil3dMcp/claude/palette-*.json)", rules);
    Assert.Contains("Read(//c/Users/u/AppData/Local/Civil3dMcp/claude/mcp-config.json)", rules);
  }

  [Theory]
  [InlineData("Read", """{"file_path":"C:\\P\\points.csv"}""", "points.csv")]
  [InlineData("Read", """{"file_path":"C:\\P\\plans.pdf","pages":"3-5"}""", "plans.pdf (pages 3-5)")]
  [InlineData("Glob", """{"pattern":"*.pdf","path":"C:\\P\\Specs"}""", "Find *.pdf in Specs")]
  [InlineData("Grep", """{"pattern":"C-10","path":"C:\\P"}""", "Search for \"C-10\" in P")]
  public void StepText(string tool, string input, string text) => Assert.Equal(text, FileTools.StepText(tool, In(input)));
}

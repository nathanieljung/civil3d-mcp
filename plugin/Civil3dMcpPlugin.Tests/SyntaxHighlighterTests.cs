using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class SyntaxHighlighterTests
{
  private static List<(string Text, Syntax Kind)> Tokens(string line, string language)
  {
    bool inComment = false;
    return SyntaxHighlighter.Tokenize(line, language, ref inComment).Select(t => (line.Substring(t.Start, t.Length), t.Kind)).ToList();
  }

  [Fact]
  public void CSharp_KeywordsStringsNumbersTypesComments()
  {
    var tokens = Tokens("var lt = (LayerTable)Transaction.GetObject(id, OpenMode.ForRead); // read 2 \"x\"", "csharp");
    Assert.Contains(("var", Syntax.Keyword), tokens);
    Assert.Contains(("LayerTable", Syntax.Type), tokens);
    Assert.Contains(("OpenMode", Syntax.Type), tokens);
    Assert.DoesNotContain(tokens, t => t.Text == "GetObject");          // a method call isn't a type
    Assert.DoesNotContain(tokens, t => t.Text == "ForRead");            // nor is a member after a dot
    Assert.Contains(("// read 2 \"x\"", Syntax.Comment), tokens);         // everything after // is comment
  }

  [Fact]
  public void CSharp_InterpolatedAndVerbatimStrings()
  {
    Assert.Contains(("$\"\\n{layer.Name}\"", Syntax.String), Tokens("Editor.WriteMessage($\"\\n{layer.Name}\");", "cs"));
    Assert.Contains(("@\"C:\\temp\\\"", Syntax.String), Tokens("var p = @\"C:\\temp\\\";", "cs"));
    Assert.Contains(("1.25", Syntax.Number), Tokens("double x = 1.25;", "cs"));
  }

  [Fact]
  public void BlockComments_CarryAcrossLines()
  {
    bool inComment = false;
    var first = SyntaxHighlighter.Tokenize("int a = 1; /* start", "csharp", ref inComment);
    Assert.True(inComment);
    var middle = SyntaxHighlighter.Tokenize("still a comment", "csharp", ref inComment);
    Assert.Equal(Syntax.Comment, Assert.Single(middle).Kind);
    var last = SyntaxHighlighter.Tokenize("end */ int b;", "csharp", ref inComment);
    Assert.False(inComment);
    Assert.Equal((0, 6, Syntax.Comment), (last[0].Start, last[0].Length, last[0].Kind));
    Assert.Contains(last, t => t.Kind == Syntax.Keyword);   // int
  }

  [Fact]
  public void Json_KeysValuesAndLiterals()
  {
    var tokens = Tokens("{ \"name\": \"Dark\", \"dark\": true, \"uiSize\": 10, \"fonts\": null }", "json");
    Assert.Contains(("\"name\"", Syntax.Type), tokens);      // keys
    Assert.Contains(("\"Dark\"", Syntax.String), tokens);    // values
    Assert.Contains(("true", Syntax.Keyword), tokens);
    Assert.Contains(("10", Syntax.Number), tokens);
    Assert.Contains(("null", Syntax.Keyword), tokens);
  }

  [Theory]
  [InlineData("python", "def area(r): # circle", "def", "# circle")]
  [InlineData("powershell", "foreach ($f in $files) { # each", "foreach", "# each")]
  [InlineData("sql", "SELECT name FROM layers -- all", "SELECT", "-- all")]
  [InlineData("lisp", "(defun c:test () ; mine", "defun", "; mine")]
  public void OtherLanguages(string language, string line, string keyword, string comment)
  {
    var tokens = Tokens(line, language);
    Assert.Contains((keyword, Syntax.Keyword), tokens);
    Assert.Contains((comment, Syntax.Comment), tokens);
  }

  [Theory]
  [InlineData("")]
  [InlineData("text")]
  [InlineData("output")]
  public void PlainBlocks_AreNotHighlighted(string language) =>
    Assert.Empty(Tokens("Command: LAYER 2 \"x\" // y", language));

  [Fact]
  public void NumbersInsideNamesAreNotNumbers() =>
    Assert.DoesNotContain(Tokens("var C3D2027 = layer2;", "csharp"), t => t.Kind == Syntax.Number);

  [Fact]
  public void Renderer_ColorsCodeBlockRuns_AndKeepsColorAcrossAWrap()
  {
    var md = "```csharp\nvar message = \"a long string that will certainly need to wrap in a narrow palette\";\n```";
    var runs = MarkdownRenderer.Render(md, width: 30);
    Assert.Contains(runs, r => r.Text == "var" && r.Syntax == Syntax.Keyword);
    var strings = runs.Where(r => r.Syntax == Syntax.String).ToList();
    Assert.True(strings.Count >= 2);                                  // the string continues on the next line
    var lines = string.Concat(runs.Select(r => r.Text)).Split('\n').Skip(1).Where(l => l != " ").ToList();
    Assert.All(lines, l => Assert.Equal(lines[0].Length, l.Length)); // still one even block
  }
}

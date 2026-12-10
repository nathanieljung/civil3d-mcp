using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class MarkdownRendererTests
{
  private static string Text(IEnumerable<MdRun> runs) => string.Concat(runs.Select(r => r.Text));

  [Fact]
  public void Bold_RemovesMarkersAndMarksTheRun()
  {
    var runs = MarkdownRenderer.Render("The pond needs **1,240 CY** of fill.");
    Assert.Equal("The pond needs 1,240 CY of fill.", Text(runs));
    Assert.Contains(runs, r => r.Text == "1,240 CY" && r.Bold);
    Assert.DoesNotContain(runs, r => r.Text.Contains("**"));
  }

  [Theory]
  [InlineData("***bold italic***")]
  [InlineData("___bold italic___")]
  [InlineData("**_bold italic_**")]
  [InlineData("*__bold italic__*")]
  public void BoldItalic(string markdown)
  {
    var runs = MarkdownRenderer.Render("A " + markdown + " B");
    Assert.Equal("A bold italic B", Text(runs));
    Assert.Contains(runs, r => r.Text == "bold italic" && r.Bold && r.Italic);
  }

  [Fact]
  public void Italic_Code_Strike_Link()
  {
    var runs = MarkdownRenderer.Render("*soft* `EG` ~~old~~ [docs](https://example.com/a)");
    Assert.Equal("soft  EG  old docs", Text(runs));   // inline code gets a space of padding each side
    Assert.Contains(runs, r => r.Text == "soft" && r.Italic);
    Assert.Contains(runs, r => r.Text == "EG" && r.Kind == MdKind.InlineCode && r.Mono && r.Shaded);
    Assert.Contains(runs, r => r.Text == "old" && r.Strike);
    Assert.Contains(runs, r => r.Text == "docs" && r.Kind == MdKind.Link && r.Url == "https://example.com/a");
  }

  [Theory]
  [InlineData("C-ANNO_TRAN_LT layer")]          // underscores inside names aren't italics
  [InlineData("2 * 3 * 4 = 24")]                // spaced asterisks aren't italics
  [InlineData("**unfinished bold")]             // still streaming: shown as typed
  [InlineData("file_name_with_parts.dwg")]
  public void LeavesNonMarkupAlone(string text) =>
    Assert.Equal(text, Text(MarkdownRenderer.Render(text)));

  [Fact]
  public void CodeSpanContentIsNotParsed()
  {
    var runs = MarkdownRenderer.Render("Use `**not bold**` here");
    Assert.Contains(runs, r => r.Text == "**not bold**" && r.Kind == MdKind.InlineCode && !r.Bold);
  }

  [Fact]
  public void InlineCode_IsPaddedBySeparateUiFontRuns()
  {
    var runs = MarkdownRenderer.Render("a `EG` b");
    var i = runs.FindIndex(r => r.Kind == MdKind.InlineCode);
    Assert.Equal(MdKind.CodePad, runs[i - 1].Kind);
    Assert.Equal(MdKind.CodePad, runs[i + 1].Kind);
    Assert.False(runs[i - 1].Mono);                   // padding stays in the UI font
    Assert.True(runs[i - 1].Shaded && runs[i + 1].Shaded);
  }

  [Fact]
  public void Headings_Lists_Quotes_Rules()
  {
    var runs = MarkdownRenderer.Render("## Results\n- first\n  - nested **b**\n3. third\n> note\n---");
    Assert.Equal("Results\n• first\n◦ nested b\n3. third\n│ note\n" + new string('─', 28), Text(runs));
    Assert.Contains(runs, r => r.Text == "Results" && r.Kind == MdKind.Heading && r.Bold && r.Scale > 1);
    Assert.Contains(runs, r => r.Text == "b" && r.Bold && r.Level == 1 && r.Hang == "◦ ");
    Assert.Contains(runs, r => r.Text == "note" && r.Kind == MdKind.Quote && r.Italic && r.Hang == "│ ");
    Assert.Contains(runs, r => r.Text == "│ " && r.Kind == MdKind.QuoteBar && r.Mono);
  }

  [Fact]
  public void ListParagraphs_KeepTheirIndentOnEveryRun()
  {
    // Wrapped lines indent past the marker, so every run of the item carries the same level and marker
    var runs = MarkdownRenderer.Render("1. Inspect **the** drawing");
    Assert.All(runs, r => { Assert.Equal(0, r.Level); Assert.Equal("1. ", r.Hang); });
  }

  [Fact]
  public void TaskList_ShowsCheckBoxes()
  {
    var runs = MarkdownRenderer.Render("- [x] Table\n- [ ] Something else?");
    Assert.Equal("☑ Table\n☐ Something else?", Text(runs));
    Assert.Contains(runs, r => r.Text == "☑ " && r.Kind == MdKind.TaskDone && r.Symbol);
    Assert.Contains(runs, r => r.Text == "☐ " && r.Kind == MdKind.TaskOpen && r.Symbol);
  }

  [Fact]
  public void FencedCode_IsOneShadedBlockWithItsLanguage()
  {
    var runs = MarkdownRenderer.Render("Run this:\n```csharp\nvar x = a * b * c;\nreturn **x**;\n```\nDone.");
    var lines = Text(runs).Split('\n');
    Assert.Equal("Run this:", lines[0]);
    Assert.Equal("C#", lines[1]);
    Assert.Equal(" ", lines[2]);                         // thin spacer: room for the frame
    Assert.Equal(" var x = a * b * c; ", lines[3]);     // padded on both sides
    Assert.Equal(" return **x**;      ", lines[4]);     // as wide as the longest line, markup kept
    Assert.Equal(" ", lines[5]);
    Assert.Equal("Done.", lines[6]);
    Assert.Contains(runs, r => r.Text == "C#" && r.Kind == MdKind.Muted);
    Assert.All(runs.Where(r => r.Kind == MdKind.Code), r => { Assert.True(r.Shaded); Assert.Equal(1, r.Level); });
  }

  [Fact]
  public void LongCodeLines_WrapInsideTheBlock()
  {
    var md = "```json\n{ \"name\": \"Dark Calibri\", \"base\": \"Autodesk dark\", \"dark\": true, \"colors\": {} }\n```";
    var runs = MarkdownRenderer.Render(md, width: 30);
    var lines = Text(runs).Split('\n').Skip(1).Where(l => l != " ").ToList();   // after the "JSON" label, without spacers
    Assert.True(lines.Count > 2);
    Assert.All(lines, l => Assert.Equal(lines[0].Length, l.Length));   // one even block
    Assert.All(lines, l => Assert.True(l.Length <= 30));
    Assert.All(lines.Skip(1), l => Assert.StartsWith("     ", l));     // continuation lines indented
    var joined = string.Join(" ", lines.Select(l => l.Trim()));
    Assert.Equal("{ \"name\": \"Dark Calibri\", \"base\": \"Autodesk dark\", \"dark\": true, \"colors\": {} }",
      System.Text.RegularExpressions.Regex.Replace(joined, @"\s+", " "));
  }

  [Theory]
  [InlineData("```\ncode\n```", true)]
  [InlineData("| a | b |\n|---|---|", true)]
  [InlineData("just text", false)]
  public void DependsOnWidth(string markdown, bool expected) => Assert.Equal(expected, MarkdownRenderer.DependsOnWidth(markdown));

  [Fact]
  public void UnclosedFence_RendersTheRestAsCode()
  {
    var runs = MarkdownRenderer.Render("```\nline one\nline two");
    Assert.Equal(" \n line one \n line two \n ", Text(runs));   // spacer, lines, spacer
    Assert.All(runs.Where(r => r.Text.Trim().Length > 0), r => Assert.Equal(MdKind.Code, r.Kind));
  }

  [Fact]
  public void Table_IsABorderedGridInTheCodeFont()
  {
    var md = "| Surface | Area (ac) |\n|---|--:|\n| EG | 12.4 |\n| **FG** | 3.25 |";
    var runs = MarkdownRenderer.Render(md);
    var lines = Text(runs).Split('\n');
    Assert.Equal(3, lines.Length);
    Assert.Equal(" Surface │ Area (ac) ", lines[0]);
    Assert.Equal(" EG      │      12.4 ", lines[1]);      // right-aligned numbers
    Assert.Equal(" FG      │      3.25 ", lines[2]);      // cell markup removed
    Assert.Contains(runs, r => r.Kind == MdKind.TableHeader && r.Bold && r.Shaded && r.Mono);
    Assert.All(runs.Where(r => r.Text.Contains('│') || r.Text.Contains('─')), r => Assert.Equal(MdKind.Border, r.Kind));
    Assert.All(runs.Where(r => r.Text != "\n"), r => Assert.True(r.Mono));
  }

  [Fact]
  public void BordersAreSeparateRuns()
  {
    // A box-drawing character inside a text run made the RichTextBox switch fonts for the rest of it
    var runs = MarkdownRenderer.Render("| a | b |\n|---|---|\n| 1 | 2 |");
    Assert.DoesNotContain(runs, r => r.Kind != MdKind.Border && (r.Text.Contains('│') || r.Text.Contains('┼')));
  }

  [Fact]
  public void TextAroundATableKeepsItsLines()
  {
    var text = Text(MarkdownRenderer.Render("Before\n| a | b |\n|---|---|\n| 1 | 2 |\nAfter"));
    Assert.Equal("Before\n a │ b \n 1 │ 2 \nAfter", text);
  }

  [Fact]
  public void WideTable_BecomesOneCardPerRow()
  {
    var md = "| Layer | Purpose | Plots? |\n|---|---|---|\n| C-ANNO | General annotation | Yes |\n| C-ANNO-NPLT | Notes that don't print | No |";
    var runs = MarkdownRenderer.Render(md, width: 30);
    // One paragraph per card (soft line breaks), a blank line between cards
    Assert.Equal("C-ANNO\vPurpose: General annotation\vPlots?: Yes\n\nC-ANNO-NPLT\vPurpose: Notes that don't print\vPlots?: No", Text(runs));
    Assert.Contains(runs, r => r.Text == "C-ANNO" && r.Bold);
    Assert.Contains(runs, r => r.Text == "Purpose: " && r.Kind == MdKind.Label && r.Bold && r.Hang == "    ");
  }

  [Fact]
  public void WideTable_WithRowNumbers_BecomesANumberedList()
  {
    var md = "| # | Problem | Objects |\n|---|---|---|\n| 1 | Curb return alignment shares the site with the feature lines | 2C6F9, 2D8F2 |\n| 2 | Vertex at elevation 0.000 | 2F81F |";
    var runs = MarkdownRenderer.Render(md, width: 30);
    Assert.Equal("1. Problem: Curb return alignment shares the site with the feature lines\vObjects: 2C6F9, 2D8F2\n\n" +
                 "2. Problem: Vertex at elevation 0.000\vObjects: 2F81F", Text(runs));
    // Wrapped and following lines line up past the number
    Assert.All(runs.Where(r => r.Text.StartsWith("1") || r.Text.Contains("Curb")), r => Assert.Equal("1. ", r.Hang));
  }

  [Theory]
  [InlineData("| a | b |\n|---|---|\n| 1 | 2 |", true)]
  [InlineData("Before\n| a | b |\n| --- | :-: |", true)]
  [InlineData("A | B is not a table", false)]
  [InlineData("- list\n---", false)]
  public void HasTable(string markdown, bool expected) => Assert.Equal(expected, MarkdownRenderer.HasTable(markdown));

  [Fact]
  public void ToPlain_TurnsSoftBreaksIntoNewlines() =>
    Assert.DoesNotContain('\v', MarkdownRenderer.ToPlain("| a | b | c |\n|---|---|---|\n| 1 | a long cell that is wide | x |"));

  [Fact]
  public void ToPlain_StripsMarkup() =>
    Assert.Equal("Checked 3 surfaces: EG and FG", MarkdownRenderer.ToPlain("Checked **3** surfaces: `EG` and *FG*"));
}

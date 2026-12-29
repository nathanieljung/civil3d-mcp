using System.Drawing;
using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class RtfFragmentTests
{
  private static RtfRun R(string text, int indent = 0, int hang = 0, bool bold = false, Color? color = null, Color? back = null, string font = "Segoe UI", float pt = 9f) =>
    new(text, color ?? Color.White, back ?? Color.Black, font, pt, Bold: bold, IndentTwips: indent, HangTwips: hang);

  [Fact]
  public void Header_HasEachFontAndColorOnce()
  {
    var rtf = RtfFragment.Build(new[] { R("a"), R("b", font: "Consolas"), R("c"), R("d", color: Color.Red) });
    Assert.StartsWith(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil Segoe UI;}{\f1\fnil Consolas;}}", rtf);
    Assert.Contains(@"{\colortbl ;\red255\green255\blue255;\red0\green0\blue0;\red255\green0\blue0;}", rtf);
    Assert.EndsWith("}", rtf);
  }

  [Fact]
  public void EveryRun_StatesAllItsFormatting()
  {
    var rtf = RtfFragment.Build(new[] { R("x", bold: true), R("y") });
    Assert.Contains(@"\f0\fs18\cf1\highlight2\b\i0\ulnone\strike0 x", rtf);
    Assert.Contains(@"\f0\fs18\cf1\highlight2\b0\i0\ulnone\strike0 y", rtf);
  }

  [Theory]
  [InlineData(9f, 18)]
  [InlineData(9.25f, 19)]   // RTF sizes are half points: the nearest one
  [InlineData(10.35f, 21)]
  public void HalfPoints_Rounds(float points, int expected) => Assert.Equal(expected, RtfFragment.HalfPoints(points));

  [Fact]
  public void SpecialCharacters_AreEscaped()
  {
    var rtf = RtfFragment.Build(new[] { R("a\\b{c}\td ▸ é 😀") });
    var u = @"\u";   // kept apart so the test file never holds a \u escape the compiler could read
    Assert.Contains(@"a\\b\{c\}\tab d " + u + "9656? " + u + "233? " + u + "-10179?" + u + "-8704?", rtf);
  }

  [Fact]
  public void Newlines_ArePars_WithTheParagraphIndents()
  {
    // A heading, then a bullet whose wrapped lines hang past "• "
    var rtf = RtfFragment.Build(new[] { R("Title\n"), R("• item\n", indent: 300, hang: 150) });
    Assert.Contains(@"\pard\li0\fi0 ", rtf);
    Assert.Contains(@"\par" + "\n" + @"\pard\li450\fi-150 ", rtf);
  }

  [Fact]
  public void LeadingNewlines_EndThePreviousParagraph_AndDontTakeTheIndent()
  {
    // "\n\nCode" with an indent: the two newlines close paragraphs that keep no indent, the code's paragraph has it
    var rtf = RtfFragment.Build(new[] { R("Text"), R("\n\ncode", indent: 200) });
    var pards = System.Text.RegularExpressions.Regex.Matches(rtf, @"\\pard\\li(\d+)\\fi(-?\d+)").Select(m => m.Groups[1].Value).ToArray();
    Assert.Equal(new[] { "0", "0", "200" }, pards);
  }

  [Fact]
  public void LastRunWithTextInAParagraph_SetsItsIndent()
  {
    var rtf = RtfFragment.Build(new[] { R("a", indent: 100), R("b", indent: 400) });
    Assert.Contains(@"\pard\li400\fi0 ", rtf);
    Assert.DoesNotContain(@"\li100", rtf);
  }

  [Fact]
  public void EmptyRuns_AreSkipped() =>
    Assert.Equal(RtfFragment.Build(new[] { R("a") }), RtfFragment.Build(new[] { R(""), R("a"), R("") }));

  [Fact]
  public void Twips_TruncateLikeRichTextBox()
  {
    Assert.Equal(300, RtfFragment.Twips(20, 96f));
    Assert.Equal(149, RtfFragment.Twips(10, 96.5f));   // 149.2 truncated
    Assert.Equal(0, RtfFragment.Twips(0, 144f));
  }
}

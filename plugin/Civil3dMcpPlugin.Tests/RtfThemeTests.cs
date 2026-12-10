using System.Drawing;
using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class RtfThemeTests
{
  private const string Sample =
    @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}{\f1\fnil\fcharset0 Consolas;}}" +
    @"{\colortbl ;\red31\green78\blue140;\red107\green107\blue107;\red1\green2\blue3;}" +
    @"\viewkind4\uc1\pard\cf1\b\f0\fs18 You: hi\cf2\b0\i\fs18  work\cf3\fs27  other\par}";

  private static Dictionary<int, Color> Map(params (int From, Color To)[] pairs) => pairs.ToDictionary(p => p.From, p => p.To);

  [Fact]
  public void RemapsMappedColors_LeavesOthers()
  {
    var rtf = RtfTheme.Remap(Sample, Map((0x1F4E8C, Color.FromArgb(0x7C, 0xC8, 0xF0)), (0x6B6B6B, Color.FromArgb(0xB4, 0xBC, 0xC8))),
      "Segoe UI", "Segoe UI", 9, 9);

    Assert.Contains(@"\red124\green200\blue240;", rtf);
    Assert.Contains(@"\red180\green188\blue200;", rtf);
    Assert.Contains(@"\red1\green2\blue3;", rtf);       // not in the map
    Assert.DoesNotContain(@"\red31\green78\blue140", rtf);
    Assert.EndsWith(@"\cf3\fs27  other\par}", rtf);     // text and formatting untouched
  }

  [Fact]
  public void ColorsOutsideTheColorTableAreNotTouched()
  {
    // A color-like sequence in the text must not change
    var text = Sample.Replace("You: hi", @"You: \\red31\\green78\\blue140");
    var rtf = RtfTheme.Remap(text, Map((0x1F4E8C, Color.White)), "Segoe UI", "Segoe UI", 9, 9);
    Assert.Contains(@"You: \\red31\\green78\\blue140", rtf);
  }

  [Fact]
  public void ReplacesTheUiFontOnly()
  {
    var rtf = RtfTheme.Remap(Sample, Map(), "Segoe UI", "Artifakt Element", 9, 9);
    Assert.Contains(@"{\f0\fnil\fcharset0 Artifakt Element;}", rtf);
    Assert.Contains(@"{\f1\fnil\fcharset0 Consolas;}", rtf);
  }

  [Fact]
  public void ScalesFontSizes()
  {
    var rtf = RtfTheme.Remap(Sample, Map(), "Segoe UI", "Segoe UI", 9, 12);
    Assert.Contains(@"\fs24 You", rtf);   // 18 half-points * 12/9
    Assert.Contains(@"\fs36  other", rtf); // 27 * 12/9
    Assert.DoesNotContain(@"\fs18", rtf);
  }

  [Fact]
  public void BuiltInThemes_ConversationColorsAreDistinct()
  {
    // ApplyTheme maps colors by value, so two roles sharing a color would merge
    foreach (var theme in Themes.BuiltIn)
    {
      var roles = theme.ConversationRoles.Select(c => c.ToArgb() & 0xFFFFFF).ToList();
      Assert.True(roles.Distinct().Count() == roles.Count, theme.Name + " reuses a conversation color");
    }
  }

  [Fact]
  public void BuiltInThemes_CodeBackgroundDiffersFromThePage()
  {
    // Code shading is remapped by value too: the same color as the page would merge with it
    foreach (var theme in Themes.BuiltIn)
      Assert.NotEqual(theme.Background.ToArgb() & 0xFFFFFF, theme.Code.ToArgb() & 0xFFFFFF);
  }

  [Theory]
  [InlineData("MatchCivil3D", true, "Autodesk dark")]
  [InlineData("MatchCivil3D", false, "Autodesk light")]
  [InlineData("AutodeskDark", false, "Autodesk dark")]
  [InlineData("Classic", true, "Classic")]
  public void ThemeFor_FollowsCivil3DOnlyWhenMatching(string choice, bool civilIsDark, string expected) =>
    Assert.Equal(expected, Theme.For(Enum.Parse<ThemeChoice>(choice), civilIsDark).Name);
}

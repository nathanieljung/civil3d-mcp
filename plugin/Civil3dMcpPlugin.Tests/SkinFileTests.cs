using System.Drawing;
using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class SkinFileTests
{
  [Fact]
  public void Parse_StartsFromTheBaseAndChangesOnlyWhatItLists()
  {
    var result = SkinFile.Parse("""
      { "name": "Night Shift", "base": "Autodesk light",
        "colors": { "background": "#1E1E1E", "accent": "#d97757" },
        "fonts": { "ui": "Segoe UI", "uiSize": 10.5 } }
      """);

    Assert.True(result.Ok);
    Assert.Empty(result.Problems);
    var t = result.Theme!;
    Assert.Equal("Night Shift", t.Name);
    Assert.Equal(Color.FromArgb(0x1E, 0x1E, 0x1E).ToArgb(), t.Background.ToArgb());
    Assert.Equal(Color.FromArgb(0xD9, 0x77, 0x57).ToArgb(), t.Accent.ToArgb());
    Assert.Equal(Themes.AutodeskLight.Panel.ToArgb(), t.Panel.ToArgb());   // from the base
    Assert.Equal("Segoe UI", t.FontFamily);
    Assert.Equal(10.5f, t.FontSize);
    Assert.False(t.IsDark);
  }

  [Fact]
  public void Parse_ReportsUnknownKeysAndBadValuesButKeepsTheRest()
  {
    var result = SkinFile.Parse("""
      { "name": "Odd", "base": "Mystery",
        "colors": { "backgroud": "#000000", "text": "blue", "link": "#0af" },
        "fonts": { "uiSize": 99 } }
      """);

    Assert.True(result.Ok);
    Assert.Contains(result.Problems, p => p.Contains("Mystery"));
    Assert.Contains(result.Problems, p => p.Contains("backgroud"));
    Assert.Contains(result.Problems, p => p.Contains("\"text\""));
    Assert.Contains(result.Problems, p => p.Contains("uiSize"));
    Assert.Equal(Color.FromArgb(0x00, 0xAA, 0xFF).ToArgb(), result.Theme!.Link.ToArgb());   // #0af short form
    Assert.Equal(Themes.AutodeskDark.Text.ToArgb(), result.Theme.Text.ToArgb());
  }

  [Theory]
  [InlineData("not json")]
  [InlineData("[1, 2]")]
  [InlineData("{ \"colors\": {} }")]
  public void Parse_RejectsWhatIsntASkin(string json) => Assert.False(SkinFile.Parse(json).Ok);

  [Fact]
  public void Parse_UsesTheFileNameWhenTheSkinHasNoName() =>
    Assert.Equal("Team Blue", SkinFile.Parse("{ \"colors\": {} }", "Team Blue").Theme!.Name);

  [Fact]
  public void Parse_KeepsConversationColorsDistinct()
  {
    var result = SkinFile.Parse("""
      { "name": "Same", "colors": { "text": "#FFFFFF", "user": "#FFFFFF", "link": "#FFFFFF" } }
      """);
    var roles = result.Theme!.ConversationRoles.Select(c => c.ToArgb() & 0xFFFFFF).ToList();
    Assert.Equal(roles.Count, roles.Distinct().Count());
  }

  [Fact]
  public void SerializeThenParse_RoundTrips()
  {
    var json = SkinFile.Serialize(Themes.AutodeskDark with { Name = "Copy" }, "Autodesk dark");
    var back = SkinFile.Parse(json);
    Assert.True(back.Ok);
    Assert.Empty(back.Problems);
    Assert.Equal(Themes.AutodeskDark with { Name = "Copy" }, back.Theme);
  }

  [Fact]
  public void EveryColorKeyIsAThemeColor()
  {
    var json = "{ \"name\": \"All\", \"colors\": { " +
               string.Join(", ", SkinFile.ColorKeys.Select(k => $"\"{k.Key}\": \"#123456\"")) + " } }";
    Assert.Empty(SkinFile.Parse(json).Problems);
  }

  [Fact]
  public void FindInReply_FindsTheSkinBlock()
  {
    var reply = "Here's a warm design.\n\n```json\n{ \"name\": \"Warm\", \"colors\": { \"accent\": \"#D97757\" } }\n```\nEnjoy.";
    Assert.StartsWith("{ \"name\": \"Warm\"", SkinFile.FindInReply(reply));
    Assert.Null(SkinFile.FindInReply("```json\n{ \"other\": 1 }\n```"));
    Assert.Null(SkinFile.FindInReply("no code here"));
  }

  [Theory]
  [InlineData("Night Shift", "Night Shift.json")]
  [InlineData("a/b:c*?", "a-b-c--.json")]
  [InlineData("...", "skin.json")]
  public void FileName_IsSafe(string name, string expected) => Assert.Equal(expected, SkinFile.FileName(name));
}

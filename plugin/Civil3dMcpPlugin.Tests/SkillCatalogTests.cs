using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class SkillCatalogTests
{
  private static SkillInfo Skill(string name, string source = SkillInfo.User) => new(name, source, null, false);

  [Theory]
  [InlineData("pdf", "pdf")]
  [InlineData("anthropic-skills:docx", "docx")]
  [InlineData("plugin:sub:name", "name")]
  public void BareName_DropsThePluginPrefix(string name, string bare)
  {
    Assert.Equal(bare, Skill(name).BareName);
    Assert.Equal(bare, Skill(name).DisplayName);
  }

  [Fact]
  public void Overrides_AreNull_WhenNoSkillIsTurnedOn()
  {
    Assert.Null(SkillCatalog.BuildOverrides(Array.Empty<SkillInfo>(), new[] { Skill("pdf") }));
  }

  [Fact]
  public void Overrides_TurnOffEveryOtherSkill_ByBareName_InOrder()
  {
    var known = new[] { Skill("xlsx"), Skill("anthropic-skills:docx", SkillInfo.ClaudeAi), Skill("pdf"), Skill("review", SkillInfo.BuiltIn) };
    var overrides = SkillCatalog.BuildOverrides(new[] { Skill("pdf") }, known)!;
    Assert.Equal(new[] { "docx", "review", "xlsx" }, overrides.Select(p => p.Key));
    Assert.All(overrides, p => Assert.Equal("off", p.Value!.ToString()));
  }

  [Fact]
  public void Overrides_KeepABareName_WhenAnySkillWithItIsOn()
  {
    // skillOverrides matches bare names, so turning on one "docx" keeps both on
    var known = new[] { Skill("docx"), Skill("anthropic-skills:docx", SkillInfo.ClaudeAi), Skill("pdf") };
    var overrides = SkillCatalog.BuildOverrides(new[] { Skill("anthropic-skills:docx", SkillInfo.ClaudeAi) }, known)!;
    Assert.Equal(new[] { "pdf" }, overrides.Select(p => p.Key));
  }

  [Theory]
  [InlineData("---\nname: pdf\ndescription: Read and write PDFs\n---\n# PDF", "Read and write PDFs")]
  [InlineData("---\r\nname: pdf\r\ndescription: \"Quoted: yes\"\r\n---\r\nBody", "Quoted: yes")]
  [InlineData("---\nname: pdf\ndescription: 'single'\n---", "single")]
  [InlineData("---\nname: pdf\n---\ndescription: not in frontmatter", null)]
  [InlineData("# No frontmatter\ndescription: nope", null)]
  [InlineData("---\ndescription:   \n---", null)]
  public void ParseDescription_ReadsTheFrontmatter(string text, string? expected)
  {
    Assert.Equal(expected, SkillCatalog.ParseDescription(text));
  }
}

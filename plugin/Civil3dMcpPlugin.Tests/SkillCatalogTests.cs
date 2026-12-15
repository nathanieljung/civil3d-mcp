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

  private static string TempDir() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "skilltest-" + Guid.NewGuid().ToString("N"))).FullName;

  private static string MakeDefault(string root, string name)
  {
    var dir = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
    File.WriteAllText(Path.Combine(dir, "SKILL.md"), "---" + Environment.NewLine + "name: " + name + Environment.NewLine + "description: test" + Environment.NewLine + "---" + Environment.NewLine + "body");
    return dir;
  }

  [Fact]
  public void InstallDefaults_CopiesOnce_AndOffersTheNameOnce()
  {
    var src = TempDir(); var dest = TempDir();
    MakeDefault(src, "civil3d-handoff");
    var seeded = new HashSet<string>();

    Assert.Equal(new[] { "civil3d-handoff" }, SkillCatalog.InstallDefaults(src, dest, seeded));
    Assert.True(File.Exists(Path.Combine(dest, "civil3d-handoff", "SKILL.md")));

    // The user deletes it: it must not come back
    Directory.Delete(Path.Combine(dest, "civil3d-handoff"), true);
    Assert.Empty(SkillCatalog.InstallDefaults(src, dest, seeded));
    Assert.False(Directory.Exists(Path.Combine(dest, "civil3d-handoff")));
  }

  [Fact]
  public void InstallDefaults_KeepsAnExistingFolder()
  {
    var src = TempDir(); var dest = TempDir();
    MakeDefault(src, "civil3d-handoff");
    var mine = Directory.CreateDirectory(Path.Combine(dest, "civil3d-handoff")).FullName;
    File.WriteAllText(Path.Combine(mine, "SKILL.md"), "mine");

    SkillCatalog.InstallDefaults(src, dest, new HashSet<string>());
    Assert.Equal("mine", File.ReadAllText(Path.Combine(mine, "SKILL.md")));
  }

  [Fact]
  public void InstallDefaults_SkipsFoldersWithoutSkillFile()
  {
    var src = TempDir(); var dest = TempDir();
    Directory.CreateDirectory(Path.Combine(src, "empty"));
    Assert.Empty(SkillCatalog.InstallDefaults(src, dest, new HashSet<string>()));
  }
}

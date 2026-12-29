using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class SlashMatcherTests
{
  private static SlashCommand Cmd(string name, string desc = "d") => new(name, desc, _ => { });

  private static readonly SlashCommand[] All =
  {
    Cmd("new"), Cmd("model"), Cmd("compact"), Cmd("context"), Cmd("cost"), Cmd("plan"), Cmd("help"),
  };

  [Theory]
  [InlineData("/", true)]
  [InlineData("/co", true)]
  [InlineData("/co ", false)]   // a space: the name is done, arguments follow
  [InlineData("co", false)]
  [InlineData("", false)]
  [InlineData("/model opus", false)]
  public void IsListing_OnlyForSlashAndLettersWithNoSpace(string text, bool expected) =>
    Assert.Equal(expected, SlashMatcher.IsListing(text));

  [Fact]
  public void Filter_BareSlash_ListsEverythingByName() =>
    Assert.Equal(new[] { "compact", "context", "cost", "help", "model", "new", "plan" },
      SlashMatcher.Filter(All, "/").Select(c => c.Name));

  [Fact]
  public void Filter_PrefixThenContains_ExactFirst()
  {
    var list = new[] { Cmd("rename"), Cmd("name"), Cmd("named"), Cmd("nam") };
    Assert.Equal(new[] { "nam", "name", "named", "rename" }, SlashMatcher.Filter(list, "/nam").Select(c => c.Name));
  }

  [Fact]
  public void Filter_IsCaseInsensitive_AndDropsNonMatches()
  {
    Assert.Equal(new[] { "compact", "context", "cost" }, SlashMatcher.Filter(All, "/CO").Select(c => c.Name));
    Assert.Empty(SlashMatcher.Filter(All, "/zzz"));
  }

  [Fact]
  public void Filter_KeepsTheFirstOfADuplicateName()
  {
    var first = Cmd("plan", "palette");
    var second = Cmd("PLAN", "saved");
    var list = SlashMatcher.Filter(new[] { first, second }, "/");
    Assert.Single(list);
    Assert.Same(first, list[0]);
  }

  [Fact]
  public void TryParse_ExactName_SplitsArguments()
  {
    Assert.True(SlashMatcher.TryParse(All, "/model  opus ", out var c, out var args));
    Assert.Equal("model", c.Name);
    Assert.Equal("opus", args);
    Assert.True(SlashMatcher.TryParse(All, "/CONTEXT", out c, out args));
    Assert.Equal("", args);
  }

  [Theory]
  [InlineData("/")]
  [InlineData("/mod")]               // a prefix is not a command
  [InlineData("/usr/local/file.dwg")] // a path
  [InlineData("model")]
  [InlineData("")]
  public void TryParse_NotACommand_IsOrdinaryText(string text) =>
    Assert.False(SlashMatcher.TryParse(All, text, out _, out _));
}

using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class SlashCompletionTests
{
  private static readonly SlashCommand Model = new("model", "d", _ => { })
  {
    Choices = SlashChoice.FirstArg("default|Own setting", "haiku", "sonnet", "opus", "fable"),
  };

  // Two slots: a verb, then names that depend on it
  private static readonly SlashCommand Skills = new("skills", "d", _ => { })
  {
    Choices = before => before switch
    {
      "" => new[] { new SlashChoice("on"), new SlashChoice("off"), new SlashChoice("refresh") },
      "on" => new[] { new SlashChoice("civil3d-exhibits"), new SlashChoice("civil3d-handoff") },
      _ => Array.Empty<SlashChoice>(),
    },
  };

  // One slot whose values have spaces
  private static readonly SlashCommand Resume = new("resume", "d", _ => { })
  {
    Choices = SlashChoice.FirstArg("QC the alignments", "Label the profiles", "QC the profiles"),
  };

  private static readonly SlashCommand Compact = new("compact", "d", _ => { });

  private static string[] Values(SlashCompletion? c) => c?.Items.Select(i => i.Value).ToArray() ?? Array.Empty<string>();

  [Theory]
  [InlineData("/model", "")]
  [InlineData("/model ", "")]
  [InlineData("/model so", "so")]
  [InlineData("/model   so", "so")]
  [InlineData("/skills on ", "on ")]
  [InlineData("/resume qc the ", "qc the ")]
  public void RawArgs_DropsLeadingSpacesKeepsTrailing(string text, string expected) =>
    Assert.Equal(expected, SlashMatcher.RawArgs(text));

  [Fact]
  public void NothingTyped_ListsEveryValueInTheCommandsOrder()
  {
    var c = SlashMatcher.CompleteArgs(Model, "");
    Assert.Equal(new[] { "default", "haiku", "sonnet", "opus", "fable" }, Values(c));
    Assert.Equal("", c!.Partial);
    Assert.Equal("Own setting", c.Items[0].Description);
  }

  [Fact]
  public void PartValue_FiltersExactThenPrefixThenContains()
  {
    Assert.Equal(new[] { "sonnet" }, Values(SlashMatcher.CompleteArgs(Model, "so")));
    Assert.Equal(new[] { "opus", "sonnet" }, Values(SlashMatcher.CompleteArgs(Model, "o")));   // opus starts with it, sonnet contains it
    Assert.Equal(new[] { "haiku" }, Values(SlashMatcher.CompleteArgs(Model, "HAI")));
  }

  [Fact]
  public void NoMatch_GivesAnEmptyList()
  {
    var c = SlashMatcher.CompleteArgs(Model, "gpt");
    Assert.NotNull(c);
    Assert.Empty(c!.Items);
  }

  [Fact]
  public void FinishedValue_AndASpace_OffersNothingMore() =>
    Assert.Empty(Values(SlashMatcher.CompleteArgs(Model, "sonnet ")));

  [Fact]
  public void CommandWithoutChoices_GivesNull() =>
    Assert.Null(SlashMatcher.CompleteArgs(Compact, "keep the profiles"));

  [Fact]
  public void SecondSlot_DependsOnTheFirstWord()
  {
    Assert.Equal(new[] { "on", "off", "refresh" }, Values(SlashMatcher.CompleteArgs(Skills, "")));
    Assert.Equal(new[] { "on", "off" }, Values(SlashMatcher.CompleteArgs(Skills, "o")));
    Assert.Equal(new[] { "civil3d-exhibits", "civil3d-handoff" }, Values(SlashMatcher.CompleteArgs(Skills, "on ")));
    var c = SlashMatcher.CompleteArgs(Skills, "on hand");
    Assert.Equal(new[] { "civil3d-handoff" }, Values(c));
    Assert.Equal(3, c!.Start);
    Assert.Equal("on civil3d-handoff", c.ArgsWith("on hand", c.Items[0]));
    Assert.Empty(Values(SlashMatcher.CompleteArgs(Skills, "off ")));
  }

  [Fact]
  public void ValuesWithSpaces_MatchEverythingTyped()
  {
    var c = SlashMatcher.CompleteArgs(Resume, "qc the");
    Assert.Equal(new[] { "QC the alignments", "QC the profiles" }, Values(c));
    Assert.Equal(0, c!.Start);
    Assert.Equal(new[] { "Label the profiles", "QC the profiles" }, Values(SlashMatcher.CompleteArgs(Resume, "profiles")));
    Assert.Equal(new[] { "QC the alignments" }, Values(SlashMatcher.CompleteArgs(Resume, "qc the a")));
    Assert.Equal("QC the profiles", c.ArgsWith("qc the", c.Items[1]));
  }

  [Fact]
  public void FilterChoices_DropsRepeatedAndBlankValues() =>
    Assert.Equal(new[] { "a", "b" },
      SlashMatcher.FilterChoices(new[] { new SlashChoice("a"), new SlashChoice("A"), new SlashChoice(" "), new SlashChoice("b") }, "")
        .Select(c => c.Value));

  [Fact]
  public void ChoicesThatThrow_AreTreatedAsNone()
  {
    var broken = new SlashCommand("x", "d", _ => { }) { Choices = _ => throw new InvalidOperationException() };
    Assert.Null(SlashMatcher.CompleteArgs(broken, "a"));
  }

  [Fact]
  public void Rows_LabelCommandsWithHintsAndValuesPlain()
  {
    var hinted = new SlashCommand("plan", "Turn it on or off", _ => { }) { ArgumentHint = "[on|off]" };
    Assert.Equal("/plan [on|off]", SlashRow.For(hinted).Label);
    var row = SlashRow.For(hinted, new SlashChoice("on", "Plan first"));
    Assert.Equal("on", row.Label);
    Assert.Equal("Plan first", row.Description);
    Assert.NotEqual(SlashRow.For(hinted).Key, row.Key);
  }
}

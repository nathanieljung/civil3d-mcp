using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class SlashArgsTests
{
  [Theory]
  [InlineData("200k", 200_000)]
  [InlineData("1m", 1_000_000)]
  [InlineData("1.5M", 1_500_000)]
  [InlineData("150000", 150_000)]
  [InlineData("150,000", 150_000)]
  public void TryParseTokens_Reads(string text, int expected)
  {
    Assert.True(SlashArgs.TryParseTokens(text, out var tokens));
    Assert.Equal(expected, tokens);
  }

  [Theory]
  [InlineData("")]
  [InlineData("k")]
  [InlineData("abc")]
  [InlineData("0")]
  [InlineData("-5k")]
  [InlineData("99999999999")]
  public void TryParseTokens_Rejects(string text) => Assert.False(SlashArgs.TryParseTokens(text, out _));

  private static readonly string[] Names = { "QC the alignments", "List corridors", "List profiles per alignment", "Summarize surfaces" };

  [Fact]
  public void PickByText_ExactBeatsPrefixBeatsContains()
  {
    Assert.Equal("List corridors", SlashArgs.PickByText(Names, "list corridors", n => n));
    Assert.Equal("Summarize surfaces", SlashArgs.PickByText(Names, "summ", n => n));
    Assert.Equal("QC the alignments", SlashArgs.PickByText(Names, "the align", n => n));
  }

  [Fact]
  public void PickByText_AmbiguousOrMissing_IsNull()
  {
    Assert.Null(SlashArgs.PickByText(Names, "list", n => n));      // two start with it
    Assert.Null(SlashArgs.PickByText(Names, "zzz", n => n));
    Assert.Null(SlashArgs.PickByText(Names, "  ", n => n));
  }

  [Theory]
  [InlineData("QC the alignments", "qc-the-alignments")]
  [InlineData("  List  corridors! ", "list-corridors")]
  [InlineData("Find objects on layer 0", "find-objects-on-layer-0")]
  [InlineData("!!!", "")]
  public void Slug_MakesACommandName(string title, string expected) => Assert.Equal(expected, SlashArgs.Slug(title));
}

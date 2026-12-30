using System.Text.Json.Nodes;
using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class AskQuestionsTypedTests
{
  [Fact]
  public void ParseTyped_ReadsKindsUnitsLimitsAndObjectType()
  {
    var qs = AskQuestions.ParseTyped(JsonNode.Parse("""
      {"questions":[
        {"question":"Pond depth?","type":"number","unit":"ft","min":0,"max":20},
        {"question":"Which range?","type":"station_range"},
        {"question":"Which alignment?","type":"pick","objectType":"alignment"},
        {"question":"Notes?","type":"text"},
        {"question":"Side?","type":"choice","options":["Left",{"label":"Right","description":"east"}],"multiSelect":true},
        {"question":"Empty choice?","type":"choice"},
        {"question":"Odd pick?","type":"pick","objectType":"Spaceship"}
      ]}
      """)!.AsObject());
    Assert.Equal(new[] { AskKind.Number, AskKind.StationRange, AskKind.Pick, AskKind.Text, AskKind.Choice, AskKind.Text, AskKind.Pick }, qs.Select(q => q.Kind));
    Assert.Equal("ft", qs[0].Unit);
    Assert.Equal(0, qs[0].Min);
    Assert.Equal(20, qs[0].Max);
    Assert.Equal("Alignment", qs[2].ObjectType);                       // matched case-insensitively
    Assert.Equal(new[] { "Left", "Right" }, qs[4].Options.Select(o => o.Label));
    Assert.True(qs[4].MultiSelect);
    Assert.Equal("", qs[6].ObjectType);                                // unknown kind: pick anything
  }

  [Theory]
  [InlineData("12.5", "12.5 ft")]
  [InlineData("12.5 ft", "12.5 ft")]
  [InlineData(" 1,250 ", "1250 ft")]
  public void CheckNumber_Accepts(string typed, string answer)
  {
    var q = new AskQuestion("Depth?", "", Array.Empty<AskOption>(), false, AskKind.Number, "ft", 0, 2000);
    var (value, problem) = AskQuestions.CheckNumber(typed, q);
    Assert.Null(problem);
    Assert.Equal(answer, AskQuestions.NumberAnswer(value!.Value, q));
  }

  [Theory]
  [InlineData("deep", "Enter a number (in ft).")]
  [InlineData("-1", "At least 0 ft.")]
  [InlineData("25", "At most 20 ft.")]
  public void CheckNumber_Refuses(string typed, string problem)
  {
    var q = new AskQuestion("Depth?", "", Array.Empty<AskOption>(), false, AskKind.Number, "ft", 0, 20);
    Assert.Equal((null, problem), AskQuestions.CheckNumber(typed, q));
  }

  [Theory]
  [InlineData("12+34.56", 1234.56)]
  [InlineData("12+00", 1200)]
  [InlineData("0+05", 5)]
  [InlineData("1234.5", 1234.5)]
  [InlineData("1,234.5", 1234.5)]
  [InlineData("-1+50", -150)]
  public void TryParseStation_Reads(string typed, double station)
  {
    Assert.True(AskQuestions.TryParseStation(typed, out var s));
    Assert.Equal(station, s, 6);
  }

  [Theory]
  [InlineData("12+345")]
  [InlineData("abc")]
  [InlineData("")]
  public void TryParseStation_Refuses(string typed) => Assert.False(AskQuestions.TryParseStation(typed, out _));

  [Theory]
  [InlineData(1234.5, "12+34.50")]
  [InlineData(0, "0+00.00")]
  [InlineData(99.999, "1+00.00")]
  [InlineData(-150, "-1+50.00")]
  public void FormatStation(double station, string text) => Assert.Equal(text, AskQuestions.FormatStation(station));

  [Fact]
  public void CheckStationRange()
  {
    Assert.Equal(("10+00.00 to 25+00.00", (string?)null), AskQuestions.CheckStationRange("10+00", "2500"));
    Assert.Equal("The end station must be after the start station.", AskQuestions.CheckStationRange("25+00", "10+00").Problem);
    Assert.StartsWith("Enter the start station", AskQuestions.CheckStationRange("x", "10+00").Problem);
  }

  [Fact]
  public void TypedResult_ReadsLikeAskUserQuestion_PlusJson_AndSummarizes()
  {
    var qs = new List<AskQuestion>
    {
      new("Pond depth?", "", Array.Empty<AskOption>(), false, AskKind.Number, "ft"),
      new("Which range?", "", Array.Empty<AskOption>(), false, AskKind.StationRange),
    };
    var text = AskQuestions.TypedResult(qs, new Dictionary<string, string>
    {
      ["Pond depth?"] = "4 ft",
      ["Which range?"] = "10+00.00 to 25+00.00 on alignment \"Main\"",
    });
    Assert.StartsWith("Your questions have been answered: \"Pond depth?\"=\"4 ft\"", text);
    Assert.Contains("Answers as JSON: {\"Pond depth?\":\"4 ft\",", text);
    Assert.Equal("\"Pond depth?\" → \"4 ft\", \"Which range?\" → \"10+00.00 to 25+00.00 on alignment \"Main\"\"", AskQuestions.Summary(text));
  }
}

using System.Text.Json.Nodes;
using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class AskQuestionsTests
{
  private static JsonObject Input() => JsonNode.Parse("""
    {"questions":[
      {"question":"Which surface should the volume use?","header":"Surface","multiSelect":false,
       "options":[{"label":"EG","description":"Existing ground"},{"label":"FG","description":"Finished grade"}]},
      {"question":"Which layers?","header":"Layers","multiSelect":true,
       "options":[{"label":"C-ROAD"},{"label":"C-TOPO"},{"label":""}]},
      {"question":"  ","options":[]}
    ]}
    """)!.AsObject();

  [Fact]
  public void Parse_ReadsQuestionsOptionsAndMultiSelect_SkippingEmptyOnes()
  {
    var qs = AskQuestions.Parse(Input());
    Assert.Equal(2, qs.Count);
    Assert.Equal("Which surface should the volume use?", qs[0].Text);
    Assert.Equal("Surface", qs[0].Header);
    Assert.False(qs[0].MultiSelect);
    Assert.Equal(new[] { "EG", "FG" }, qs[0].Options.Select(o => o.Label));
    Assert.Equal("Finished grade", qs[0].Options[1].Description);
    Assert.True(qs[1].MultiSelect);
    Assert.Equal(new[] { "C-ROAD", "C-TOPO" }, qs[1].Options.Select(o => o.Label));   // the empty label is dropped
  }

  [Fact]
  public void Parse_NothingUsable_IsEmpty()
  {
    Assert.Empty(AskQuestions.Parse(null));
    Assert.Empty(AskQuestions.Parse(new JsonObject { ["questions"] = "not a list" }));
  }

  [Fact]
  public void Answered_AddsAnswersKeyedByQuestionText_AndKeepsTheQuestions()
  {
    var input = Input();
    var result = AskQuestions.Answered(input, new Dictionary<string, string>
    {
      ["Which surface should the volume use?"] = "FG",
      ["Which layers?"] = AskQuestions.Join(new[] { "C-ROAD", "C-TOPO" }),
    });
    Assert.Equal("FG", result["answers"]!["Which surface should the volume use?"]!.ToString());
    Assert.Equal("C-ROAD, C-TOPO", result["answers"]!["Which layers?"]!.ToString());
    Assert.Equal(3, result["questions"]!.AsArray().Count);
    Assert.Null(input["answers"]);   // the original is untouched
  }

  [Fact]
  public void Summary_KeepsTheAnswerPairs()
  {
    Assert.Equal("\"Which surface?\" → \"FG\", \"Which layers?\" → \"C-ROAD, C-TOPO\"",
      AskQuestions.Summary("Your questions have been answered: \"Which surface?\"=\"FG\", \"Which layers?\"=\"C-ROAD, C-TOPO\". You can now continue with the user's answers in mind."));
    Assert.Equal("Something else", AskQuestions.Summary("Something else\nmore"));
  }
}

using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

/// <summary>ApprovalPolicy is static: every test starts from the defaults, and xUnit runs one class's tests in order.</summary>
public class ApprovalPolicyTests : IDisposable
{
  private const string Execute = "mcp__civil3d__civil3d_execute";
  private const string Query = "mcp__civil3d__civil3d_query";
  private const string Safe = "var t = tr.GetObject(id, OpenMode.ForWrite) as Entity; t.ColorIndex = 1;";
  private const string Erase = "var e = tr.GetObject(id, OpenMode.ForWrite); e.Erase();";

  public ApprovalPolicyTests() => Reset();
  public void Dispose() => Reset();

  private static void Reset()
  {
    ApprovalPolicy.Configure(ApprovalMode.Standard, ConnectorApproval.Always, askForRisky: true);
    ApprovalPolicy.EndConversation();
    ApprovalPolicy.BeginTurn(planApproved: false);
  }

  private static bool Asks(string tool, string? code = Safe) => ApprovalPolicy.Decide(tool, code).Ask;

  [Fact]
  public void Standard_ChangesAsk()
  {
    Assert.True(Asks(Execute));
    Assert.True(ApprovalPolicy.Decide(Execute, Safe).CanWiden);
    Assert.False(ApprovalPolicy.Lowered);
  }

  [Fact]
  public void Off_ChangesRun_ButRiskyScriptsAsk()
  {
    ApprovalPolicy.Configure(ApprovalMode.Off, ConnectorApproval.Always, askForRisky: true);
    Assert.False(Asks(Execute));
    var risky = ApprovalPolicy.Decide(Execute, Erase);
    Assert.True(risky.Ask);
    Assert.Equal("this script deletes objects", risky.Reason);
    Assert.True(ApprovalPolicy.Lowered);
  }

  [Fact]
  public void Off_WithoutRiskCheck_RunsEverything()
  {
    ApprovalPolicy.Configure(ApprovalMode.Off, ConnectorApproval.Always, askForRisky: false);
    Assert.False(Asks(Execute, Erase));
  }

  [Fact]
  public void TrustPlans_OnlyTheApprovedTurnRuns()
  {
    ApprovalPolicy.Configure(ApprovalMode.TrustPlans, ConnectorApproval.Always, askForRisky: true);
    Assert.True(Asks(Execute));
    ApprovalPolicy.BeginTurn(planApproved: true);
    Assert.False(Asks(Execute));
    ApprovalPolicy.BeginTurn(planApproved: false);
    Assert.True(Asks(Execute));
  }

  [Fact]
  public void Strict_ReadsAsk_UntilTheRestIsApproved()
  {
    ApprovalPolicy.Configure(ApprovalMode.Strict, ConnectorApproval.Always, askForRisky: true);
    Assert.True(Asks(Query));
    ApprovalPolicy.Grant(ApprovalScope.RestOfMessage);
    Assert.False(Asks(Query));
  }

  [Fact]
  public void RestOfMessage_EndsWithTheTurn()
  {
    ApprovalPolicy.Grant(ApprovalScope.RestOfMessage);
    Assert.False(Asks(Execute));
    Assert.True(Asks(Execute, Erase));
    ApprovalPolicy.BeginTurn(planApproved: false);
    Assert.True(Asks(Execute));
  }

  [Fact]
  public void RestOfConversation_LastsUntilNewConversationOrRevoke()
  {
    ApprovalPolicy.Grant(ApprovalScope.RestOfConversation);
    ApprovalPolicy.BeginTurn(planApproved: false);
    Assert.False(Asks(Execute));
    Assert.True(ApprovalPolicy.Lowered);
    ApprovalPolicy.EndConversation();
    Assert.True(Asks(Execute));

    ApprovalPolicy.Grant(ApprovalScope.RestOfConversation);
    ApprovalPolicy.Revoke();
    Assert.True(Asks(Execute));
  }

  [Fact]
  public void Connectors_AskByDefault_AndApprovalsDontCoverThem()
  {
    const string search = "mcp__claude_ai_Microsoft_365__outlook_email_search";
    ApprovalPolicy.Grant(ApprovalScope.RestOfConversation);
    var decision = ApprovalPolicy.Decide(search, null);
    Assert.True(decision.Ask);
    Assert.False(decision.CanWiden);
  }

  [Fact]
  public void Connectors_ChangesOnly_LetsReadsRun()
  {
    ApprovalPolicy.Configure(ApprovalMode.Standard, ConnectorApproval.ChangesOnly, askForRisky: true);
    Assert.False(Asks("mcp__claude_ai_Microsoft_365__outlook_email_search", null));
    Assert.True(Asks("mcp__claude_ai_Microsoft_365__outlook_send_mail", null));
    Assert.True(ApprovalPolicy.Lowered);
  }

  [Fact]
  public void OtherTools_AlwaysAsk()
  {
    ApprovalPolicy.Configure(ApprovalMode.Off, ConnectorApproval.ChangesOnly, askForRisky: false);
    Assert.True(Asks("Skill(pdf)", null));
  }

  [Theory]
  [InlineData("mcp__claude_ai_Microsoft_365__outlook_email_search", true)]
  [InlineData("mcp__claude_ai_Microsoft_365__sharepoint_folder_search", true)]
  [InlineData("mcp__claude_ai_Meetings__get_meeting_transcript", true)]
  [InlineData("mcp__onenote__list_notebooks", true)]
  [InlineData("mcp__bluebeam__bb_document_info", true)]
  [InlineData("mcp__claude_ai_Microsoft_365__outlook_send_mail", false)]
  [InlineData("mcp__claude_ai_Microsoft_365__outlook_create_reply_draft", false)]
  [InlineData("mcp__claude_ai_Microsoft_365__sharepoint_delete_item", false)]
  [InlineData("mcp__claude_ai_Microsoft_365__outlook_batch_modify_labels", false)]
  [InlineData("mcp__onenote__append_to_page", false)]
  [InlineData("mcp__x__getAndDeleteThing", false)]
  [InlineData("mcp__x__frobnicate", false)]
  public void IsReadOnlyTool_JudgesByName(string tool, bool readOnly) =>
    Assert.Equal(readOnly, ApprovalPolicy.IsReadOnlyTool(tool));

  [Theory]
  [InlineData("ent.Erase();", "deletes objects")]
  [InlineData("db.Purge(ids);", "purges objects from the drawing")]
  [InlineData("doc.Database.SaveAs(path, DwgVersion.Current);", "saves, closes or opens drawings")]
  [InlineData("doc.SendStringToExecute(\"REGEN \", true, false, false);", "runs AutoCAD commands")]
  [InlineData("Application.SetSystemVariable(\"OSMODE\", 0);", "changes system variables")]
  [InlineData("foreach (ObjectId id in ms) { var e = tr.GetObject(id, OpenMode.ForWrite); }", "changes many objects in a loop")]
  [InlineData("var e = tr.GetObject(id, OpenMode.ForWrite); e.Layer = \"C-ROAD\";", null)]
  [InlineData("foreach (ObjectId id in ms) { names.Add(tr.GetObject(id, OpenMode.ForRead).Handle); }", null)]
  [InlineData(null, null)]
  public void RiskOf_FindsRiskyScripts(string? code, string? risk) =>
    Assert.Equal(risk, ApprovalPolicy.RiskOf(code));

  [Theory]
  [InlineData("var items = sv.Bands.GetBottomBandItems(); items.RemoveAll(); items.Add(BandType.SectionData, \"x\");")]
  [InlineData("item.Profile1Id = pid;")]
  [InlineData("pv.Bands.SetBottomBandItems(items);")]
  public void BandEdits_AreRisky(string code)
  {
    Assert.Contains("bands", ApprovalPolicy.RiskOf(code));
  }

  [Fact]
  public void BandReads_AreNotRisky()
  {
    Assert.Null(ApprovalPolicy.RiskOf("var items = sv.Bands.GetBottomBandItems(); return items.Count; if (item.Section1Id == sid) {}"));
  }

  // ---- file writes (Write, Edit) ----

  private const string Replaces = "write replaces an existing file";

  [Fact]
  public void FileWrites_AskInStandardAndStrict_CanWiden()
  {
    Assert.True(ApprovalPolicy.DecideWrite(null).Ask);
    Assert.True(ApprovalPolicy.DecideWrite(null).CanWiden);
    ApprovalPolicy.Configure(ApprovalMode.Strict, ConnectorApproval.Always, askForRisky: true);
    Assert.True(ApprovalPolicy.DecideWrite(null).Ask);
  }

  [Fact]
  public void FileWrites_Off_Run_ButReplacingAFileAsks()
  {
    ApprovalPolicy.Configure(ApprovalMode.Off, ConnectorApproval.Always, askForRisky: true);
    Assert.False(ApprovalPolicy.DecideWrite(null).Ask);
    var replace = ApprovalPolicy.DecideWrite(Replaces);
    Assert.True(replace.Ask);
    Assert.Equal("this write replaces an existing file", replace.Reason);
    ApprovalPolicy.Configure(ApprovalMode.Off, ConnectorApproval.Always, askForRisky: false);
    Assert.False(ApprovalPolicy.DecideWrite(Replaces).Ask);
  }

  [Fact]
  public void FileWrites_FollowAnApprovedPlanAndApproveTheRest()
  {
    ApprovalPolicy.Configure(ApprovalMode.TrustPlans, ConnectorApproval.Always, askForRisky: true);
    Assert.True(ApprovalPolicy.DecideWrite(null).Ask);
    ApprovalPolicy.BeginTurn(planApproved: true);
    Assert.False(ApprovalPolicy.DecideWrite(null).Ask);

    ApprovalPolicy.Configure(ApprovalMode.Standard, ConnectorApproval.Always, askForRisky: true);
    ApprovalPolicy.BeginTurn(planApproved: false);
    ApprovalPolicy.Grant(ApprovalScope.RestOfMessage);
    Assert.False(ApprovalPolicy.DecideWrite(null).Ask);
  }
}

using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class ConnectorCatalogTests
{
  // Shape of real `claude mcp list` output (Claude Code 2.1)
  private const string McpListOutput = """
    Checking MCP server health…

    claude.ai Microsoft 365: https://microsoft365.mcp.claude.com/mcp - ✔ Connected
    claude.ai Ask Vantagepoint: https://askvantagepoint.example.net/mcp - ! Needs authentication
    claude.ai Box: https://mcp.box.com - ✘ Failed to connect
    civil3d: node C:\repo\civil3d-mcp\build\index.js - ✔ Connected
    onenote: C:\venv\Scripts\python.exe C:\repo\onenote\server.py - ✔ Connected
    bluebeam: C:\venv\python.exe C:\repo\Bluebeam-MCP-\server.py - ⏸ Pending approval
    """;

  [Fact]
  public void Parse_ReadsEveryServerLine_AndSkipsTheHeader()
  {
    var list = ConnectorCatalog.Parse(McpListOutput);
    Assert.Equal(5, list.Count);
  }

  [Fact]
  public void Parse_LeavesOutThePalettesOwnCivil3dServer()
  {
    var list = ConnectorCatalog.Parse(McpListOutput);
    Assert.DoesNotContain(list, c => c.Name == "civil3d");
  }

  [Fact]
  public void Parse_MapsStatusText()
  {
    var byName = ConnectorCatalog.Parse(McpListOutput).ToDictionary(c => c.Name);
    Assert.Equal("connected", byName["claude.ai Microsoft 365"].Status);
    Assert.Equal("needs-auth", byName["claude.ai Ask Vantagepoint"].Status);
    Assert.Equal("failed", byName["claude.ai Box"].Status);
    Assert.Equal("pending", byName["bluebeam"].Status);
  }

  [Fact]
  public void Parse_KeepsWindowsPathsWithColonsInTheTarget()
  {
    var onenote = ConnectorCatalog.Parse(McpListOutput).Single(c => c.Name == "onenote");
    Assert.Equal(@"C:\venv\Scripts\python.exe C:\repo\onenote\server.py", onenote.Target);
    Assert.False(onenote.IsRemote);
  }

  [Fact]
  public void Parse_ListsClaudeAiConnectorsFirst_ThenLocalServers_Alphabetically()
  {
    var names = ConnectorCatalog.Parse(McpListOutput).Select(c => c.Name).ToList();
    Assert.Equal(new[]
    {
      "claude.ai Ask Vantagepoint", "claude.ai Box", "claude.ai Microsoft 365",
      "bluebeam", "onenote",
    }, names);
  }

  [Fact]
  public void Parse_HandlesCrlfOutput()
  {
    var list = ConnectorCatalog.Parse(McpListOutput.Replace("\n", "\r\n"));
    Assert.Equal(5, list.Count);
    Assert.Equal("https://mcp.box.com", list.Single(c => c.Name == "claude.ai Box").Target);
  }

  [Fact]
  public void Parse_ReturnsEmpty_ForOutputWithNoServers()
  {
    Assert.Empty(ConnectorCatalog.Parse("No MCP servers configured. Use `claude mcp add` to add a server.\n"));
    Assert.Empty(ConnectorCatalog.Parse(""));
  }

  [Fact]
  public void ConnectorInfo_DisplayName_DropsTheClaudeAiPrefix()
  {
    Assert.Equal("Microsoft 365", new ConnectorInfo("claude.ai Microsoft 365", "https://x/mcp", "connected").DisplayName);
    Assert.Equal("bluebeam", new ConnectorInfo("bluebeam", "python server.py", "connected").DisplayName);
  }

  [Theory]
  [InlineData("https://mcp.box.com", true)]
  [InlineData("HTTP://localhost:3000/mcp", true)]
  [InlineData("node C:\\server\\index.js", false)]
  public void ConnectorInfo_IsRemote_OnlyForUrls(string target, bool remote)
  {
    Assert.Equal(remote, new ConnectorInfo("x", target, "connected").IsRemote);
  }

  [Fact]
  public void BuildAllowlistSettings_AlwaysAllowsCivil3d_AndMatchesConnectorsByUrlOrName()
  {
    var settings = ConnectorCatalog.BuildAllowlistSettings(new[]
    {
      new ConnectorInfo("claude.ai Microsoft 365", "https://microsoft365.mcp.claude.com/mcp", "connected"),
      new ConnectorInfo("bluebeam", @"C:\venv\python.exe server.py", "connected"),
    });

    Assert.Equal(
      """{"allowedMcpServers":[{"serverName":"civil3d"},{"serverUrl":"https://microsoft365.mcp.claude.com/mcp"},{"serverName":"bluebeam"}]}""",
      settings.ToJsonString());
  }

  [Fact]
  public void BuildAllowlistSettings_WithNoConnectors_AllowsOnlyCivil3d()
  {
    Assert.Equal(
      """{"allowedMcpServers":[{"serverName":"civil3d"}]}""",
      ConnectorCatalog.BuildAllowlistSettings(Array.Empty<ConnectorInfo>()).ToJsonString());
  }
}

public class ToolNamesTests
{
  [Theory]
  [InlineData("mcp__civil3d__civil3d_execute", "civil3d_execute")]
  [InlineData("mcp__claude_ai_Microsoft_365__outlook_send_mail", "Microsoft 365: outlook_send_mail")]
  [InlineData("mcp__bluebeam__bb_list_markups", "bluebeam: bb_list_markups")]
  [InlineData("Read", "Read")]
  [InlineData("mcp__incomplete", "mcp__incomplete")]
  public void Short_GivesReadableToolNames(string toolName, string expected)
  {
    Assert.Equal(expected, ToolNames.Short(toolName));
  }

  [Fact]
  public void CountTools_CountsEachLoadedConnectorsToolsByPrefix()
  {
    var connectors = new[]
    {
      new ConnectorInfo("claude.ai Microsoft 365", "https://m365.example/mcp", "connected"),
      new ConnectorInfo("onenote", "C:\\onenote\\server.py", "connected"),
      new ConnectorInfo("claude.ai Box", "https://box.example", "connected"),
    };
    var tools = new[]
    {
      "mcp__civil3d__civil3d_query",
      "mcp__claude_ai_Microsoft_365__outlook_email_search",
      "mcp__claude_ai_Microsoft_365__outlook_send_mail",
      "mcp__onenote__read_page",
      "Skill",
    };
    var counts = ConnectorCatalog.CountTools(tools, connectors);
    Assert.Equal(2, counts["claude.ai Microsoft 365"]);
    Assert.Equal(1, counts["onenote"]);
    Assert.False(counts.ContainsKey("claude.ai Box"));   // not loaded: no count, not zero
  }

  [Theory]
  [InlineData(null, "")]
  [InlineData(0, "")]
  [InlineData(9, "≈2.7k tokens")]
  [InlineData(60, "≈18k tokens")]
  public void CostText_EstimatesFromTheToolCount(int? tools, string expected)
  {
    Assert.Equal(expected, ConnectorInfo.CostText(tools));
  }
}

using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class ScriptAliasesTests
{
  [Fact]
  public void AddsBothAliases_ThenResetsLineNumbers()
  {
    var code = ScriptAliases.Apply("var e = (Entity)obj;\nreturn e.Layer;");
    var lines = code.Split('\n');
    Assert.Equal("using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;", lines[0]);
    Assert.Equal("using DBObject = Autodesk.AutoCAD.DatabaseServices.DBObject;", lines[1]);
    Assert.Equal("using Subassembly = Autodesk.Civil.DatabaseServices.Subassembly;", lines[2]);
    Assert.Equal("#line 1", lines[3]);
    Assert.Equal("var e = (Entity)obj;", lines[4]);
  }

  [Fact]
  public void KeepsAnAliasTheScriptDeclares()
  {
    var code = ScriptAliases.Apply("using Entity = Autodesk.Civil.DatabaseServices.Entity;\nreturn 1;");
    Assert.DoesNotContain("using Entity = Autodesk.AutoCAD", code);
    Assert.Contains("using DBObject = Autodesk.AutoCAD.DatabaseServices.DBObject;", code);
  }

  [Fact]
  public void ReferenceDirectivesStayFirst()
  {
    var code = ScriptAliases.Apply("#r \"System.Xml\"\nreturn 1;");
    var lines = code.Split('\n');
    Assert.Equal("#r \"System.Xml\"", lines[0]);
    Assert.StartsWith("using Entity", lines[1]);
    Assert.Equal("#line 2", lines[4]);
    Assert.Equal("return 1;", lines[5]);
  }

  [Fact]
  public void NothingToAdd_ReturnsTheCodeUnchanged()
  {
    const string code = "using Entity = A.B;\nusing DBObject = A.C;\nusing Subassembly = A.D;\nreturn 1;";
    Assert.Equal(code, ScriptAliases.Apply(code));
  }
}

using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class ScriptCrashMarkerTests : IDisposable
{
  private readonly string _dir = Directory.CreateTempSubdirectory("c3dcrash").FullName;

  public void Dispose()
  {
    try { Directory.Delete(_dir, recursive: true); } catch { }
  }

  [Fact]
  public void AScriptThatReturned_LeavesNothing()
  {
    ScriptCrashMarker.Begin(_dir, "List surfaces", true, "return 1;");
    ScriptCrashMarker.End(_dir);
    Assert.Null(ScriptCrashMarker.Recover(_dir));
  }

  [Fact]
  public void AMarkerLeftBehind_IsSavedForReview()
  {
    ScriptCrashMarker.Begin(_dir, "Edit section bands", false, "bands.RemoveAll();");
    // Civil 3D crashed here: End never ran
    var crash = ScriptCrashMarker.Recover(_dir);
    Assert.NotNull(crash);
    Assert.Equal("Edit section bands", crash!.Title);
    Assert.False(crash.ReadOnly);
    Assert.Contains("bands.RemoveAll();", File.ReadAllText(crash.SavedTo));
    Assert.StartsWith(Path.Combine(_dir, ScriptCrashMarker.CrashFolder), crash.SavedTo);
    Assert.False(File.Exists(Path.Combine(_dir, ScriptCrashMarker.MarkerFile)));
    // Reported once
    Assert.Null(ScriptCrashMarker.Recover(_dir));
  }

  [Fact]
  public void ADamagedMarker_StillCountsAsACrash()
  {
    File.WriteAllText(Path.Combine(_dir, ScriptCrashMarker.MarkerFile), "{\"title\": \"Half");
    Assert.Equal("a script", ScriptCrashMarker.Recover(_dir)!.Title);
  }
}

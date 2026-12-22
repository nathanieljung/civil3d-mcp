using Civil3DMcpPlugin.SheetSetModel;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class SheetNumberingTests
{
  private static readonly SheetRow[] Set =
  {
    new("g1", "", "1", "Cover"),
    new("g2", "G - General", "5", "Notes"),
    new("g3", "C - Civil", "9", "Site Plan"),
    new("g4", "C - Civil/Details", "7", "Details"),
    new("g5", "C - Civil", "8", "Grading", DoNotPlot: true),
  };

  private static string[] Numbers(RenumberPlan p) => p.Sheets.Select(s => s.NewNumber).ToArray();

  [Fact]
  public void Sequential_ThroughTheWholeSet_InSetOrder()
  {
    var plan = SheetNumbering.Plan(Set, new RenumberRule());
    Assert.Equal(new[] { "1", "2", "3", "4", "5" }, Numbers(plan));
    Assert.Equal(4, plan.Changed); // the cover sheet was already 1
    Assert.Empty(plan.Warnings);
  }

  [Fact]
  public void StartStepAndPadding()
  {
    var plan = SheetNumbering.Plan(Set, new RenumberRule { Number = "{n:000}", Start = 10, Step = 10 });
    Assert.Equal(new[] { "010", "020", "030", "040", "050" }, Numbers(plan));
  }

  [Fact]
  public void RestartPerSubset_KeepsCountingAcrossANestedSubset()
  {
    var plan = SheetNumbering.Plan(Set, new RenumberRule { Number = "{code}{n:00}", RestartPerSubset = true });
    // g5 is the second sheet of "C - Civil", although "Details" sits between them
    Assert.Equal(new[] { "01", "G01", "C01", "Details01", "C02" }, Numbers(plan));
  }

  [Fact]
  public void SubsetFilter_ByNameOrPath_IncludesNestedSubsets()
  {
    Assert.Equal(new[] { "g3", "g4", "g5" }, SheetNumbering.Plan(Set, new RenumberRule { Subsets = new[] { "c - civil" } }).Sheets.Select(s => s.Id));
    Assert.Equal(new[] { "g4" }, SheetNumbering.Plan(Set, new RenumberRule { Subsets = new[] { "C - Civil/Details" } }).Sheets.Select(s => s.Id));
    Assert.Equal(new[] { "g4" }, SheetNumbering.Plan(Set, new RenumberRule { Subsets = new[] { "Details" } }).Sheets.Select(s => s.Id));
  }

  [Fact]
  public void SkipDoNotPlot_LeavesThoseSheetsOutOfTheSequence()
  {
    var plan = SheetNumbering.Plan(Set, new RenumberRule { SkipDoNotPlot = true });
    Assert.DoesNotContain(plan.Sheets, s => s.Id == "g5");
    Assert.Equal(new[] { "1", "2", "3", "4" }, Numbers(plan));
  }

  [Fact]
  public void Titles_FromAPattern_NumbersKept()
  {
    var plan = SheetNumbering.Plan(Set, new RenumberRule { Number = null, Title = "{code}-{n} {title}", Subsets = new[] { "G - General" } });
    var g2 = Assert.Single(plan.Sheets);
    Assert.Equal("5", g2.NewNumber);
    Assert.Equal("G-1 Notes", g2.NewTitle);
  }

  [Fact]
  public void LiteralBraces()
  {
    var plan = SheetNumbering.Plan(Set, new RenumberRule { Number = "{{{n}}}", Subsets = new[] { "Details" } });
    Assert.Equal("{1}", Assert.Single(plan.Sheets).NewNumber);
  }

  [Fact]
  public void DuplicateNumbers_WithSheetsOutsideTheRule_Warn()
  {
    // Renumber only Civil from 1: sheet g1 outside the rule is already "1"
    var plan = SheetNumbering.Plan(Set, new RenumberRule { Subsets = new[] { "C - Civil" } });
    Assert.Contains(plan.Warnings, w => w.Contains("\"1\" would be on 2 sheets"));
  }

  [Fact]
  public void DuplicateTheSetAlreadyHas_SaysSo()
  {
    var set = Set.Append(new SheetRow("g6", "", "5", "Notes")).ToArray(); // a copy of g2
    var dup = Assert.Single(SheetNumbering.Duplicates(set));
    Assert.Equal(new[] { "g2", "g6" }, dup.Ids);
    Assert.True(dup.SameTitle);

    // A title-only rule leaves the numbers alone: the duplicate isn't the rule's doing
    var plan = SheetNumbering.Plan(set, new RenumberRule { Number = null, Title = "{title}!" });
    Assert.Contains(plan.Warnings, w => w.Contains("\"5\" is already on 2 sheets"));
    Assert.DoesNotContain(plan.Warnings, w => w.Contains("would be on"));
  }

  private static readonly SheetRow[] WithLayouts = Set.Select((s, i) => s with { Layout = $"L{i + 1}" }).ToArray();

  [Fact]
  public void SheetEdits_FindById_Layout_OrNumber_InSetOrder()
  {
    var plan = SheetNumbering.PlanEdits(WithLayouts, new[]
    {
      new SheetEdit("8", Title: "Grading Plan"),       // by number
      new SheetEdit("g3", Number: "C1"),              // by id
      new SheetEdit("l4", Number: "C2", Title: "Det"), // by layout, case ignored
    });
    Assert.Equal(new[] { "g3", "g4", "g5" }, plan.Sheets.Select(s => s.Id));
    Assert.Equal(new[] { "C1", "C2", "8" }, Numbers(plan));
    Assert.Equal(new[] { "Site Plan", "Det", "Grading Plan" }, plan.Sheets.Select(s => s.NewTitle));
    Assert.Equal(3, plan.Changed);
  }

  [Fact]
  public void SheetEdits_Problems_Throw()
  {
    var dup = WithLayouts.Append(new SheetRow("g6", "", "9", "Copy", Layout: "L9")).ToArray();
    Assert.Contains("matches 2 sheets by number", Assert.Throws<ArgumentException>(() => SheetNumbering.PlanEdits(dup, new[] { new SheetEdit("9", Title: "x") })).Message);
    Assert.Contains("No sheet", Assert.Throws<ArgumentException>(() => SheetNumbering.PlanEdits(WithLayouts, new[] { new SheetEdit("zzz", "1") })).Message);
    Assert.Contains("two edits", Assert.Throws<ArgumentException>(() => SheetNumbering.PlanEdits(WithLayouts, new[] { new SheetEdit("g3", "1"), new SheetEdit("L3", "2") })).Message);
    Assert.Contains("changes nothing", Assert.Throws<ArgumentException>(() => SheetNumbering.PlanEdits(WithLayouts, new[] { new SheetEdit("g3") })).Message);
  }

  [Fact]
  public void SheetEdits_WarnAboutDuplicatesTheyCause()
  {
    var plan = SheetNumbering.PlanEdits(WithLayouts, new[] { new SheetEdit("g3", Number: "1") });
    Assert.Contains(plan.Warnings, w => w.Contains("\"1\" would be on 2 sheets"));
  }

  [Theory]
  [InlineData("C1.04", 1, "C1.05")]
  [InlineData("145", 1, "146")]
  [InlineData("09", 1, "10")]
  [InlineData("C-099", 1, "C-100")]
  [InlineData("C1.05", -1, "C1.04")]
  [InlineData("Notes", 1, null)]
  [InlineData("0", -1, null)]
  public void Shift_TheLastWholeNumber_KeepingPadding(string value, int by, string? expected) =>
    Assert.Equal(expected, SheetNumbering.Shift(value, by));

  [Fact]
  public void InsertingASheet_FromSheetAndShiftTokens()
  {
    var set = new[]
    {
      new SheetRow("a", "C1", "10", "C1.03"),
      new SheetRow("new", "C1", "", "New sheet"),
      new SheetRow("b", "C1", "11", "C1.04"),
      new SheetRow("c", "C2", "12", "C2.01"),
    };
    // Make room: every sheet from "b" on gets number + 1; titles shift only inside C1
    var numbers = SheetNumbering.Plan(set, new RenumberRule { Number = "{number+1}", FromSheet = "b" });
    Assert.Equal(new[] { "11 -> 12", "12 -> 13" }, numbers.Sheets.Select(s => $"{s.OldNumber} -> {s.NewNumber}"));
    var titles = SheetNumbering.Plan(set, new RenumberRule { Number = null, Title = "{title+1}", FromSheet = "b", Subsets = new[] { "C1" } });
    Assert.Equal("C1.05", Assert.Single(titles.Sheets).NewTitle);
  }

  [Fact]
  public void TitleShift_FlagsTitlesShapedUnlikeTheRest()
  {
    var set = new[]
    {
      new SheetRow("a", "C1", "11", "C1.04"),
      new SheetRow("b", "C1", "12", "C1.05"),
      new SheetRow("c", "C1", "13", "PLAN STA 10+00"),
      new SheetRow("d", "C1", "14", "C1.06"),
    };
    var plan = SheetNumbering.Plan(set, new RenumberRule { Number = null, Title = "{title+1}" });
    var w = Assert.Single(plan.Warnings, x => x.Contains("shaped differently"));
    Assert.Contains("\"PLAN STA 10+00\"", w);
    Assert.DoesNotContain("C1.0", w);
    // Plain sequences don't warn
    Assert.DoesNotContain(SheetNumbering.Plan(set.Take(2).ToArray(), new RenumberRule { Number = null, Title = "{title+1}" }).Warnings,
      x => x.Contains("shaped differently"));
    Assert.Equal(new[] { "STA 10+00" }, SheetNumbering.OddShapes(new[] { "STA 10+00" }));
  }

  [Fact]
  public void ExcludeSheets_AndSkipUnnumbered_TakeNoNumber()
  {
    var set = new[] { new SheetRow("a", "", "1", "Cover"), new SheetRow("n", "", "", "Notes"), new SheetRow("b", "", "3", "Plan"), new SheetRow("c", "", "4", "Detail") };
    var skip = SheetNumbering.Plan(set, new RenumberRule { SkipUnnumbered = true });
    Assert.Equal(new[] { "1", "2", "3" }, Numbers(skip));
    var exclude = SheetNumbering.Plan(set, new RenumberRule { SkipUnnumbered = true, ExcludeSheets = new[] { "3" } }); // by number
    Assert.Equal(new[] { "a", "c" }, exclude.Sheets.Select(s => s.Id));
    Assert.Equal(new[] { "1", "2" }, Numbers(exclude));
  }

  [Fact]
  public void ShiftWithNothingToShift_Warns()
  {
    var plan = SheetNumbering.Plan(Set, new RenumberRule { Number = null, Title = "{title+1}" });
    Assert.Contains(plan.Warnings, w => w.Contains("no whole number to shift"));
    Assert.Equal(0, plan.Changed);
  }

  [Theory]
  [InlineData("{x}", "unknown token")]
  [InlineData("{n+1}", "take a shift")]
  [InlineData("C-{n", "lone brace")]
  [InlineData("{title:00}", "only {n}")]
  public void BadPatterns_Throw(string pattern, string why)
  {
    var ex = Assert.Throws<ArgumentException>(() => SheetNumbering.Plan(Set, new RenumberRule { Number = pattern }));
    Assert.Contains(why, ex.Message);
  }

  [Fact]
  public void RuleThatChangesNothing_Throws()
  {
    Assert.Throws<ArgumentException>(() => SheetNumbering.Plan(Set, new RenumberRule { Number = null }));
    Assert.Throws<ArgumentException>(() => SheetNumbering.Plan(Set, new RenumberRule { Step = 0 }));
  }

  [Fact]
  public void Token_ChangesWhenTheSetOrTheRuleDoes()
  {
    var a = SheetNumbering.Plan(Set, new RenumberRule()).Token;
    Assert.Equal(a, SheetNumbering.Plan(Set, new RenumberRule()).Token);
    Assert.NotEqual(a, SheetNumbering.Plan(Set, new RenumberRule { Start = 2 }).Token);
    var edited = Set.Select(s => s.Id == "g3" ? s with { Number = "99" } : s).ToArray();
    Assert.NotEqual(a, SheetNumbering.Plan(edited, new RenumberRule()).Token);
  }

  [Fact]
  public void OutOfOrder_ComparesNumbersOfTheSameShapeOnly()
  {
    var rows = new[]
    {
      new SheetRow("g", "", "G-001", "Cover"),
      new SheetRow("c4", "", "C1.04", "A"),
      new SheetRow("c10", "", "C1.10", "B"),   // 10 > 4 as numbers, not as text
      new SheetRow("c9", "", "C1.09", "C"),    // goes down
      new SheetRow("blank", "", "", "D"),       // skipped
      new SheetRow("l1", "", "L1.01", "E"),     // another discipline: not compared with C
      new SheetRow("n9", "", "9", "F"),
      new SheetRow("n10", "", "10", "G"),
    };
    var pairs = SheetNumbering.OutOfOrder(rows);
    Assert.Equal(new[] { "c10>c9" }, pairs.Select(p => $"{p.Earlier.Id}>{p.Later.Id}"));
  }

  [Fact]
  public void Token_ChangesWhenASheetMovesButNoNumberDoes()
  {
    // Edits that don't touch the moved sheets: before, the token only hashed the changed sheets
    var edits = new[] { new SheetEdit("g1", Title: "Cover Sheet") };
    var a = SheetNumbering.PlanEdits(Set, edits).Token;
    var swapped = new[] { Set[0], Set[2], Set[1], Set[3], Set[4] };
    Assert.NotEqual(a, SheetNumbering.PlanEdits(swapped, edits).Token);
    var moved = Set.Select(s => s.Id == "g5" ? s with { Subset = "C - Civil/Details" } : s).ToArray();
    Assert.NotEqual(a, SheetNumbering.PlanEdits(moved, edits).Token);
  }

  [Fact]
  public void Table_ListsChangedSheetsOnly()
  {
    var table = SheetNumbering.Plan(Set, new RenumberRule()).Table;
    Assert.DoesNotContain("Cover", table);
    Assert.Contains("| C - Civil | 9 → 3 | Site Plan |", table);
  }

  [Fact]
  public void SheetDiff_ReportsEachKindOfChange()
  {
    var after = new[]
    {
      new SheetRow("g1", "", "1", "Cover"),                       // unchanged
      new SheetRow("g3", "C - Civil", "C1", "Site Plan"),         // renumbered
      new SheetRow("g4", "C - Civil", "7", "Details"),            // moved out of Details
      new SheetRow("g5", "C - Civil", "8", "Grading Plan", true), // retitled
      new SheetRow("g6", "", "10", "New"),                        // added
    };                                                             // g2 removed
    var lines = SheetDiff.Compare(Set, after);
    Assert.Equal(new[]
    {
      "g3 (C1): number \"9\" -> \"C1\"",
      "g4 (7): subset \"C - Civil/Details\" -> \"C - Civil\"",
      "g5 (8): title \"Grading\" -> \"Grading Plan\"",
      "added g6: 10 New (in \"\")",
      "removed g2: 5 Notes",
    }, lines);
    Assert.Empty(SheetDiff.Compare(Set, Set));
  }

  [Theory]
  [InlineData("C - Civil", "C")]
  [InlineData("G0 General", "G0")]
  [InlineData("TS_Traffic", "TS")]
  [InlineData("Civil", "Civil")]
  public void CodeOf(string subset, string code) => Assert.Equal(code, SheetNumbering.CodeOf(subset));
}

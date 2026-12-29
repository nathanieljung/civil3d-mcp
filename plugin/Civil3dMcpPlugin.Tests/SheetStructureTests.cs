using Civil3DMcpPlugin.SheetSetModel;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class SheetStructureTests
{
  // Cover; C - Civil: C1, C2, Details: D1, then C3; Empty subset
  private static SetNode Tree() => new("",
    new SheetRow("a1", "", "1", "Cover", Layout: "COVER"),
    new SetNode("C - Civil",
      new SheetRow("c1", "", "2", "Plan 1", Layout: "P1"),
      new SheetRow("c2", "", "3", "Plan 2", Layout: "P2"),
      new SetNode("Details", new SheetRow("d1", "", "4", "Details", Layout: "D1")),
      new SheetRow("c3", "", "5", "Profile", Layout: "PR")),
    new SetNode("Empty"));

  private static string Order(ChangePlan p) => string.Join(" ", p.After.Select(r => $"{r.Id}:{r.Number}"));

  [Fact]
  public void Flatten_GivesSubsetPathsInSetOrder()
  {
    var rows = SheetStructure.Flatten(Tree());
    Assert.Equal(new[] { "", "C - Civil", "C - Civil", "C - Civil/Details", "C - Civil" }, rows.Select(r => r.Subset));
    Assert.Equal(new[] { "C - Civil", "C - Civil/Details", "Empty" }, SheetStructure.SubsetPaths(Tree()));
  }

  [Fact]
  public void InsertSheet_TakesTheNextNumberAndShiftsTheRest()
  {
    var plan = SheetStructure.Plan(Tree(), SheetSetChange.InsertSheet(@"C:\p\x.dwg", "NEW", after: "c1"));
    Assert.Equal("a1:1 c1:2 new1:3 c2:4 d1:5 c3:6", Order(plan));
    Assert.Equal("C - Civil", plan.After.Single(r => r.Id == "new1").Subset);
    Assert.Equal("NEW", plan.After.Single(r => r.Id == "new1").Title);
    var op = Assert.Single(plan.Ops);
    Assert.Equal(("import", "new1", "c1", "C - Civil"), (op.Kind, op.NewId, op.AfterId, op.Parent));
    Assert.Empty(plan.Warnings);
    Assert.Equal(1 + 3, plan.Changed); // the import, and three sheets shifted
  }

  [Fact]
  public void InsertSheet_GivenNumber_NoShift()
  {
    var plan = SheetStructure.Plan(Tree(), SheetSetChange.InsertSheet("x.dwg", "NEW", before: "d1", number: "3A", title: "Plan 2A", shiftFollowing: false));
    Assert.Equal("a1:1 c1:2 c2:3 new1:3A d1:4 c3:5", Order(plan));
    Assert.Equal("C - Civil/Details", plan.After.Single(r => r.Id == "new1").Subset);
  }

  [Fact]
  public void InsertSheet_ShiftLimitedToSubsets()
  {
    var plan = SheetStructure.Plan(Tree(), SheetSetChange.InsertSheet("x.dwg", "NEW", after: "c1", shiftSubsets: new[] { "Details" }));
    // the new sheet takes the first in-scope number (d1's), and only d1 shifts
    Assert.Equal("a1:1 c1:2 new1:4 c2:3 d1:5 c3:5", Order(plan));
    Assert.Contains(plan.Warnings, w => w.Contains("\"5\" would be on 2"));
  }

  [Fact]
  public void RemoveSheet_ShiftsTheRestDown()
  {
    var plan = SheetStructure.Plan(Tree(), SheetSetChange.RemoveSheet("2"));
    Assert.Equal("a1:1 c2:2 d1:3 c3:4", Order(plan));
    Assert.Equal(("remove", "c1"), (plan.Ops[0].Kind, plan.Ops[0].SheetId));
  }

  [Fact]
  public void RemoveLastSheet_Warns()
  {
    var plan = SheetStructure.Plan(Tree(), SheetSetChange.RemoveSheet("c3"));
    Assert.Contains(plan.Warnings, w => w.Contains("last one"));
  }

  [Fact]
  public void Move_WithinAndBetweenSubsets()
  {
    var within = SheetStructure.Plan(Tree(), new SheetSetChange { Ops = { SheetSetOp.Move("c3", before: "c1") } });
    Assert.Equal("a1 c3 c1 c2 d1", string.Join(" ", within.After.Select(r => r.Id)));
    var between = SheetStructure.Plan(Tree(), new SheetSetChange { Ops = { SheetSetOp.Move("c1", subset: "c - civil/details") } });
    Assert.Equal("C - Civil/Details", between.After.Single(r => r.Id == "c1").Subset);
    Assert.Equal("a1 c2 d1 c1 c3", string.Join(" ", between.After.Select(r => r.Id)));
    Assert.Equal("C - Civil/Details", between.Ops[0].Parent);
    Assert.Throws<ArgumentException>(() => SheetStructure.Plan(Tree(), new SheetSetChange { Ops = { SheetSetOp.Move("c1", after: "c1") } }));
  }

  [Fact]
  public void Subsets_AddRenameRemove()
  {
    var plan = SheetStructure.Plan(Tree(), new SheetSetChange
    {
      Ops =
      {
        SheetSetOp.AddSubset("C - Civil/Erosion"),
        SheetSetOp.RenameSubset("Empty", "Spare"),
        SheetSetOp.Import("x.dwg", "E1", subset: "C - Civil/Erosion", number: "6"),
        SheetSetOp.RemoveSubset("Spare"),
      },
    });
    Assert.Equal(new[] { "C - Civil", "C - Civil/Details", "C - Civil/Erosion" }, plan.SubsetsAfter);
    // The new subset is at the end of C - Civil, after its last sheet
    Assert.Equal("a1 c1 c2 d1 c3 new1", string.Join(" ", plan.After.Select(r => r.Id)));
    Assert.Equal("C - Civil/Erosion", plan.After.Last().Subset);
  }

  [Fact]
  public void Refusals()
  {
    Assert.Throws<ArgumentException>(() => SheetStructure.Plan(Tree(), new SheetSetChange { Ops = { SheetSetOp.RemoveSubset("C - Civil") } }));
    Assert.Throws<ArgumentException>(() => SheetStructure.Plan(Tree(), new SheetSetChange { Ops = { SheetSetOp.AddSubset("C - Civil/Details") } }));
    Assert.Throws<ArgumentException>(() => SheetStructure.Plan(Tree(), new SheetSetChange { Ops = { SheetSetOp.Import("x.dwg", "L", subset: "Nope") } }));
    Assert.Throws<ArgumentException>(() => SheetStructure.Plan(Tree(), new SheetSetChange { Ops = { SheetSetOp.Import("x.dwg", "L", subset: "Empty", after: "c1") } }));
    Assert.Throws<ArgumentException>(() => SheetStructure.Plan(Tree(), new SheetSetChange { Ops = { SheetSetOp.Remove("99") } }));
    Assert.Throws<ArgumentException>(() => SheetStructure.Plan(Tree(), new SheetSetChange { Ops = { SheetSetOp.Import("x.dwg", "L") }, ShiftBy = -1 }));
  }

  [Fact]
  public void Token_DependsOnOrderAndOps()
  {
    var change = SheetSetChange.InsertSheet("x.dwg", "NEW", after: "c1");
    var a = SheetStructure.Plan(Tree(), change).Token;
    Assert.Equal(a, SheetStructure.Plan(Tree(), change).Token);
    Assert.NotEqual(a, SheetStructure.Plan(Tree(), SheetSetChange.InsertSheet("y.dwg", "NEW", after: "c1")).Token);
    var moved = Tree();
    var civil = (SetNode)moved.Items[1];
    (civil.Items[0], civil.Items[1]) = (civil.Items[1], civil.Items[0]);
    Assert.NotEqual(a, SheetStructure.Plan(moved, change).Token);
  }

  [Fact]
  public void Token_CoversTheNumberingSettings()
  {
    // Two rules with the same result (no sheet is Do Not Plot) still get different tokens
    SheetSetChange Change(bool skip) => new()
    {
      Ops = { SheetSetOp.Move("c3", before: "c1") },
      Renumber = new RenumberRule { Number = "{n}", SkipDoNotPlot = skip },
    };
    var a = SheetStructure.Plan(Tree(), Change(false));
    var b = SheetStructure.Plan(Tree(), Change(true));
    Assert.Equal(a.After, b.After);
    Assert.NotEqual(a.Token, b.Token);
    Assert.NotEqual(a.Token, SheetStructure.Plan(Tree(), new SheetSetChange { Ops = { SheetSetOp.Move("c3", before: "c1") } }).Token);
  }

  [Fact]
  public void Move_WarnsWhenNumbersEndUpOutOfOrder()
  {
    var plain = SheetStructure.Plan(Tree(), new SheetSetChange { Ops = { SheetSetOp.Move("c3", before: "c1") } });
    Assert.Contains(plain.Warnings, w => w.Contains("out of set order") && w.Contains("2 \"Plan 1\" (c1) comes right after 5 \"Profile\" (c3)"));

    var renumbered = SheetStructure.Plan(Tree(), new SheetSetChange
    {
      Ops = { SheetSetOp.Move("c3", before: "c1") },
      Renumber = new RenumberRule { Number = "{n}" },
    });
    Assert.Equal("a1:1 c3:2 c1:3 c2:4 d1:5", Order(renumbered));
    Assert.DoesNotContain(renumbered.Warnings, w => w.Contains("out of set order"));
  }

  [Fact]
  public void Table_ListsStepsAndNewSheet()
  {
    var table = SheetStructure.Plan(Tree(), SheetSetChange.InsertSheet("C:/p/x.dwg", "NEW", after: "c1")).Table;
    Assert.Contains("1. Import layout \"NEW\" of x.dwg", table);
    Assert.Contains("| C - Civil | (new) 3 | NEW |", table);
    Assert.Contains("3 → 4", table);
  }
}

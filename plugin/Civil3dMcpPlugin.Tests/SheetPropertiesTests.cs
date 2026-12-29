using Civil3DMcpPlugin.SheetSetModel;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class SheetPropertiesTests
{
  private static readonly SheetRow[] Sheets =
  {
    new("g1", "", "1", "Cover", Layout: "G-001"),
    new("g2", "C - Civil", "2", "Plan", Layout: "C-101"),
  };

  private static Dictionary<string, SheetProperty> Bag(params (string Name, string? Value, SheetPropertyFlags Flags)[] props) =>
    props.ToDictionary(p => p.Name, p => new SheetProperty(p.Value, p.Flags), StringComparer.OrdinalIgnoreCase);

  private static readonly PropertyOwner[] Owners =
  {
    new("set", "set", "the sheet set", Bag(
      ("Total Sheets", "281", SheetPropertyFlags.SheetSet),
      ("Discipline", "", SheetPropertyFlags.Sheet),
      ("TransmittalSetups", null, SheetPropertyFlags.SheetSet))),
    new("subset", "C - Civil", "subset \"C - Civil\"", Bag()),
    new("sheet", "g1", "sheet 1 \"Cover\" (g1)", Bag(("Discipline", "G", SheetPropertyFlags.Sheet | SheetPropertyFlags.IsChild))),
    new("sheet", "g2", "sheet 2 \"Plan\" (g2)", Bag()),
  };

  [Fact]
  public void SetAndSheetEdits_KeepFlags_AndShowATable()
  {
    var plan = SheetProperties.Plan(Owners, Sheets, new[]
    {
      new PropertyEdit("set", "total sheets", "284"),      // name case ignored, stored case kept
      new PropertyEdit("G-001", "Discipline", "General"),  // a sheet by layout
    });
    Assert.Equal(2, plan.Changed);
    Assert.Equal("Total Sheets", plan.Changes[0].Name);
    Assert.Equal(SheetPropertyFlags.SheetSet, plan.Changes[0].Flags);
    Assert.Contains("| the sheet set | Total Sheets | 281 → 284 |", plan.Table);
    Assert.Empty(plan.Warnings);
  }

  [Fact]
  public void Create_OnlyWhenAsked_WithFlagsFromAnotherSheet()
  {
    Assert.Contains("Pass Create: true", Assert.Throws<ArgumentException>(() =>
      SheetProperties.Plan(Owners, Sheets, new[] { new PropertyEdit("C-101", "Discipline", "C") })).Message);

    var plan = SheetProperties.Plan(Owners, Sheets, new[] { new PropertyEdit("C-101", "Discipline", "C", Create: true) });
    var c = Assert.Single(plan.Changes);
    Assert.True(c.Create);
    Assert.Equal(SheetPropertyFlags.Sheet | SheetPropertyFlags.IsChild, c.Flags);
    Assert.Contains(plan.Warnings, w => w.Contains("new propert"));

    // A subset or the set can get a new property; a sheet can't get one the set doesn't define
    Assert.Equal(SheetPropertyFlags.Subset, SheetProperties.Plan(Owners, Sheets, new[] { new PropertyEdit("C - Civil", "Lead", "NJ", true) }).Changes[0].Flags);
    Assert.Contains("doesn't define", Assert.Throws<ArgumentException>(() =>
      SheetProperties.Plan(Owners, Sheets, new[] { new PropertyEdit("g2", "Phase", "1", true) })).Message);
  }

  [Theory]
  [InlineData("set", "TransmittalSetups", "isn't a text value")]
  [InlineData("set", "Discipline", "definition (default value) of a sheet property")]
  [InlineData("zzz", "Discipline", "No sheet")]
  public void Refusals(string scope, string name, string why) =>
    Assert.Contains(why, Assert.Throws<ArgumentException>(() => SheetProperties.Plan(Owners, Sheets, new[] { new PropertyEdit(scope, name, "x") })).Message);

  [Fact]
  public void TwoEditsOfOneProperty_Throw() =>
    Assert.Contains("two edits", Assert.Throws<ArgumentException>(() => SheetProperties.Plan(Owners, Sheets,
      new[] { new PropertyEdit("set", "Total Sheets", "1"), new PropertyEdit("SET", "total sheets", "2") })).Message);

  [Fact]
  public void Token_ChangesWithTheValues()
  {
    var a = SheetProperties.Plan(Owners, Sheets, new[] { new PropertyEdit("set", "Total Sheets", "284") }).Token;
    Assert.Equal(a, SheetProperties.Plan(Owners, Sheets, new[] { new PropertyEdit("set", "Total Sheets", "284") }).Token);
    Assert.NotEqual(a, SheetProperties.Plan(Owners, Sheets, new[] { new PropertyEdit("set", "Total Sheets", "285") }).Token);
  }
}

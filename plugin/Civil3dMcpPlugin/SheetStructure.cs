using System.Text;

// Its own namespace so scripts import just these types (RoslynExecutor)
namespace Civil3DMcpPlugin.SheetSetModel;

/// <summary>
/// One change to a sheet set's structure; build it with the static methods. Sheets are found by id, layout
/// name or current number (one sheet each); a sheet imported earlier in the same change is "new1", "new2"...
/// Subsets are paths from the top of the set ("C - Civil/Details"); "" is the top level.
/// </summary>
public sealed record SheetSetOp(
  string Kind, string? Sheet = null, string? Drawing = null, string? Layout = null, string? Subset = null,
  string? After = null, string? Before = null, string? Number = null, string? Title = null, string? Name = null)
{
  /// <summary>
  /// Adds a drawing's layout as a new sheet: after or before a sheet (its subset), or at the end of
  /// <paramref name="subset"/>. The drawing must be saved with the layout in it. Title defaults to the layout name.
  /// </summary>
  public static SheetSetOp Import(string drawing, string layout, string? subset = null, string? after = null, string? before = null,
                                  string? number = null, string? title = null) =>
    new("import", null, drawing, layout, subset, after, before, number, title);

  /// <summary>Takes a sheet out of the set (the drawing and its layout are kept).</summary>
  public static SheetSetOp Remove(string sheet) => new("remove", sheet);

  /// <summary>Moves a sheet after or before another sheet, or to the end of <paramref name="subset"/>.</summary>
  public static SheetSetOp Move(string sheet, string? subset = null, string? after = null, string? before = null) =>
    new("move", sheet, Subset: subset, After: after, Before: before);

  /// <summary>Adds an empty subset at the end of its parent: <paramref name="path"/> is "Parent/New" (or "New" at the top).</summary>
  public static SheetSetOp AddSubset(string path) => new("addSubset", Subset: path);

  /// <summary>Removes an empty subset (move or remove its sheets and subsets first).</summary>
  public static SheetSetOp RemoveSubset(string path) => new("removeSubset", Subset: path);

  /// <summary>Renames a subset (its last path part).</summary>
  public static SheetSetOp RenameSubset(string path, string newName) => new("renameSubset", Subset: path, Name: newName);
}

/// <summary>
/// Structure changes, applied together in one previewed step (see <see cref="SheetSetOp"/>), then optionally
/// a number shift of the sheets after an inserted or removed sheet, or a whole <see cref="RenumberRule"/>.
/// </summary>
public sealed class SheetSetChange
{
  public List<SheetSetOp> Ops { get; set; } = new();

  /// <summary>
  /// Shift the numbers of the numbered sheets after the sheet of Ops[<see cref="ShiftAfterOp"/>] (an import or
  /// a remove) by this much: +1 after an insert, -1 after a removal. 0: no shift. The last whole number
  /// shifts, as <c>{number+1}</c> does.
  /// </summary>
  public int ShiftBy { get; set; }

  /// <summary>Index in <see cref="Ops"/> of the import or remove the shift follows.</summary>
  public int ShiftAfterOp { get; set; }

  /// <summary>Only shift sheets in these subsets (as <see cref="RenumberRule.Subsets"/>); null: every later numbered sheet.</summary>
  public string[]? ShiftSubsets { get; set; }

  /// <summary>Shift the titles' last number too (only when the user asked for it).</summary>
  public bool ShiftTitles { get; set; }

  /// <summary>A renumber rule applied after the ops instead of a shift (new sheets are "new1", "new2"...).</summary>
  public RenumberRule? Renumber { get; set; }

  /// <summary>
  /// Inserts a layout as a sheet and, by default, shifts the later sheets' numbers up by one. With no
  /// <paramref name="number"/>, the new sheet takes the number of the sheet after it (before the shift).
  /// </summary>
  public static SheetSetChange InsertSheet(string drawing, string layout, string? after = null, string? before = null, string? subset = null,
                                           string? number = null, string? title = null, bool shiftFollowing = true, string[]? shiftSubsets = null) =>
    new()
    {
      Ops = { SheetSetOp.Import(drawing, layout, subset, after, before, number, title) },
      ShiftBy = shiftFollowing ? 1 : 0,
      ShiftSubsets = shiftSubsets,
    };

  /// <summary>Removes a sheet and, by default, shifts the later sheets' numbers down by one.</summary>
  public static SheetSetChange RemoveSheet(string sheet, bool shiftFollowing = true, string[]? shiftSubsets = null) =>
    new() { Ops = { SheetSetOp.Remove(sheet) }, ShiftBy = shiftFollowing ? -1 : 0, ShiftSubsets = shiftSubsets };
}

/// <summary>
/// One op as the plan resolved it, for the apply: sheets by id ("newK" for sheets this change imports),
/// <paramref name="Parent"/> the subset path it goes into, placed after <paramref name="AfterId"/>, before
/// <paramref name="BeforeId"/>, or at the end of the subset when both are null.
/// </summary>
public sealed record PlannedOp(
  string Kind, string Label, string? SheetId = null, string? NewId = null, string? Drawing = null, string? Layout = null,
  string? Parent = null, string? AfterId = null, string? BeforeId = null, string? Subset = null, string? Name = null);

/// <summary>
/// What a <see cref="SheetSetChange"/> would do: the steps, each sheet's old and new number and title (new
/// sheets have empty old values), warnings, the sheets and subsets afterwards, and the token ApplyChanges needs.
/// </summary>
public sealed record ChangePlan(
  IReadOnlyList<PlannedOp> Ops, IReadOnlyList<RenumberChange> Sheets, IReadOnlyList<string> Warnings, string Token,
  IReadOnlyList<SheetRow> After, IReadOnlyList<string> SubsetsAfter)
{
  public IReadOnlyList<string> Steps => Ops.Select(o => o.Label).ToList();
  /// <summary>Steps plus existing sheets whose number or title changes.</summary>
  public int Changed => Ops.Count + Sheets.Count(s => s.Changed && !s.Id.StartsWith(SheetStructure.NewPrefix, StringComparison.Ordinal));

  /// <summary>The steps, then the number and title changes, in Markdown, for showing the user before approval.</summary>
  public string Table
  {
    get
    {
      var sb = new StringBuilder();
      for (var i = 0; i < Ops.Count; i++) sb.Append(i + 1).Append(". ").Append(Ops[i].Label).Append('\n');
      var rows = Sheets.Where(s => s.Changed).ToList();
      if (rows.Count > 0)
      {
        sb.Append("\n| Subset | Number | Title |\n|---|---|---|\n");
        foreach (var r in rows)
          sb.Append("| ").Append(Cell(r.Subset)).Append(" | ")
            .Append(r.Id.StartsWith(SheetStructure.NewPrefix, StringComparison.Ordinal) ? "(new) " : "")
            .Append(Arrow(r.OldNumber, r.NewNumber)).Append(" | ").Append(Arrow(r.OldTitle, r.NewTitle)).Append(" |\n");
      }
      return sb.Length == 0 ? "No changes." : sb.ToString();
    }
  }

  private static string Arrow(string from, string to) => from == to ? Cell(from) : from.Length == 0 ? Cell(to) : $"{Cell(from)} → {Cell(to)}";
  private static string Cell(string s) => s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}

/// <summary>A subset in a sheet set tree: its sheets (<see cref="SheetRow"/>) and subsets (<see cref="SetNode"/>), in order.</summary>
public sealed class SetNode
{
  public SetNode(string name, params object[] items)
  {
    Name = name;
    Items = items.ToList();
  }

  public string Name { get; set; }
  public List<object> Items { get; }

  internal SetNode Clone()
  {
    var copy = new SetNode(Name);
    foreach (var item in Items) copy.Items.Add(item is SetNode n ? n.Clone() : item);
    return copy;
  }
}

/// <summary>Plans structure changes on a copy of the set's tree. No AutoCAD types, so it's unit tested.</summary>
public static class SheetStructure
{
  internal const string NewPrefix = "new";

  /// <summary>Every sheet in set order, with its subset path.</summary>
  public static List<SheetRow> Flatten(SetNode root)
  {
    var rows = new List<SheetRow>();
    void Visit(SetNode node, string path)
    {
      foreach (var item in node.Items)
      {
        if (item is SheetRow r) rows.Add(r with { Subset = path });
        else if (item is SetNode child) Visit(child, path.Length == 0 ? child.Name : path + "/" + child.Name);
      }
    }
    Visit(root, "");
    return rows;
  }

  /// <summary>Every subset path, in set order.</summary>
  public static List<string> SubsetPaths(SetNode root)
  {
    var paths = new List<string>();
    void Visit(SetNode node, string path)
    {
      foreach (var child in node.Items.OfType<SetNode>())
      {
        var p = path.Length == 0 ? child.Name : path + "/" + child.Name;
        paths.Add(p);
        Visit(child, p);
      }
    }
    Visit(root, "");
    return paths;
  }

  public static ChangePlan Plan(SetNode root, SheetSetChange change)
  {
    if (change.Ops.Count == 0) throw new ArgumentException("The change has no Ops.");
    if (change.ShiftBy != 0 && change.Renumber != null) throw new ArgumentException("Use ShiftBy or Renumber, not both.");
    if (change.ShiftBy != 0 && (change.ShiftAfterOp < 0 || change.ShiftAfterOp >= change.Ops.Count))
      throw new ArgumentException($"ShiftAfterOp {change.ShiftAfterOp} isn't an op index (0 to {change.Ops.Count - 1}).");

    var before = Flatten(root);
    var subsetsBefore = SubsetPaths(root);
    var tree = root.Clone();
    var ops = new List<PlannedOp>();
    var created = new List<SheetRow>();
    var warnings = new List<string>();
    string? shiftFrom = null, shiftExclude = null;
    var takeNextNumber = false;

    for (var i = 0; i < change.Ops.Count; i++)
    {
      var op = change.Ops[i];
      var rows = Flatten(tree);
      var anchor = change.ShiftBy != 0 && i == change.ShiftAfterOp;
      switch (op.Kind)
      {
        case "import":
        {
          if (string.IsNullOrWhiteSpace(op.Drawing) || string.IsNullOrWhiteSpace(op.Layout))
            throw new ArgumentException("An import needs Drawing and Layout.");
          var (parent, path, index, where) = Place(tree, rows, op, null);
          var id = NewPrefix + (created.Count + 1);
          var layout = op.Layout.Trim();
          var row = new SheetRow(id, path, op.Number?.Trim() ?? "", op.Title?.Trim() ?? layout, false, layout);
          parent.Items.Insert(index, row);
          created.Add(row);
          ops.Add(new PlannedOp("import", $"Import layout \"{layout}\" of {FileName(op.Drawing)} as a new sheet ({id}) {where}",
            NewId: id, Drawing: op.Drawing.Trim(), Layout: layout, Parent: path, AfterId: AfterOf(op, rows), BeforeId: BeforeOf(op, rows)));
          if (anchor)
          {
            if (change.ShiftBy < 0) throw new ArgumentException("A shift after an import goes up (ShiftBy > 0).");
            shiftFrom = shiftExclude = id;
            takeNextNumber = op.Number == null;
          }
          break;
        }
        case "remove":
        {
          var sheet = Find(rows, op.Sheet, "remove");
          var (parent, index) = Locate(tree, sheet.Id);
          parent.Items.RemoveAt(index);
          ops.Add(new PlannedOp("remove", $"Remove sheet {Describe(sheet)} from the set (its drawing and layout are kept)", SheetId: sheet.Id));
          if (anchor)
          {
            if (change.ShiftBy > 0) throw new ArgumentException("A shift after a removal goes down (ShiftBy < 0).");
            var at = rows.FindIndex(r => r.Id == sheet.Id);
            shiftFrom = at + 1 < rows.Count ? rows[at + 1].Id : null;
            if (shiftFrom == null) warnings.Add("The removed sheet was the last one, so no numbers shift.");
          }
          break;
        }
        case "move":
        {
          var sheet = Find(rows, op.Sheet, "move");
          if (anchor) throw new ArgumentException("ShiftAfterOp must point at an import or a remove.");
          var (from, fromIndex) = Locate(tree, sheet.Id);
          from.Items.RemoveAt(fromIndex);
          var (parent, path, index, where) = Place(tree, rows.Where(r => r.Id != sheet.Id).ToList(), op, sheet.Id);
          parent.Items.Insert(index, sheet);
          ops.Add(new PlannedOp("move", $"Move sheet {Describe(sheet)} {where}" + (path != sheet.Subset ? $" (from \"{sheet.Subset}\")" : ""),
            SheetId: sheet.Id, Parent: path, AfterId: AfterOf(op, rows), BeforeId: BeforeOf(op, rows)));
          break;
        }
        case "addSubset":
        {
          var (parentPath, name) = SplitPath(op.Subset);
          CheckName(name);
          var parent = FindSubset(tree, parentPath);
          if (parent.Items.OfType<SetNode>().Any(n => Same(n.Name, name)))
            throw new ArgumentException($"Subset \"{Join(parentPath, name)}\" already exists.");
          parent.Items.Add(new SetNode(name));
          ops.Add(new PlannedOp("addSubset", $"Add subset \"{Join(parentPath, name)}\" at the end of {Where(parentPath)}", Parent: parentPath, Name: name));
          break;
        }
        case "removeSubset":
        {
          var path = Norm(op.Subset);
          if (path.Length == 0) throw new ArgumentException("RemoveSubset needs a subset path.");
          var node = FindSubset(tree, path);
          if (node.Items.Count > 0)
            throw new ArgumentException($"Subset \"{path}\" isn't empty ({node.Items.OfType<SheetRow>().Count()} sheet(s), " +
                                        $"{node.Items.OfType<SetNode>().Count()} subset(s)); move or remove them first.");
          var (parentPath, _) = SplitPath(path);
          FindSubset(tree, parentPath).Items.Remove(node);
          ops.Add(new PlannedOp("removeSubset", $"Remove the empty subset \"{path}\"", Subset: path));
          break;
        }
        case "renameSubset":
        {
          var path = Norm(op.Subset);
          if (path.Length == 0) throw new ArgumentException("RenameSubset needs a subset path.");
          var name = op.Name?.Trim() ?? "";
          CheckName(name);
          var node = FindSubset(tree, path);
          var (parentPath, _) = SplitPath(path);
          if (FindSubset(tree, parentPath).Items.OfType<SetNode>().Any(n => n != node && Same(n.Name, name)))
            throw new ArgumentException($"Subset \"{Join(parentPath, name)}\" already exists.");
          node.Name = name;
          ops.Add(new PlannedOp("renameSubset", $"Rename subset \"{path}\" to \"{name}\"", Subset: path, Name: name));
          break;
        }
        default:
          throw new ArgumentException($"Unknown op \"{op.Kind}\": use SheetSetOp.Import, Remove, Move, AddSubset, RemoveSubset or RenameSubset.");
      }
    }

    var after = Flatten(tree);
    if (shiftFrom != null && after.All(r => r.Id != shiftFrom))
      throw new ArgumentException($"The sheet the shift starts at ({shiftFrom}) is removed by a later op.");

    // A new sheet with no number takes the number of the first sheet the shift moves on
    var rule = change.Renumber;
    if (change.ShiftBy != 0 && shiftFrom != null)
    {
      var sign = change.ShiftBy > 0 ? "+" : "-";
      var shift = $"{sign}{Math.Abs(change.ShiftBy)}";
      rule = new RenumberRule
      {
        Number = $"{{number{shift}}}",
        Title = change.ShiftTitles ? $"{{title{shift}}}" : null,
        FromSheet = shiftFrom,
        ExcludeSheets = shiftExclude == null ? null : new[] { shiftExclude },
        SkipUnnumbered = true,
        Subsets = change.ShiftSubsets,
      };
      if (takeNextNumber)
      {
        var start = after.FindIndex(r => r.Id == shiftFrom);
        var next = after.Skip(start + 1).FirstOrDefault(r => r.Number.Trim().Length > 0 && SheetNumbering.InScope(r, rule));
        if (next != null)
        {
          after = after.Select(r => r.Id == shiftFrom ? r with { Number = next.Number } : r).ToList();
          created = created.Select(r => r.Id == shiftFrom ? r with { Number = next.Number } : r).ToList();
        }
        else warnings.Add("No numbered sheet follows the new sheet, so it has no number; give it one with Number.");
      }
    }

    // New sheets are listed as changes from empty values; the rule's changes are on the sheets after the ops
    var changes = new Dictionary<string, RenumberChange>(StringComparer.Ordinal);
    foreach (var r in after)
      if (created.Any(c => c.Id == r.Id)) changes[r.Id] = new RenumberChange(r.Id, r.Subset, "", r.Number, "", r.Title);
    if (rule != null)
    {
      var plan = SheetNumbering.Plan(after, rule);
      foreach (var c in plan.Sheets.Where(c => c.Changed))
        changes[c.Id] = changes.TryGetValue(c.Id, out var n) ? n with { NewNumber = c.NewNumber, NewTitle = c.NewTitle } : c;
      warnings.AddRange(plan.Warnings.Where(w => !w.StartsWith("Number \"", StringComparison.Ordinal)));
    }
    var ordered = after.Where(r => changes.ContainsKey(r.Id)).Select(r => changes[r.Id]).ToList();

    // Duplicates over the whole set afterwards, against the ones it already has
    var final = after.Select(r => changes.TryGetValue(r.Id, out var c) ? r with { Number = c.NewNumber, Title = c.NewTitle } : r).ToList();
    var already = SheetNumbering.Duplicates(before).Select(d => d.Number).ToHashSet(StringComparer.OrdinalIgnoreCase);
    foreach (var dup in SheetNumbering.Duplicates(final))
      warnings.Add(already.Contains(dup.Number)
        ? $"Number \"{dup.Number}\" is already on more than one sheet; afterwards it's on {dup.Ids.Count}."
        : $"Number \"{dup.Number}\" would be on {dup.Ids.Count} sheets.");

    var extra = new StringBuilder();
    foreach (var p in subsetsBefore) extra.Append(p).Append('\u001e');
    foreach (var o in ops)
      extra.Append(o.Kind).Append('\u001f').Append(o.SheetId).Append('\u001f').Append(o.NewId).Append('\u001f').Append(o.Drawing).Append('\u001f')
        .Append(o.Layout).Append('\u001f').Append(o.Parent).Append('\u001f').Append(o.AfterId).Append('\u001f').Append(o.BeforeId).Append('\u001f')
        .Append(o.Subset).Append('\u001f').Append(o.Name).Append('\u001e');
    // The numbering settings too, so a different rule never reuses a token even when it changes the same values
    extra.Append("shift").Append('\u001f').Append(change.ShiftBy).Append('\u001f').Append(change.ShiftAfterOp).Append('\u001f')
      .Append(change.ShiftTitles).Append('\u001f').Append(string.Join("\u001d", change.ShiftSubsets ?? Array.Empty<string>())).Append('\u001e');
    if (change.Renumber is { } rr)
      extra.Append("rule").Append('\u001f').Append(rr.Number).Append('\u001f').Append(rr.Title).Append('\u001f').Append(rr.Start).Append('\u001f')
        .Append(rr.Step).Append('\u001f').Append(rr.RestartPerSubset).Append('\u001f').Append(string.Join("\u001d", rr.Subsets ?? Array.Empty<string>()))
        .Append('\u001f').Append(rr.SkipDoNotPlot).Append('\u001f').Append(rr.SkipUnnumbered).Append('\u001f')
        .Append(string.Join("\u001d", rr.ExcludeSheets ?? Array.Empty<string>())).Append('\u001f').Append(rr.FromSheet).Append('\u001e');

    // Numbers out of order that weren't before (a move, or a removal that brings two sheets together)
    var wasOut = SheetNumbering.OutOfOrder(before).Select(p => p.Earlier.Id + "\n" + p.Later.Id).ToHashSet(StringComparer.Ordinal);
    var nowOut = SheetNumbering.OutOfOrder(final).Where(p => !wasOut.Contains(p.Earlier.Id + "\n" + p.Later.Id)).ToList();
    if (nowOut.Count > 0)
      warnings.Add("Numbers would be out of set order afterwards: " +
                   string.Join("; ", nowOut.Take(5).Select(p => $"{Describe(p.Later)} comes right after {Describe(p.Earlier)}")) +
                   (nowOut.Count > 5 ? $" (and {nowOut.Count - 5} more)" : "") +
                   ". To renumber in the same apply, set change.Renumber (e.g. new RenumberRule { Number = \"{n}\" }, with Subsets or FromSheet to limit it); or leave them if that's intended.");

    var token = SheetNumbering.TokenOf(ordered, before, extra.ToString());
    return new ChangePlan(ops, ordered, warnings, token, final, SubsetPaths(tree));
  }

  /// <summary>Where an import or move goes: the subset node, its path, the index in it, and words for the steps.</summary>
  private static (SetNode Parent, string Path, int Index, string Where) Place(SetNode tree, List<SheetRow> rows, SheetSetOp op, string? moving)
  {
    if (op.After != null && op.Before != null) throw new ArgumentException("Give After or Before, not both.");
    var key = op.After ?? op.Before;
    if (key != null)
    {
      var other = Find(rows, key, op.After != null ? "after" : "before");
      if (other.Id == moving) throw new ArgumentException("A sheet can't go after or before itself.");
      if (op.Subset != null && !Same(Norm(op.Subset), other.Subset))
        throw new ArgumentException($"Sheet {Describe(other)} is in \"{other.Subset}\", not in \"{Norm(op.Subset)}\". Give the subset or the sheet, or make them agree.");
      var (parent, index) = Locate(tree, other.Id);
      return (parent, other.Subset, op.After != null ? index + 1 : index, $"{(op.After != null ? "after" : "before")} {Describe(other)} in {Where(other.Subset)}");
    }
    var path = Norm(op.Subset);
    var node = FindSubset(tree, path);
    return (node, ActualPath(tree, path), node.Items.Count, $"at the end of {Where(ActualPath(tree, path))}");
  }

  private static string? AfterOf(SheetSetOp op, List<SheetRow> rows) => op.After == null ? null : Find(rows, op.After, "after").Id;
  private static string? BeforeOf(SheetSetOp op, List<SheetRow> rows) => op.Before == null ? null : Find(rows, op.Before, "before").Id;

  private static SheetRow Find(List<SheetRow> rows, string? key, string what)
  {
    if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException($"No sheet given ({what}).");
    return SheetNumbering.Find(rows, key.Trim());
  }

  /// <summary>The subset node holding this sheet, and the sheet's index in it.</summary>
  private static (SetNode Parent, int Index) Locate(SetNode node, string id)
  {
    for (var i = 0; i < node.Items.Count; i++)
    {
      if (node.Items[i] is SheetRow r && r.Id == id) return (node, i);
      if (node.Items[i] is SetNode child && TryLocate(child, id) is { } found) return found;
    }
    throw new ArgumentException($"Sheet {id} isn't in the set.");
  }

  private static (SetNode, int)? TryLocate(SetNode node, string id)
  {
    try { return Locate(node, id); }
    catch (ArgumentException) { return null; }
  }

  /// <summary>The subset at this path ("" is the set itself), names compared ignoring case.</summary>
  public static SetNode FindSubset(SetNode root, string? path)
  {
    var node = root;
    foreach (var part in Norm(path).Split('/', StringSplitOptions.RemoveEmptyEntries))
    {
      node = node.Items.OfType<SetNode>().FirstOrDefault(n => Same(n.Name, part))
        ?? throw new ArgumentException($"No subset \"{Norm(path)}\" (\"{part}\" not found). Subsets: " +
                                       string.Join("; ", SubsetPaths(root).Take(40)) + ".");
    }
    return node;
  }

  /// <summary>The path with the subsets' own spelling.</summary>
  private static string ActualPath(SetNode root, string path)
  {
    var node = root;
    var parts = new List<string>();
    foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
    {
      node = node.Items.OfType<SetNode>().First(n => Same(n.Name, part));
      parts.Add(node.Name);
    }
    return string.Join("/", parts);
  }

  private static (string Parent, string Name) SplitPath(string? path)
  {
    var p = Norm(path);
    if (p.Length == 0) throw new ArgumentException("No subset path given.");
    var cut = p.LastIndexOf('/');
    return cut < 0 ? ("", p) : (p[..cut], p[(cut + 1)..]);
  }

  private static void CheckName(string name)
  {
    if (name.Trim().Length == 0) throw new ArgumentException("A subset name can't be empty.");
    if (name.Contains('/')) throw new ArgumentException($"A subset name can't contain '/' (\"{name}\").");
  }

  private static string Norm(string? path) =>
    string.Join("/", (path ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

  private static string Join(string parent, string name) => parent.Length == 0 ? name : parent + "/" + name;
  private static string Where(string path) => path.Length == 0 ? "the top of the set" : $"\"{path}\"";
  private static string Describe(SheetRow r) => $"{(r.Number.Length > 0 ? r.Number + " " : "")}\"{r.Title}\" ({r.Id})";
  private static string FileName(string path) => path.Replace('\\', '/').Split('/').Last();
  private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}

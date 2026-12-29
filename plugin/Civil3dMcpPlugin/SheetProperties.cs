using System.Security.Cryptography;
using System.Text;

// Its own namespace so scripts import just these types (RoslynExecutor)
namespace Civil3DMcpPlugin.SheetSetModel;

/// <summary>
/// A new value for one custom property (<see cref="SheetProperties.Plan"/>). <paramref name="Scope"/>: "set"
/// (the sheet set's own properties), a subset path ("C - Civil/Details"), or a sheet by id, layout name or
/// current number. <paramref name="Create"/> adds the property when the owner doesn't have it (otherwise that's
/// an error).
/// </summary>
public sealed record PropertyEdit(string Scope, string Name, string Value, bool Create = false);

/// <summary>AcSm custom property flags (PropertyFlags in the interop).</summary>
[Flags]
public enum SheetPropertyFlags
{
  None = 0,
  /// <summary>A property of the sheet set itself.</summary>
  SheetSet = 1,
  /// <summary>A sheet property: in the set's bag, the definition (default) every sheet gets; on a sheet, its value.</summary>
  Sheet = 2,
  Subset = 4,
  IsChild = 8,
}

/// <summary>A custom property as read from a bag.</summary>
/// <param name="Value">Its value as text; null for a value that isn't text or a number (e.g. TransmittalSetups, a COM object).</param>
public sealed record SheetProperty(string? Value, SheetPropertyFlags Flags)
{
  public bool Editable => Value != null;
}

/// <summary>Something with custom properties: the set ("set"), a subset ("subset", key = its path) or a sheet ("sheet", key = its id).</summary>
public sealed record PropertyOwner(string Kind, string Key, string Label, IReadOnlyDictionary<string, SheetProperty> Properties);

/// <summary>One property's old and new value.</summary>
/// <param name="Flags">The flags to keep (existing) or give (new).</param>
public sealed record PropertyChange(string Kind, string Key, string Label, string Name, string? OldValue, string NewValue, bool Create, SheetPropertyFlags Flags)
{
  public bool Changed => Create || OldValue != NewValue;
}

/// <summary>What property edits would change, with warnings and the token the apply checks.</summary>
public sealed record PropertyPlan(IReadOnlyList<PropertyChange> Changes, IReadOnlyList<string> Warnings, string Token)
{
  public int Changed => Changes.Count(c => c.Changed);

  /// <summary>The changes as a Markdown table, for showing the user before approval.</summary>
  public string Table
  {
    get
    {
      var sb = new StringBuilder("| Where | Property | Old → New |\n|---|---|---|\n");
      foreach (var c in Changes.Where(c => c.Changed))
        sb.Append($"| {Cell(c.Label)} | {Cell(c.Name)} | {(c.Create ? "(new)" : Cell(c.OldValue ?? ""))} → {Cell(c.NewValue)} |\n");
      return sb.ToString();
    }
  }

  private static string Cell(string s) => s.Replace("|", "\\|").Replace("\n", " ");
}

/// <summary>Plans custom property edits. No AutoCAD types, so it's unit tested.</summary>
public static class SheetProperties
{
  /// <param name="owners">The set, every subset and every sheet, with their properties.</param>
  /// <param name="sheets">The sheets in set order (to find a sheet by id, layout or number).</param>
  public static PropertyPlan Plan(IReadOnlyList<PropertyOwner> owners, IReadOnlyList<SheetRow> sheets, IReadOnlyList<PropertyEdit> edits)
  {
    if (edits.Count == 0) throw new ArgumentException("No property edits given.");
    var set = owners.First(o => o.Kind == "set");
    var subsets = owners.Where(o => o.Kind == "subset").ToDictionary(o => o.Key, StringComparer.OrdinalIgnoreCase);
    var sheetOwners = owners.Where(o => o.Kind == "sheet").ToDictionary(o => o.Key, StringComparer.Ordinal);

    var changes = new List<PropertyChange>();
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var e in edits)
    {
      if (string.IsNullOrWhiteSpace(e.Scope)) throw new ArgumentException("A property edit has no Scope (\"set\", a subset path, or a sheet).");
      if (string.IsNullOrWhiteSpace(e.Name)) throw new ArgumentException($"A property edit for \"{e.Scope}\" has no Name.");
      if (e.Value == null) throw new ArgumentException($"The edit of \"{e.Name}\" on \"{e.Scope}\" has no Value (use \"\" to clear it).");
      var scope = e.Scope.Trim();
      var owner = scope.Equals("set", StringComparison.OrdinalIgnoreCase) ? set
        : subsets.TryGetValue(scope.Trim('/'), out var sub) ? sub
        : sheetOwners.TryGetValue(SheetNumbering.Find(sheets, scope).Id, out var sh) ? sh
        : throw new ArgumentException($"No properties found for \"{scope}\".");
      var name = e.Name.Trim();
      if (!seen.Add(owner.Kind + "\n" + owner.Key + "\n" + name))
        throw new ArgumentException($"\"{name}\" on {owner.Label} has two edits.");

      // Property names: case as stored
      var stored = owner.Properties.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
      if (stored != null)
      {
        var p = owner.Properties[stored];
        if (!p.Editable)
          throw new ArgumentException($"\"{stored}\" on {owner.Label} isn't a text value (e.g. TransmittalSetups), so it can't be edited here.");
        if (owner.Kind == "set" && p.Flags.HasFlag(SheetPropertyFlags.Sheet))
          throw new ArgumentException($"\"{stored}\" in the set is the definition (default value) of a sheet property, not a property of the set. " +
                                      "Edit it on the sheets (Scope = a sheet), or change the default in the Sheet Set Manager.");
        changes.Add(new PropertyChange(owner.Kind, owner.Key, owner.Label, stored, p.Value, e.Value, false, p.Flags));
        continue;
      }

      if (!e.Create)
        throw new ArgumentException($"{owner.Label} has no property \"{name}\". Its properties: " +
                                    (owner.Properties.Count == 0 ? "none" : string.Join(", ", owner.Properties.Keys)) +
                                    ". Pass Create: true to add it.");
      changes.Add(new PropertyChange(owner.Kind, owner.Key, owner.Label, name, null, e.Value, true, NewFlags(owner, name, set, sheetOwners.Values)));
    }

    var warnings = new List<string>();
    var created = changes.Count(c => c.Create);
    if (created > 0) warnings.Add($"{created} new propert(ies) will be added (Create). Check the names: a typo makes a new property instead of changing one.");
    return new PropertyPlan(changes, warnings, TokenOf(changes));
  }

  /// <summary>
  /// Flags for a new property: the set's own and a subset's are plain. A sheet's are copied from another sheet
  /// that has it, and the set must define it as a sheet property (otherwise refused: add it in the Sheet Set Manager).
  /// </summary>
  private static SheetPropertyFlags NewFlags(PropertyOwner owner, string name, PropertyOwner set, IEnumerable<PropertyOwner> sheets)
  {
    switch (owner.Kind)
    {
      case "set": return SheetPropertyFlags.SheetSet;
      case "subset": return SheetPropertyFlags.Subset;
      default:
        var def = set.Properties.FirstOrDefault(kv => kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (def.Key == null || !def.Value.Flags.HasFlag(SheetPropertyFlags.Sheet))
          throw new ArgumentException($"The set doesn't define a sheet property \"{name}\", so a sheet can't get one. " +
                                      "Add it to the set's sheet properties in the Sheet Set Manager first.");
        foreach (var other in sheets)
          foreach (var kv in other.Properties)
            if (kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) return kv.Value.Flags;
        throw new ArgumentException($"No sheet has the property \"{name}\" yet, so its flags are unknown. " +
                                    "Add it to the sheets in the Sheet Set Manager instead.");
    }
  }

  private static string TokenOf(IEnumerable<PropertyChange> changes)
  {
    var sb = new StringBuilder("props\n");
    foreach (var c in changes) sb.Append(c.Kind).Append('\u001f').Append(c.Key).Append('\u001f').Append(c.Name).Append('\u001f')
      .Append(c.OldValue ?? "\u0000").Append('\u001f').Append(c.NewValue).Append('\u001f').Append(c.Create).Append('\n');
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..12].ToLowerInvariant();
  }
}

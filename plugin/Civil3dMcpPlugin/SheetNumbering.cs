using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Its own namespace so scripts import just these types (RoslynExecutor)
namespace Civil3DMcpPlugin.SheetSetModel;

/// <summary>A sheet as the numbering rules see it: where it sits in the set and its current values.</summary>
/// <param name="Id">The sheet's id in the sheet set (stable across sessions).</param>
/// <param name="Subset">Subset path from the top of the set, "A/B"; empty for sheets directly in the set.</param>
/// <param name="Layout">The sheet's layout name, when known (lets <see cref="SheetEdit"/> find a sheet by layout).</param>
public sealed record SheetRow(string Id, string Subset, string Number, string Title, bool DoNotPlot = false, string? Layout = null);

/// <summary>
/// New values for one sheet (<see cref="SheetNumbering.PlanEdits"/>). <paramref name="Sheet"/> finds it by
/// sheet id, else layout name, else current number (case ignored); it must match exactly one sheet.
/// Null keeps the value. Values are literal (no tokens).
/// </summary>
public sealed record SheetEdit(string Sheet, string? Number = null, string? Title = null);

/// <summary>
/// How to renumber sheets. Patterns take tokens: <c>{n}</c> (the sequence number, or <c>{n:000}</c>
/// zero-padded), <c>{subset}</c> (the sheet's subset name), <c>{code}</c> (the subset name's first word,
/// e.g. "C" from "C - Civil"), and <c>{number}</c> / <c>{title}</c> (the sheet's current values).
/// <c>{number+1}</c> / <c>{title-1}</c> are the current value with its last whole number shifted, padding
/// kept ("C1.04" → "C1.05", "145" → "146"). <c>{{</c> and <c>}}</c> write literal braces.
/// </summary>
public sealed class RenumberRule
{
  /// <summary>New sheet number pattern; null keeps the numbers.</summary>
  public string? Number { get; set; } = "{n}";

  /// <summary>New sheet title pattern; null keeps the titles.</summary>
  public string? Title { get; set; }

  /// <summary>First value of {n}.</summary>
  public int Start { get; set; } = 1;

  /// <summary>Step between values of {n}.</summary>
  public int Step { get; set; } = 1;

  /// <summary>Restart {n} at Start in each subset (instead of counting through the whole set).</summary>
  public bool RestartPerSubset { get; set; }

  /// <summary>Only sheets in these subsets (by name or path, nested subsets included); null or empty: all sheets.</summary>
  public string[]? Subsets { get; set; }

  /// <summary>Leave sheets marked "Do not plot" alone (they don't take a number in the sequence).</summary>
  public bool SkipDoNotPlot { get; set; }

  /// <summary>Leave sheets with no number alone (e.g. an unnumbered notes sheet).</summary>
  public bool SkipUnnumbered { get; set; }

  /// <summary>Leave these sheets alone: each by sheet id, layout name or current number (one sheet each).</summary>
  public string[]? ExcludeSheets { get; set; }

  /// <summary>
  /// Start at this sheet (by id, layout name or current number), in set order: sheets before it are left
  /// alone. With <c>{number+1}</c> this makes room for a sheet inserted before it.
  /// </summary>
  public string? FromSheet { get; set; }
}

/// <summary>One sheet's old and new values.</summary>
public sealed record RenumberChange(string Id, string Subset, string OldNumber, string NewNumber, string OldTitle, string NewTitle)
{
  public bool Changed => OldNumber != NewNumber || OldTitle != NewTitle;
}

/// <summary>
/// What a rule would do to a sheet set: every sheet in scope with its old and new values, warnings
/// (duplicate numbers, empty values), and a token that ApplyRenumber checks so it changes exactly
/// what the preview showed.
/// </summary>
public sealed record RenumberPlan(IReadOnlyList<RenumberChange> Sheets, IReadOnlyList<string> Warnings, string Token)
{
  public int InScope => Sheets.Count;
  public int Changed => Sheets.Count(s => s.Changed);

  /// <summary>The preview as a Markdown table (changed sheets only), for showing the user before approval.</summary>
  public string Table
  {
    get
    {
      var rows = Sheets.Where(s => s.Changed).ToList();
      if (rows.Count == 0) return "No sheet changes.";
      var sb = new StringBuilder("| Subset | Number | Title |\n|---|---|---|\n");
      foreach (var r in rows)
        sb.Append("| ").Append(Cell(r.Subset)).Append(" | ")
          .Append(Arrow(r.OldNumber, r.NewNumber)).Append(" | ")
          .Append(Arrow(r.OldTitle, r.NewTitle)).Append(" |\n");
      return sb.ToString();
    }
  }

  private static string Arrow(string from, string to) => from == to ? Cell(from) : $"{Cell(from)} → {Cell(to)}";
  private static string Cell(string s) => s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}

/// <summary>Differences between two snapshots of a sheet set's sheets (for the event watcher).</summary>
public static class SheetDiff
{
  /// <summary>One line per added, removed, renumbered, retitled or moved sheet, in the new set's order.</summary>
  public static List<string> Compare(IReadOnlyList<SheetRow> before, IReadOnlyList<SheetRow> after)
  {
    var lines = new List<string>();
    var old = new Dictionary<string, SheetRow>(StringComparer.Ordinal);
    foreach (var r in before) old[r.Id] = r;
    var seen = new HashSet<string>(StringComparer.Ordinal);
    foreach (var r in after)
    {
      seen.Add(r.Id);
      if (!old.TryGetValue(r.Id, out var o)) { lines.Add($"added {r.Id}: {r.Number} {r.Title} (in \"{r.Subset}\")"); continue; }
      var parts = new List<string>();
      if (o.Number != r.Number) parts.Add($"number \"{o.Number}\" -> \"{r.Number}\"");
      if (o.Title != r.Title) parts.Add($"title \"{o.Title}\" -> \"{r.Title}\"");
      if (o.Subset != r.Subset) parts.Add($"subset \"{o.Subset}\" -> \"{r.Subset}\"");
      if (o.DoNotPlot != r.DoNotPlot) parts.Add($"do not plot {o.DoNotPlot} -> {r.DoNotPlot}");
      if (parts.Count > 0) lines.Add($"{r.Id} ({r.Number}): {string.Join(", ", parts)}");
    }
    foreach (var r in before)
      if (!seen.Contains(r.Id)) lines.Add($"removed {r.Id}: {r.Number} {r.Title}");
    return lines;
  }
}

/// <summary>A sheet number used by more than one sheet.</summary>
/// <param name="Ids">The sheets, in set order.</param>
/// <param name="SameTitle">They have the same title too (likely a copied sheet).</param>
public sealed record DuplicateNumber(string Number, IReadOnlyList<string> Ids, bool SameTitle);

/// <summary>Applies a <see cref="RenumberRule"/> to sheets. No AutoCAD types, so it's unit tested.</summary>
public static class SheetNumbering
{
  /// <summary>Numbers on more than one sheet (case ignored, blanks left out), in set order.</summary>
  public static List<DuplicateNumber> Duplicates(IEnumerable<SheetRow> rows) =>
    rows.Where(s => s.Number.Length > 0)
      .GroupBy(s => s.Number, StringComparer.OrdinalIgnoreCase)
      .Where(g => g.Count() > 1)
      .Select(g => new DuplicateNumber(g.Key, g.Select(s => s.Id).ToList(),
        g.Select(s => s.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1))
      .ToList();

  /// <summary>
  /// Neighbouring numbered sheets (blank numbers skipped) whose numbers go down in set order. Only numbers of the
  /// same shape are compared (the same text once each run of digits is set aside: "C1.04" and "C1.10" but not
  /// "C1.04" and "L1.01"), so a set ordered by discipline isn't flagged.
  /// </summary>
  public static List<(SheetRow Earlier, SheetRow Later)> OutOfOrder(IReadOnlyList<SheetRow> rows)
  {
    var numbered = rows.Where(r => r.Number.Trim().Length > 0).ToList();
    var pairs = new List<(SheetRow, SheetRow)>();
    for (var i = 1; i < numbered.Count; i++)
    {
      var (a, b) = (numbered[i - 1], numbered[i]);
      if (string.Equals(Shape(a.Number), Shape(b.Number), StringComparison.OrdinalIgnoreCase) && CompareDigits(a.Number, b.Number) > 0)
        pairs.Add((a, b));
    }
    return pairs;
  }

  private static readonly Regex Digits = new(@"\d+", RegexOptions.CultureInvariant);
  private static string Shape(string number) => Digits.Replace(number.Trim(), "#");

  /// <summary>Compares the runs of digits in turn, as whole numbers (any length).</summary>
  private static int CompareDigits(string a, string b)
  {
    var x = Digits.Matches(a).Select(m => m.Value.TrimStart('0')).ToList();
    var y = Digits.Matches(b).Select(m => m.Value.TrimStart('0')).ToList();
    for (var i = 0; i < Math.Min(x.Count, y.Count); i++)
    {
      var c = x[i].Length != y[i].Length ? x[i].Length.CompareTo(y[i].Length) : string.CompareOrdinal(x[i], y[i]);
      if (c != 0) return c;
    }
    return x.Count.CompareTo(y.Count);
  }

  private static readonly Regex Token = new(@"\{\{|\}\}|\{(?<name>[a-z]+)(?<shift>[+-]\d+)?(:(?<fmt>[^{}]*))?\}|[{}]",
    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

  private static readonly Regex LastWholeNumber = new(@"\d+(?!.*\d)", RegexOptions.CultureInvariant | RegexOptions.Singleline);

  private static readonly HashSet<string> Tokens = new(StringComparer.OrdinalIgnoreCase) { "n", "subset", "code", "number", "title" };

  /// <summary>The rule applied to the sheets, in sheet set order.</summary>
  public static RenumberPlan Plan(IReadOnlyList<SheetRow> sheets, RenumberRule rule)
  {
    if (rule.Number == null && rule.Title == null)
      throw new ArgumentException("The rule changes nothing: set Number, Title or both.");
    if (rule.Step == 0) throw new ArgumentException("Step can't be 0.");
    Validate(rule.Number, nameof(rule.Number));
    Validate(rule.Title, nameof(rule.Title));

    var excluded = (rule.ExcludeSheets ?? Array.Empty<string>())
      .Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => Find(sheets, k.Trim()).Id).ToHashSet(StringComparer.Ordinal);
    var from = 0;
    if (!string.IsNullOrWhiteSpace(rule.FromSheet))
    {
      var first = Find(sheets, rule.FromSheet.Trim());
      from = sheets.ToList().FindIndex(s => s.Id == first.Id);
    }

    var changes = new List<RenumberChange>();
    var shifts = new ShiftCheck();
    // One counter for the set, or one per subset (a nested subset between a subset's sheets has its own)
    var next = new Dictionary<string, int>(StringComparer.Ordinal);
    for (var i = from; i < sheets.Count; i++)
    {
      var sheet = sheets[i];
      if (excluded.Contains(sheet.Id) || (rule.SkipUnnumbered && sheet.Number.Trim().Length == 0) || !InScope(sheet, rule)) continue;
      var key = rule.RestartPerSubset ? sheet.Subset : "";
      var n = next.TryGetValue(key, out var v) ? v : rule.Start;
      next[key] = n + rule.Step;

      var number = rule.Number == null ? sheet.Number : Expand(rule.Number, sheet, n, shifts);
      var title = rule.Title == null ? sheet.Title : Expand(rule.Title, sheet, n, shifts);
      changes.Add(new RenumberChange(sheet.Id, sheet.Subset, sheet.Number, number, sheet.Title, title));
    }

    var warnings = Warnings(sheets, changes);
    if (shifts.Unshifted > 0)
      warnings.Add($"{shifts.Unshifted} value(s) had no whole number to shift (or would go below 0), so {{number±k}}/{{title±k}} left them as they were.");
    var odd = OddShapes(shifts.Shifted);
    if (odd.Count > 0)
      warnings.Add($"{odd.Count} shifted value(s) are shaped differently from the rest, and only their LAST number was shifted, " +
                   "which may not be the sequence (e.g. a station \"10+00\"). Check these rows, and leave them out with ExcludeSheets " +
                   "or a narrower Subsets: " + string.Join("; ", odd.Take(10).Select(v => $"\"{v}\"")) + (odd.Count > 10 ? "; ..." : "") + ".");
    return new RenumberPlan(changes, warnings, TokenOf(changes, sheets));
  }

  /// <summary>What the shift tokens did, for the preview's warnings.</summary>
  private sealed class ShiftCheck
  {
    public int Unshifted;
    /// <summary>Values (before the shift) whose last number was shifted.</summary>
    public List<string> Shifted { get; } = new();
  }

  /// <summary>
  /// Shifted values that don't look like the rest ("C1.04" and "C1.05" share the shape "C#.#"; "PLAN STA 10+00"
  /// doesn't). A lone value is odd when it has more than one number.
  /// </summary>
  public static List<string> OddShapes(IReadOnlyList<string> values)
  {
    if (values.Count == 0) return new List<string>();
    if (values.Count == 1) return WholeNumber.Matches(values[0]).Count > 1 ? values.ToList() : new List<string>();
    string Shape(string v) => WholeNumber.Replace(v.Trim(), "#").ToUpperInvariant();
    var common = values.GroupBy(Shape).OrderByDescending(g => g.Count()).First().Key;
    return values.Where(v => Shape(v) != common).Distinct().ToList();
  }

  /// <summary>The value with its last whole number shifted by <paramref name="by"/>, padding kept; null when it has none or it would go below 0.</summary>
  public static string? Shift(string value, int by)
  {
    var m = LastWholeNumber.Match(value);
    if (!m.Success || !long.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var x) || x + by < 0) return null;
    var shifted = (x + by).ToString(CultureInfo.InvariantCulture).PadLeft(m.Value.Length, '0');
    return value[..m.Index] + shifted + value[(m.Index + m.Length)..];
  }

  /// <summary>Set values on named sheets: the plan lists those sheets in set order, with the same warnings and token as a rule.</summary>
  public static RenumberPlan PlanEdits(IReadOnlyList<SheetRow> sheets, IReadOnlyList<SheetEdit> edits)
  {
    if (edits.Count == 0) throw new ArgumentException("No sheet edits given.");
    var bySheet = new Dictionary<string, SheetEdit>(StringComparer.Ordinal);
    foreach (var e in edits)
    {
      if (string.IsNullOrWhiteSpace(e.Sheet)) throw new ArgumentException("A sheet edit has no Sheet (id, layout or number).");
      if (e.Number == null && e.Title == null) throw new ArgumentException($"The edit for \"{e.Sheet}\" changes nothing: set Number, Title or both.");
      var row = Find(sheets, e.Sheet.Trim());
      if (!bySheet.TryAdd(row.Id, e))
        throw new ArgumentException($"Sheet {row.Id} ({row.Number} {row.Title}) has two edits (\"{bySheet[row.Id].Sheet}\" and \"{e.Sheet}\").");
    }

    var changes = sheets.Where(s => bySheet.ContainsKey(s.Id)).Select(s =>
    {
      var e = bySheet[s.Id];
      return new RenumberChange(s.Id, s.Subset, s.Number, e.Number?.Trim() ?? s.Number, s.Title, e.Title?.Trim() ?? s.Title);
    }).ToList();
    return new RenumberPlan(changes, Warnings(sheets, changes), TokenOf(changes, sheets));
  }

  /// <summary>The one sheet with this id, else layout name, else number.</summary>
  internal static SheetRow Find(IReadOnlyList<SheetRow> sheets, string key)
  {
    foreach (var (what, match) in new (string, Func<SheetRow, bool>)[]
             {
               ("id", s => Same(s.Id, key)),
               ("layout", s => s.Layout != null && Same(s.Layout, key)),
               ("number", s => Same(s.Number, key)),
             })
    {
      var found = sheets.Where(match).ToList();
      if (found.Count == 1) return found[0];
      if (found.Count > 1)
        throw new ArgumentException($"\"{key}\" matches {found.Count} sheets by {what}: " +
          string.Join("; ", found.Take(5).Select(s => $"{s.Id} ({s.Number} {s.Title}, layout {s.Layout ?? "?"})")) + ". Use the sheet id.");
    }
    throw new ArgumentException($"No sheet with id, layout or number \"{key}\".");
  }

  /// <summary>Whether the rule touches this sheet.</summary>
  public static bool InScope(SheetRow sheet, RenumberRule rule)
  {
    if (rule.SkipDoNotPlot && sheet.DoNotPlot) return false;
    if (rule.Subsets is not { Length: > 0 } wanted) return true;
    var path = sheet.Subset.Split('/', StringSplitOptions.RemoveEmptyEntries);
    foreach (var w in wanted)
    {
      var want = w.Trim().Trim('/');
      if (want.Length == 0) continue;
      var parts = want.Split('/', StringSplitOptions.RemoveEmptyEntries);
      // A path from the top ("Civil/Plans") or any one subset name ("Plans"), nested subsets included
      if (parts.Length > 1
            ? path.Length >= parts.Length && parts.Select((p, i) => Same(p, path[i])).All(x => x)
            : path.Any(p => Same(p, want)))
        return true;
    }
    return false;
  }

  /// <summary>The subset name's first word: "C" from "C - Civil", "G0" from "G0 General".</summary>
  public static string CodeOf(string subsetName)
  {
    var m = Regex.Match(subsetName.Trim(), @"^[^\s\-–—_:]+", RegexOptions.CultureInvariant);
    return m.Success ? m.Value : subsetName.Trim();
  }

  private static readonly Regex WholeNumber = new(@"\d+", RegexOptions.CultureInvariant);

  private static string Expand(string pattern, SheetRow sheet, int n, ShiftCheck shifts)
  {
    var subset = sheet.Subset.Split('/').LastOrDefault() ?? "";
    return Token.Replace(pattern, m =>
    {
      if (m.Value == "{{") return "{";
      if (m.Value == "}}") return "}";
      var fmt = m.Groups["fmt"].Success ? m.Groups["fmt"].Value : null;
      var value = m.Groups["name"].Value.ToLowerInvariant() switch
      {
        "n" => n.ToString(fmt, CultureInfo.InvariantCulture),
        "subset" => subset,
        "code" => CodeOf(subset),
        "number" => sheet.Number,
        "title" => sheet.Title,
        _ => m.Value,
      };
      if (!m.Groups["shift"].Success) return value;
      var shifted = Shift(value, int.Parse(m.Groups["shift"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
      if (shifted == null) shifts.Unshifted++;
      else shifts.Shifted.Add(value);
      return shifted ?? value;
    }).Trim();
  }

  private static void Validate(string? pattern, string what)
  {
    if (pattern == null) return;
    foreach (Match m in Token.Matches(pattern))
    {
      if (m.Value is "{" or "}")
        throw new ArgumentException($"{what} pattern \"{pattern}\" has a lone brace; write {{{{ or }}}} for a literal one.");
      if (m.Groups["name"].Success && !Tokens.Contains(m.Groups["name"].Value))
        throw new ArgumentException($"{what} pattern \"{pattern}\": unknown token {m.Value}. Tokens: {{n}}, {{n:000}}, {{subset}}, {{code}}, {{number}}, {{title}}.");
      if (m.Groups["fmt"].Success && !m.Groups["name"].Value.Equals("n", StringComparison.OrdinalIgnoreCase))
        throw new ArgumentException($"{what} pattern \"{pattern}\": only {{n}} takes a format ({m.Value}).");
      if (m.Groups["shift"].Success && m.Groups["name"].Value.ToLowerInvariant() is not ("number" or "title"))
        throw new ArgumentException($"{what} pattern \"{pattern}\": only {{number}} and {{title}} take a shift ({m.Value}); use Start and Step for {{n}}.");
    }
  }

  private static List<string> Warnings(IReadOnlyList<SheetRow> all, List<RenumberChange> changes)
  {
    var warnings = new List<string>();
    if (changes.Count == 0) warnings.Add("No sheets match the rule (its subsets, FromSheet and skips).");

    // Numbers after the change, for the whole set: sheets outside the rule keep theirs
    var newNumber = changes.ToDictionary(c => c.Id, c => c.NewNumber);
    var after = all.Select(s => newNumber.TryGetValue(s.Id, out var v) ? s with { Number = v } : s).ToList();
    // A duplicate the set already has on the same sheets isn't caused by the rule: say so
    var already = Duplicates(all).Select(d => Key(d)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    foreach (var dup in Duplicates(after))
      warnings.Add(already.Contains(Key(dup))
        ? $"Number \"{dup.Number}\" is already on {dup.Ids.Count} sheets; the rule leaves them as they are."
        : $"Number \"{dup.Number}\" would be on {dup.Ids.Count} sheets.");

    var blankNumbers = changes.Count(c => c.NewNumber.Length == 0 && c.OldNumber.Length > 0);
    if (blankNumbers > 0) warnings.Add($"{blankNumbers} sheet(s) would get an empty number.");
    var blankTitles = changes.Count(c => c.NewTitle.Length == 0 && c.OldTitle.Length > 0);
    if (blankTitles > 0) warnings.Add($"{blankTitles} sheet(s) would get an empty title.");
    return warnings;
  }

  private static string Key(DuplicateNumber d) => d.Number + "\n" + string.Join("\n", d.Ids);

  /// <summary>
  /// Short hash of every changed sheet's old and new values and of the whole set's order and membership
  /// (each sheet's id and subset, in set order): changes when the set, its order or the rule does.
  /// </summary>
  internal static string TokenOf(IEnumerable<RenumberChange> changes, IEnumerable<SheetRow> order, string? extra = null)
  {
    var sb = new StringBuilder();
    foreach (var c in changes)
      sb.Append(c.Id).Append('\u001f').Append(c.OldNumber).Append('\u001f').Append(c.NewNumber).Append('\u001f')
        .Append(c.OldTitle).Append('\u001f').Append(c.NewTitle).Append('\u001e');
    sb.Append('\u001d');
    foreach (var s in order) sb.Append(s.Id).Append('\u001f').Append(s.Subset).Append('\u001e');
    if (extra != null) sb.Append('\u001d').Append(extra);
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..12].ToLowerInvariant();
  }

  private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}

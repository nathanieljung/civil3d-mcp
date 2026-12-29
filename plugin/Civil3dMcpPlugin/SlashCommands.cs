namespace Civil3DMcpPlugin;

/// <summary>
/// A command typed in the message box as "/name arguments". Features list theirs in
/// <see cref="IPaletteFeature.SlashCommands"/>; the popup shows them as the user types.
/// </summary>
internal sealed record SlashCommand(string Name, string Description, Action<string> Run)
{
  /// <summary>What can follow the name, e.g. "[focus]". Shown after the name in the list.</summary>
  public string? ArgumentHint { get; init; }

  /// <summary>
  /// A line describing what Enter will do right now, given the arguments typed so far
  /// (null or empty falls back to <see cref="Description"/>). Called every time the highlight or text changes.
  /// </summary>
  public Func<string, string?>? Preview { get; init; }

  /// <summary>False for commands that work while Claude is busy (such as /stop).</summary>
  public bool NeedsIdle { get; init; } = true;
}

/// <summary>Finding the commands a message box text refers to. No UI: unit tested.</summary>
internal static class SlashMatcher
{
  /// <summary>The text is "/" plus letters so far, with no space yet: the list of commands should show.</summary>
  public static bool IsListing(string text) =>
    text.Length > 0 && text[0] == '/' && !text.Any(char.IsWhiteSpace);

  /// <summary>
  /// The commands to list for <paramref name="text"/> (a leading "/" and the letters typed so far):
  /// exact name first, then names that start with the letters, then names that contain them.
  /// A name used twice keeps the first command (the palette lists its own commands before saved ones).
  /// </summary>
  public static List<SlashCommand> Filter(IEnumerable<SlashCommand> all, string text)
  {
    var query = text.StartsWith('/') ? text[1..] : text;
    var unique = Dedupe(all);

    int Rank(SlashCommand c)
    {
      if (query.Length == 0) return 1;
      if (c.Name.Equals(query, StringComparison.OrdinalIgnoreCase)) return 0;
      if (c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 1;
      if (c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return 2;
      return -1;
    }

    return unique
      .Select(c => (Command: c, Rank: Rank(c)))
      .Where(x => x.Rank >= 0)
      .OrderBy(x => x.Rank)
      .ThenBy(x => x.Command.Name, StringComparer.OrdinalIgnoreCase)
      .Select(x => x.Command)
      .ToList();
  }

  /// <summary>
  /// "/name some arguments" where <c>name</c> is exactly a command (any letter case). Anything else, such as a
  /// path or a typo, is not a command and is sent to Claude as ordinary text.
  /// </summary>
  public static bool TryParse(IEnumerable<SlashCommand> all, string text, out SlashCommand command, out string args)
  {
    command = null!;
    args = "";
    text = text.Trim();
    if (text.Length < 2 || text[0] != '/') return false;

    int space = text.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
    var name = space < 0 ? text[1..] : text[1..space];
    var found = Dedupe(all).FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    if (found == null) return false;

    command = found;
    args = space < 0 ? "" : text[(space + 1)..].Trim();
    return true;
  }

  private static List<SlashCommand> Dedupe(IEnumerable<SlashCommand> all)
  {
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var list = new List<SlashCommand>();
    foreach (var c in all)
    {
      if (!string.IsNullOrWhiteSpace(c.Name) && seen.Add(c.Name)) list.Add(c);
    }
    return list;
  }
}

/// <summary>Reading the arguments after a command's name. No UI: unit tested.</summary>
internal static class SlashArgs
{
  /// <summary>"200k", "1m" or "150000" as a number of tokens.</summary>
  public static bool TryParseTokens(string text, out int tokens)
  {
    tokens = 0;
    text = text.Trim().Replace(",", "").Replace("_", "");
    if (text.Length == 0) return false;
    double factor = 1;
    var last = char.ToLowerInvariant(text[^1]);
    if (last == 'k') { factor = 1_000; text = text[..^1]; }
    else if (last == 'm') { factor = 1_000_000; text = text[..^1]; }
    if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) || number <= 0) return false;
    var value = Math.Round(number * factor);
    if (value > int.MaxValue) return false;
    tokens = (int)value;
    return true;
  }

  /// <summary>
  /// The one item the text names: an exact name, else the only name that starts with it, else the only
  /// name that contains it (letter case ignored). Null when nothing matches or the best match is ambiguous.
  /// </summary>
  public static T? PickByText<T>(IEnumerable<T> items, string text, Func<T, string> name) where T : class
  {
    text = text.Trim();
    if (text.Length == 0) return null;
    var list = items.ToList();
    foreach (Func<string, bool> test in new Func<string, bool>[]
    {
      n => n.Equals(text, StringComparison.OrdinalIgnoreCase),
      n => n.StartsWith(text, StringComparison.OrdinalIgnoreCase),
      n => n.Contains(text, StringComparison.OrdinalIgnoreCase),
    })
    {
      var hits = list.Where(i => test(name(i))).ToList();
      if (hits.Count == 1) return hits[0];
      if (hits.Count > 1) return null;
    }
    return null;
  }

  /// <summary>A title as a command name: "QC the alignments" becomes "qc-the-alignments".</summary>
  public static string Slug(string title)
  {
    var sb = new System.Text.StringBuilder();
    foreach (var ch in title.Trim())
    {
      if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
      else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
    }
    return sb.ToString().Trim('-');
  }
}

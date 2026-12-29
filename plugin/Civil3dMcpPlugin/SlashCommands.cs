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

  /// <summary>
  /// The values the popup offers for the next argument, given the arguments before it (trimmed, "" for the
  /// first). Empty when nothing is offered there, such as free text or a finished command. A value may contain
  /// spaces (a conversation title): it is matched against everything typed after the earlier arguments.
  /// </summary>
  public Func<string, IEnumerable<SlashChoice>>? Choices { get; init; }
}

/// <summary>One value the popup offers for an argument.</summary>
internal sealed record SlashChoice(string Value, string Description = "")
{
  /// <summary><see cref="SlashCommand.Choices"/> for a command with one argument: these values, made when the list shows.</summary>
  public static Func<string, IEnumerable<SlashChoice>> FirstArg(Func<IEnumerable<SlashChoice>> values) =>
    before => before.Length == 0 ? values() : Array.Empty<SlashChoice>();

  /// <summary><see cref="SlashCommand.Choices"/> for a command with one argument from a fixed list: "value" or "value|description".</summary>
  public static Func<string, IEnumerable<SlashChoice>> FirstArg(params string[] values) =>
    FirstArg(() => values.Select(v => v.Split('|', 2) is var p && p.Length == 2 ? new SlashChoice(p[0], p[1]) : new SlashChoice(v)));
}

/// <summary>
/// The argument being typed: it starts at <see cref="Start"/> in the arguments text, <see cref="Partial"/> is
/// what has been typed of it, and <see cref="Items"/> the offered values that match it.
/// </summary>
internal sealed record SlashCompletion(int Start, string Partial, List<SlashChoice> Items)
{
  /// <summary>The arguments with <paramref name="choice"/> in place of the partial value.</summary>
  public string ArgsWith(string args, SlashChoice choice) => args[..Start] + choice.Value;
}

/// <summary>One row of the popup: a command, or one of a command's argument values.</summary>
internal sealed record SlashRow(string Key, string Label, string Description, SlashCommand Command, SlashChoice? Choice)
{
  public static SlashRow For(SlashCommand c) =>
    new("cmd:" + c.Name, "/" + c.Name + (string.IsNullOrEmpty(c.ArgumentHint) ? "" : " " + c.ArgumentHint), c.Description, c, null);

  public static SlashRow For(SlashCommand c, SlashChoice choice) =>
    new("arg:" + choice.Value, choice.Value, choice.Description, c, choice);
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

  /// <summary>
  /// The text after "/name " as typed (leading spaces dropped, trailing ones kept: they mean a word is finished).
  /// Empty when there is no space after the name.
  /// </summary>
  public static string RawArgs(string text)
  {
    int space = text.IndexOfAny(new[] { ' ', '\t' });
    return space < 0 ? "" : text[(space + 1)..].TrimStart();
  }

  /// <summary>
  /// The values <paramref name="command"/> offers for the argument being typed in <paramref name="args"/>
  /// (from <see cref="RawArgs"/>), or null when it offers none there. The argument starts at the end of the
  /// text (after a space) or at a word start, tried from the last one back: the first place where the command
  /// offers values wins, so "on civ" in /skills matches skill names against "civ", while a multi-word title in
  /// /resume is matched as a whole. The values are filtered like command names; with nothing typed yet they
  /// keep the command's order.
  /// </summary>
  public static SlashCompletion? CompleteArgs(SlashCommand command, string args)
  {
    if (command.Choices == null) return null;

    var starts = new List<int>();
    if (args.Length == 0 || char.IsWhiteSpace(args[^1])) starts.Add(args.Length);
    for (int i = args.Length - 1; i >= 0; i--)
    {
      if (!char.IsWhiteSpace(args[i]) && (i == 0 || char.IsWhiteSpace(args[i - 1]))) starts.Add(i);
    }

    foreach (var start in starts)
    {
      List<SlashChoice> offered;
      try { offered = command.Choices(args[..start].Trim())?.ToList() ?? new List<SlashChoice>(); }
      catch { offered = new List<SlashChoice>(); }
      if (offered.Count == 0) continue;
      var partial = args[start..];
      return new SlashCompletion(start, partial, FilterChoices(offered, partial));
    }
    return null;
  }

  /// <summary>Exact value first, then values that start with the text, then values that contain it; ties keep their order.</summary>
  public static List<SlashChoice> FilterChoices(IEnumerable<SlashChoice> choices, string partial)
  {
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var unique = choices.Where(c => !string.IsNullOrWhiteSpace(c.Value) && seen.Add(c.Value)).ToList();
    if (partial.Length == 0) return unique;

    int Rank(SlashChoice c)
    {
      if (c.Value.Equals(partial, StringComparison.OrdinalIgnoreCase)) return 0;
      if (c.Value.StartsWith(partial, StringComparison.OrdinalIgnoreCase)) return 1;
      if (c.Value.Contains(partial, StringComparison.OrdinalIgnoreCase)) return 2;
      return -1;
    }

    return unique
      .Select(c => (Choice: c, Rank: Rank(c)))
      .Where(x => x.Rank >= 0)
      .OrderBy(x => x.Rank)   // stable: ties keep the command's order
      .Select(x => x.Choice)
      .ToList();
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

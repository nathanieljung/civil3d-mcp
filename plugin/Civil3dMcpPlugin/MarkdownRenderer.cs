using System.Text;
using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>What a piece of Markdown text is, so the conversation can pick its color and font.</summary>
internal enum MdKind
{
  Text, Heading, Code, InlineCode, CodePad, Link, Quote, QuoteBar, Rule, TableHeader, Table, Border, Muted, Label, TaskDone, TaskOpen,
}

/// <summary>
/// One styled piece of rendered Markdown. <see cref="Level"/> and <see cref="Hang"/> describe
/// the paragraph it's in (every run of a paragraph carries the same values): its nesting level,
/// and the marker text ("• ", "3. ", "│ ") that wrapped lines are indented past.
/// </summary>
internal readonly record struct MdRun(string Text, MdKind Kind = MdKind.Text, bool Bold = false, bool Italic = false,
  bool Strike = false, string? Url = null, float Scale = 1f, bool Shaded = false, int Level = 0, string? Hang = null,
  Syntax Syntax = Syntax.None)
{
  /// <summary>Drawn in the code font (code, tables and the box-drawing lines).</summary>
  public bool Mono => Kind is MdKind.Code or MdKind.InlineCode or MdKind.Table or MdKind.TableHeader or MdKind.Border or MdKind.Rule or MdKind.QuoteBar;

  /// <summary>Drawn in a symbol font (check boxes).</summary>
  public bool Symbol => Kind is MdKind.TaskDone or MdKind.TaskOpen;
}

/// <summary>
/// Renders the Markdown Claude writes into styled runs for the palette's RichTextBox:
/// ***bold italic***, **bold**, *italic*, ~~strike~~, `code`, [links](url), headings, bullet,
/// numbered and task lists, quotes, rules, fenced code blocks (one shaded block, with its
/// language) and pipe tables (a bordered grid in the code font, or one card per row when the
/// table is too wide for the palette). Markers are removed; everything else is kept as written.
/// Unfinished markup (while a reply streams in) is shown as plain text until it is closed.
/// Pure text work, so it is unit tested.
/// </summary>
internal static partial class MarkdownRenderer
{
  /// <summary>Code block lines are padded to the longest line, up to this, so the shading forms a block.</summary>
  private const int MaxCodePad = 72;

  /// <summary>A thin empty line (a third of the text height) around code blocks, so their frame has room.</summary>
  private static readonly MdRun Spacer = new(" ", MdKind.Muted, Scale: 0.35f);

  private static readonly Regex Fence = new(@"^\s*(```|~~~)\s*([\w#+.-]*)");
  private static readonly Regex HeadingLine = new(@"^(#{1,6})\s+(.*?)\s*#*\s*$");
  private static readonly Regex TaskLine = new(@"^(\s*)[-*+]\s+\[([ xX])\]\s+(.*)$");
  private static readonly Regex BulletLine = new(@"^(\s*)[-*+]\s+(.*)$");
  private static readonly Regex NumberLine = new(@"^(\s*)(\d{1,3})[.)]\s+(.*)$");
  private static readonly Regex RuleLine = new(@"^\s*([-*_])(\s*\1){2,}\s*$");
  // One or more dashes per column (":-:" is valid); a pipe is required, so a "---" rule isn't a separator
  private static readonly Regex TableSeparator = new(@"^\s*(\|\s*:?-+:?\s*)+\|?\s*$|^\s*:?-+:?\s*(\|\s*:?-+:?\s*)+\|?\s*$");

  // Inline: code first (its content isn't parsed), then links, bold italic, bold, strike, italic
  private static readonly Regex Inline = new(
    @"(?<code>`+)(?<codetext>.+?)\k<code>" +
    @"|\[(?<linktext>[^\]\n]+)\]\((?<url>[^)\s]+)\)" +
    @"|\*\*\*(?<bolditalic>[^*\n](?:.*?[^*\n])?)\*\*\*" +
    @"|(?<![\w])___(?<bolditalic2>[^_\n](?:.*?[^_\n])?)___(?![\w])" +
    @"|\*\*(?<bold>[^*\n](?:.*?[^*\n])?)\*\*" +
    @"|(?<![\w])__(?<bold2>[^_\n](?:.*?[^_\n])?)__(?![\w])" +
    @"|~~(?<strike>[^~\n]+?)~~" +
    @"|(?<![\w*])\*(?<italic>[^*\s](?:[^*\n]*?[^*\s])?)\*(?![\w*])" +
    @"|(?<![\w])_(?<italic2>[^_\s](?:[^_\n]*?[^_\s])?)_(?![\w])",
    RegexOptions.CultureInvariant);

  /// <summary>
  /// Render <paramref name="markdown"/> (any line endings) into runs; the text has no trailing
  /// newline. <paramref name="width"/> is how many code-font characters fit across the palette:
  /// wider tables become one card per row, and longer code lines wrap inside their block.
  /// </summary>
  public static List<MdRun> Render(string markdown, int width = 60)
  {
    var runs = new List<MdRun>();
    var lines = markdown.Replace("\r\n", "\n").Split('\n');
    bool first = true;
    void NewLine() { if (!first) runs.Add(new MdRun("\n")); first = false; }

    for (int i = 0; i < lines.Length; i++)
    {
      var line = lines[i];

      // Fenced code block: everything up to the closing fence, as written, as one shaded block
      var fence = Fence.Match(line);
      if (fence.Success)
      {
        var marker = fence.Groups[1].Value;
        int end = i + 1;
        while (end < lines.Length && !lines[end].TrimStart().StartsWith(marker, StringComparison.Ordinal)) end++;
        var code = lines.Skip(i + 1).Take(end - i - 1).Select(l => l.Replace("\t", "    ")).ToList();
        if (code.Count == 0) code.Add("");
        var tag = fence.Groups[2].Value;
        var language = LanguageName(tag);
        if (language != null) { NewLine(); runs.Add(new MdRun(language, MdKind.Muted, Scale: 0.85f)); }
        // A thin spacer line above (and below) the block: room for its frame's padding
        NewLine();
        runs.Add(Spacer);
        // Wrap long lines ourselves, inside the block: left to the RichTextBox they wrapped to the
        // left edge, outside the shading. A space of padding each side; every line as wide as the widest.
        // Lines are highlighted before they're wrapped, so a string or comment keeps its color.
        int available = Math.Max(16, Math.Min(MaxCodePad, width - 3));
        bool inComment = false;
        var pieces = new List<(string Line, string Prefix, int Start, int Length, List<SyntaxHighlighter.Token> Tokens)>();
        foreach (var codeLine in code)
        {
          var tokens = SyntaxHighlighter.Tokenize(codeLine, tag, ref inComment);
          foreach (var (prefix, start, length) in WrapCode(codeLine, available)) pieces.Add((codeLine, prefix, start, length, tokens));
        }
        int padTo = pieces.Max(x => x.Prefix.Length + x.Length) + 1;
        foreach (var piece in pieces)
        {
          NewLine();
          runs.Add(new MdRun(" " + piece.Prefix, MdKind.Code, Shaded: true, Level: 1));
          runs.AddRange(CodeRuns(piece.Line, piece.Start, piece.Length, piece.Tokens));
          runs.Add(new MdRun(new string(' ', padTo - piece.Prefix.Length - piece.Length), MdKind.Code, Shaded: true, Level: 1));
        }
        NewLine();
        runs.Add(Spacer);
        i = end;   // skip the closing fence (or run to the end while it streams)
        continue;
      }

      // Pipe table: a header row, a separator row, then rows
      if (line.Contains('|') && i + 1 < lines.Length && TableSeparator.IsMatch(lines[i + 1]) && lines[i + 1].Contains('-'))
      {
        int end = i + 2;
        while (end < lines.Length && lines[end].Contains('|') && lines[end].Trim().Length > 0) end++;
        var rows = new List<string[]> { Cells(line) };
        for (int j = i + 2; j < end; j++) rows.Add(Cells(lines[j]));
        NewLine();
        runs.AddRange(Table(rows, Alignments(lines[i + 1]), width));
        i = end - 1;
        continue;
      }

      NewLine();
      if (line.Trim().Length == 0) continue;

      if (RuleLine.IsMatch(line)) { runs.Add(new MdRun(new string('─', 28), MdKind.Rule)); continue; }

      var heading = HeadingLine.Match(line);
      if (heading.Success)
      {
        int level = heading.Groups[1].Length;
        float scale = level == 1 ? 1.35f : level == 2 ? 1.18f : level == 3 ? 1.05f : 1f;
        foreach (var r in Spans(heading.Groups[2].Value))
          runs.Add(r with { Kind = r.Kind == MdKind.Text ? MdKind.Heading : r.Kind, Bold = true, Scale = scale });
        continue;
      }

      if (line.TrimStart().StartsWith('>'))
      {
        var quote = line.TrimStart().TrimStart('>').TrimStart();
        runs.Add(new MdRun("│ ", MdKind.QuoteBar, Hang: "│ "));
        foreach (var r in Spans(quote))
          runs.Add(r with { Kind = r.Kind == MdKind.Text ? MdKind.Quote : r.Kind, Italic = true, Hang = "│ " });
        continue;
      }

      var task = TaskLine.Match(line);
      if (task.Success)
      {
        bool done = task.Groups[2].Value != " ";
        int level = Level(task.Groups[1].Value);
        const string hang = "☐ ";
        runs.Add(new MdRun(done ? "☑ " : "☐ ", done ? MdKind.TaskDone : MdKind.TaskOpen, Level: level, Hang: hang));
        foreach (var r in Spans(task.Groups[3].Value)) runs.Add(r with { Level = level, Hang = hang });
        continue;
      }

      var bullet = BulletLine.Match(line);
      if (bullet.Success)
      {
        int level = Level(bullet.Groups[1].Value);
        var mark = level % 2 == 0 ? "• " : "◦ ";
        runs.Add(new MdRun(mark, Level: level, Hang: mark));
        foreach (var r in Spans(bullet.Groups[2].Value)) runs.Add(r with { Level = level, Hang = mark });
        continue;
      }

      var number = NumberLine.Match(line);
      if (number.Success)
      {
        int level = Level(number.Groups[1].Value);
        var mark = number.Groups[2].Value + ". ";
        runs.Add(new MdRun(mark, Level: level, Hang: mark));
        foreach (var r in Spans(number.Groups[3].Value)) runs.Add(r with { Level = level, Hang = mark });
        continue;
      }

      runs.AddRange(Spans(line));
    }
    return Merge(runs);
  }

  /// <summary>Whether the text has a pipe table (whose layout depends on the palette's width).</summary>
  public static bool HasTable(string markdown)
  {
    var lines = markdown.Replace("\r\n", "\n").Split('\n');
    for (int i = 0; i + 1 < lines.Length; i++)
      if (lines[i].Contains('|') && lines[i + 1].Contains('-') && TableSeparator.IsMatch(lines[i + 1])) return true;
    return false;
  }

  /// <summary>Whether redrawing at another width changes the text's layout (tables and code blocks).</summary>
  public static bool DependsOnWidth(string markdown) => HasTable(markdown) || markdown.Contains("```") || markdown.Contains("~~~");

  /// <summary>
  /// One code line as lines of at most <paramref name="available"/> characters, breaking after a
  /// space or punctuation where possible; continuation lines are indented past the line's own indent.
  /// </summary>
  /// <summary>
  /// Where to wrap one code line: pieces of at most <paramref name="available"/> characters, each
  /// a range of the line plus an indent to show before it (continuation lines are indented past the
  /// line's own indent). Breaks after a space or punctuation where possible.
  /// </summary>
  private static IEnumerable<(string Prefix, int Start, int Length)> WrapCode(string line, int available)
  {
    if (line.Length <= available) { yield return ("", 0, line.Length); yield break; }
    int indent = line.Length - line.TrimStart().Length;
    var continuation = new string(' ', Math.Min(indent + 4, available / 2));
    int pos = 0;
    bool first = true;
    while (pos < line.Length)
    {
      int room = first ? available : available - continuation.Length;
      var prefix = first ? "" : continuation;
      if (line.Length - pos <= room) { yield return (prefix, pos, line.Length - pos); yield break; }
      int cut = line.LastIndexOfAny(new[] { ' ', ',', ';', '(', '.', '=' }, pos + room - 1, room);
      if (cut - pos < room / 2) cut = pos + room - 1;   // nothing sensible to break at: hard break
      int length = cut + 1 - pos;
      while (length > 0 && line[pos + length - 1] == ' ') length--;
      yield return (prefix, pos, length);
      pos = cut + 1;
      while (pos < line.Length && line[pos] == ' ') pos++;
      first = false;
    }
  }

  /// <summary>Runs for part of a code line, colored by its tokens.</summary>
  private static IEnumerable<MdRun> CodeRuns(string line, int start, int length, List<SyntaxHighlighter.Token> tokens)
  {
    int at = start, end = start + length;
    foreach (var token in tokens.OrderBy(t => t.Start))
    {
      int ts = Math.Max(token.Start, start), te = Math.Min(token.Start + token.Length, end);
      if (te <= ts) continue;
      if (ts > at) yield return new MdRun(line[at..ts], MdKind.Code, Shaded: true, Level: 1);
      yield return new MdRun(line[ts..te], MdKind.Code, Shaded: true, Level: 1, Syntax: token.Kind);
      at = te;
    }
    if (at < end) yield return new MdRun(line[at..end], MdKind.Code, Shaded: true, Level: 1);
  }

  /// <summary>The text without markup, for places drawn in one style (e.g. progress notes).</summary>
  public static string ToPlain(string markdown) =>
    string.Concat(Render(markdown, int.MaxValue).Where(r => r.Kind != MdKind.CodePad).Select(r => r.Text))
      .Replace('\v', '\n').Replace(" \n", "\n");

  /// <summary>Inline markup within one line.</summary>
  public static List<MdRun> Spans(string text)
  {
    var runs = new List<MdRun>();
    int at = 0;
    foreach (Match m in Inline.Matches(text))
    {
      if (m.Index > at) runs.Add(new MdRun(text[at..m.Index]));
      if (m.Groups["codetext"].Success)
      {
        // A space of shaded padding each side (in the UI font, as its own run so it never changes
        // the code's font); the palette draws a rounded border around the three
        runs.Add(new MdRun(" ", MdKind.CodePad, Shaded: true));
        runs.Add(new MdRun(m.Groups["codetext"].Value, MdKind.InlineCode, Shaded: true));
        runs.Add(new MdRun(" ", MdKind.CodePad, Shaded: true));
      }
      else if (m.Groups["linktext"].Success) runs.Add(new MdRun(m.Groups["linktext"].Value, MdKind.Link, Url: m.Groups["url"].Value));
      else if (m.Groups["bolditalic"].Success || m.Groups["bolditalic2"].Success)
        runs.AddRange(Spans(Group(m, "bolditalic", "bolditalic2")).Select(r => r with { Bold = true, Italic = true }));
      else if (m.Groups["bold"].Success || m.Groups["bold2"].Success)
        runs.AddRange(Spans(Group(m, "bold", "bold2")).Select(r => r with { Bold = true }));
      else if (m.Groups["strike"].Success) runs.AddRange(Spans(m.Groups["strike"].Value).Select(r => r with { Strike = true }));
      else runs.AddRange(Spans(Group(m, "italic", "italic2")).Select(r => r with { Italic = true }));
      at = m.Index + m.Length;
    }
    if (at < text.Length) runs.Add(new MdRun(text[at..]));
    return runs;
  }

  private static string Group(Match m, string a, string b) => m.Groups[a].Success ? m.Groups[a].Value : m.Groups[b].Value;

  /// <summary>List nesting from leading spaces (Markdown nests by 2-4 spaces).</summary>
  private static int Level(string leading) => Math.Min(3, leading.Replace("\t", "    ").Length / 2);

  /// <summary>A readable name for a code block's language tag ("csharp" → "C#"), or null for none.</summary>
  private static string? LanguageName(string tag) => tag.ToLowerInvariant() switch
  {
    "" => null,
    "cs" or "csharp" or "c#" => "C#",
    "js" or "javascript" => "JavaScript",
    "ts" or "typescript" => "TypeScript",
    "py" or "python" => "Python",
    "ps" or "ps1" or "powershell" => "PowerShell",
    "sh" or "bash" or "shell" => "Shell",
    "json" => "JSON",
    "xml" => "XML",
    "sql" => "SQL",
    "lisp" or "autolisp" or "lsp" => "AutoLISP",
    "text" or "txt" or "plaintext" => null,
    var other => other,
  };

  private static string[] Cells(string row)
  {
    var t = row.Trim();
    if (t.StartsWith('|')) t = t[1..];
    if (t.EndsWith('|') && !t.EndsWith("\\|")) t = t[..^1];
    return t.Split('|').Select(c => ToPlainInline(c.Trim())).ToArray();
  }

  private static string ToPlainInline(string text) => string.Concat(Spans(text).Select(r => r.Text));

  /// <summary>'l', 'c' or 'r' per column, from the separator row (:--, :-:, --:).</summary>
  private static char[] Alignments(string separator) =>
    Cells(separator).Select(c => c.StartsWith(':') && c.EndsWith(':') ? 'c' : c.EndsWith(':') ? 'r' : 'l').ToArray();

  /// <summary>
  /// A bordered grid in the code font: a shaded bold header, then rows. Cells and borders are
  /// separate runs, so the RichTextBox never carries a box-drawing font switch into the text.
  /// Too wide for the palette: one card per row instead (first cell bold, then "Header: value").
  /// </summary>
  private static IEnumerable<MdRun> Table(List<string[]> rows, char[] align, int maxWidth)
  {
    int columns = rows.Max(r => r.Length);
    var widths = new int[columns];
    foreach (var row in rows)
      for (int c = 0; c < row.Length; c++) widths[c] = Math.Max(widths[c], row[c].Length);
    string Cell(string[] row, int c) => c < row.Length ? row[c] : "";

    int total = widths.Sum() + columns * 3 + 1;
    if (total > maxWidth && columns > 1 && rows.Count > 1)
    {
      // Cards: easier to read than a wrapped grid in a narrow palette. Each card is one paragraph
      // (fields on soft line breaks, \v), so every line after the first lines up past its marker.
      // A short first column (row numbers, IDs) becomes a list marker ("1. Problem: …"); a longer
      // one is the card's bold title with the fields indented under it. A blank line between cards.
      var header = rows[0];
      var body = rows.Skip(1).ToList();
      bool markers = body.All(r => Cell(r, 0).Length is > 0 and <= 4);
      bool firstCard = true;
      foreach (var row in body)
      {
        if (!firstCard) yield return new MdRun("\n\n");
        firstCard = false;
        var first = Cell(row, 0);
        var hang = markers ? first + (first.All(char.IsDigit) ? ". " : "  ") : "    ";
        bool firstField = true;
        if (markers) yield return new MdRun(hang, Hang: hang);
        else { yield return new MdRun(first, Bold: true, Hang: hang); firstField = false; }
        for (int c = 1; c < columns; c++)
        {
          if (!firstField) yield return new MdRun("\v", Hang: hang);
          firstField = false;
          var label = Cell(header, c).Length > 0 ? Cell(header, c) : $"Column {c + 1}";
          yield return new MdRun(label + ": ", MdKind.Label, Bold: true, Hang: hang);
          yield return new MdRun(Cell(row, c), Hang: hang);
        }
      }
      yield break;
    }

    string Pad(string cell, int c)
    {
      var a = c < align.Length ? align[c] : 'l';
      int pad = widths[c] - cell.Length;
      return " " + (a == 'r' ? new string(' ', pad) + cell
                  : a == 'c' ? new string(' ', pad / 2) + cell + new string(' ', pad - pad / 2)
                  : cell + new string(' ', pad)) + " ";
    }
    IEnumerable<MdRun> Line(string[] row, bool header)
    {
      for (int c = 0; c < columns; c++)
      {
        if (c > 0) yield return new MdRun("│", MdKind.Border, Shaded: header);
        yield return new MdRun(Pad(Cell(row, c), c), header ? MdKind.TableHeader : MdKind.Table, Bold: header, Shaded: header);
      }
    }

    // The shaded bold header sets it apart; a ─┼─ rule line falls back to a taller font and left a gap
    foreach (var r in Line(rows[0], header: true)) yield return r;
    foreach (var row in rows.Skip(1))
    {
      yield return new MdRun("\n");
      foreach (var r in Line(row, header: false)) yield return r;
    }
  }

  /// <summary>Join neighbors with the same style (fewer RichTextBox insertions).</summary>
  private static List<MdRun> Merge(List<MdRun> runs)
  {
    var merged = new List<MdRun>(runs.Count);
    foreach (var r in runs)
    {
      if (r.Text.Length == 0) continue;
      // Box-drawing runs stay separate (see Table); newlines join only plain text
      if (merged.Count > 0 && merged[^1] is var last && last with { Text = "" } == r with { Text = "" } &&
          r.Kind is not (MdKind.Border or MdKind.Rule or MdKind.QuoteBar or MdKind.CodePad))
        merged[^1] = last with { Text = last.Text + r.Text };
      else merged.Add(r);
    }
    return merged;
  }
}

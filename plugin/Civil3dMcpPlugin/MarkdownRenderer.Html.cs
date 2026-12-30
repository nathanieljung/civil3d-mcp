using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>
/// The same Markdown as <see cref="Render"/>, as HTML for the WebView2 conversation
/// (docs/features/faster-palette-ui.md, phase 2). It uses the same line rules and inline
/// pattern, so both views read Claude's text the same way, but draws with real HTML: tables
/// are tables, code blocks are <c>pre</c> blocks that wrap and scroll, lists hang their
/// markers. All text is HTML-encoded; only http and https links become links (the page
/// sends clicks on them back to C#, which opens the browser). Pure text work, unit tested.
/// </summary>
internal static partial class MarkdownRenderer
{
  /// <summary>Render <paramref name="markdown"/> as an HTML fragment (no surrounding element).</summary>
  public static string RenderHtml(string markdown)
  {
    var html = new StringBuilder();
    var lines = markdown.Replace("\r\n", "\n").Split('\n');
    var paragraph = new List<string>();
    var quote = new List<string>();

    void FlushParagraph()
    {
      if (paragraph.Count == 0) return;
      html.Append("<p>").Append(string.Join("<br>", paragraph.Select(InlineHtml))).Append("</p>");
      paragraph.Clear();
    }
    void FlushQuote()
    {
      if (quote.Count == 0) return;
      html.Append("<blockquote>").Append(string.Join("<br>", quote.Select(InlineHtml))).Append("</blockquote>");
      quote.Clear();
    }
    void Flush() { FlushParagraph(); FlushQuote(); }

    for (int i = 0; i < lines.Length; i++)
    {
      var line = lines[i];

      var fence = Fence.Match(line);
      if (fence.Success)
      {
        Flush();
        var marker = fence.Groups[1].Value;
        int end = i + 1;
        while (end < lines.Length && !lines[end].TrimStart().StartsWith(marker, StringComparison.Ordinal)) end++;
        var tag = fence.Groups[2].Value;
        html.Append("<div class=\"code\"><button class=\"copy\" type=\"button\">Copy</button>");
        if (LanguageName(tag) is { } language) html.Append("<div class=\"lang\">").Append(Encode(language)).Append("</div>");
        html.Append("<pre><code>");
        bool inComment = false;
        for (int j = i + 1; j < end; j++)
        {
          if (j > i + 1) html.Append('\n');
          var codeLine = lines[j].Replace("\t", "    ");
          html.Append(CodeHtml(codeLine, SyntaxHighlighter.Tokenize(codeLine, tag, ref inComment)));
        }
        html.Append("</code></pre></div>");
        i = end;   // skip the closing fence (or run to the end while it streams)
        continue;
      }

      if (line.Contains('|') && i + 1 < lines.Length && TableSeparator.IsMatch(lines[i + 1]) && lines[i + 1].Contains('-'))
      {
        Flush();
        int end = i + 2;
        while (end < lines.Length && lines[end].Contains('|') && lines[end].Trim().Length > 0) end++;
        html.Append(TableHtml(line, lines[i + 1], lines.Skip(i + 2).Take(end - i - 2).ToList()));
        i = end - 1;
        continue;
      }

      if (line.Trim().Length == 0) { Flush(); continue; }

      if (RuleLine.IsMatch(line)) { Flush(); html.Append("<hr>"); continue; }

      var heading = HeadingLine.Match(line);
      if (heading.Success)
      {
        Flush();
        int level = heading.Groups[1].Length;
        html.Append($"<div class=\"h h{level}\">").Append(InlineHtml(heading.Groups[2].Value)).Append("</div>");
        continue;
      }

      if (line.TrimStart().StartsWith('>'))
      {
        FlushParagraph();
        quote.Add(line.TrimStart().TrimStart('>').TrimStart());
        continue;
      }
      FlushQuote();

      var task = TaskLine.Match(line);
      if (task.Success)
      {
        FlushParagraph();
        bool done = task.Groups[2].Value != " ";
        Item(Level(task.Groups[1].Value), done ? "☑" : "☐", done ? "mk task done" : "mk task", task.Groups[3].Value);
        continue;
      }

      var bullet = BulletLine.Match(line);
      if (bullet.Success)
      {
        FlushParagraph();
        int level = Level(bullet.Groups[1].Value);
        Item(level, level % 2 == 0 ? "•" : "◦", "mk", bullet.Groups[2].Value);
        continue;
      }

      var number = NumberLine.Match(line);
      if (number.Success)
      {
        FlushParagraph();
        Item(Level(number.Groups[1].Value), number.Groups[2].Value + ".", "mk num", number.Groups[3].Value);
        continue;
      }

      paragraph.Add(line);
    }
    Flush();
    return html.ToString();

    // A list item: marker and text side by side, so wrapped lines line up with the text
    void Item(int level, string mark, string markClass, string text) =>
      html.Append($"<div class=\"li\" style=\"--lvl:{level}\"><span class=\"{markClass}\">{Encode(mark)}</span><span>")
          .Append(InlineHtml(text)).Append("</span></div>");
  }

  /// <summary>Inline markup within one line, as HTML (the same pattern as <see cref="Spans"/>).</summary>
  public static string InlineHtml(string text)
  {
    var html = new StringBuilder();
    int at = 0;
    foreach (Match m in Inline.Matches(text))
    {
      if (m.Index > at) html.Append(Encode(text[at..m.Index]));
      if (m.Groups["codetext"].Success) html.Append("<code>").Append(Encode(m.Groups["codetext"].Value)).Append("</code>");
      else if (m.Groups["linktext"].Success)
      {
        var url = m.Groups["url"].Value;
        var label = InlineHtml(m.Groups["linktext"].Value);
        html.Append(IsWebUrl(url)
          ? $"<a href=\"{Encode(url)}\" title=\"{Encode(url)}\">{label}</a>"
          : $"<span class=\"badlink\" title=\"{Encode(url)}\">{label}</span>");
      }
      else if (m.Groups["bolditalic"].Success || m.Groups["bolditalic2"].Success)
        html.Append("<b><i>").Append(InlineHtml(Group(m, "bolditalic", "bolditalic2"))).Append("</i></b>");
      else if (m.Groups["bold"].Success || m.Groups["bold2"].Success)
        html.Append("<b>").Append(InlineHtml(Group(m, "bold", "bold2"))).Append("</b>");
      else if (m.Groups["strike"].Success) html.Append("<s>").Append(InlineHtml(m.Groups["strike"].Value)).Append("</s>");
      else html.Append("<i>").Append(InlineHtml(Group(m, "italic", "italic2"))).Append("</i>");
      at = m.Index + m.Length;
    }
    if (at < text.Length) html.Append(Encode(text[at..]));
    return html.ToString();
  }

  /// <summary>HTML-encode text for an element or a quoted attribute.</summary>
  public static string Encode(string text) => WebUtility.HtmlEncode(text);

  public static bool IsWebUrl(string url) =>
    Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

  private static string CodeHtml(string line, List<SyntaxHighlighter.Token> tokens)
  {
    var html = new StringBuilder();
    int at = 0;
    foreach (var token in tokens.OrderBy(t => t.Start))
    {
      int ts = Math.Max(token.Start, at), te = Math.Min(token.Start + token.Length, line.Length);
      if (te <= ts) continue;
      if (ts > at) html.Append(Encode(line[at..ts]));
      html.Append($"<span class=\"sx-{token.Kind.ToString().ToLowerInvariant()}\">").Append(Encode(line[ts..te])).Append("</span>");
      at = te;
    }
    if (at < line.Length) html.Append(Encode(line[at..]));
    return html.ToString();
  }

  private static string TableHtml(string header, string separator, List<string> rows)
  {
    var align = Alignments(separator);
    string Cell(string tag, string cell, int c)
    {
      var a = c < align.Length ? align[c] : 'l';
      var cls = a == 'r' ? " class=\"r\"" : a == 'c' ? " class=\"c\"" : "";
      return $"<{tag}{cls}>{InlineHtml(cell)}</{tag}>";
    }
    var heads = RawCells(header);
    int columns = Math.Max(heads.Length, rows.Count == 0 ? 0 : rows.Max(r => RawCells(r).Length));
    var html = new StringBuilder("<div class=\"table\"><table><thead><tr>");
    for (int c = 0; c < columns; c++) html.Append(Cell("th", c < heads.Length ? heads[c] : "", c));
    html.Append("</tr></thead><tbody>");
    foreach (var row in rows)
    {
      var cells = RawCells(row);
      html.Append("<tr>");
      for (int c = 0; c < columns; c++) html.Append(Cell("td", c < cells.Length ? cells[c] : "", c));
      html.Append("</tr>");
    }
    return html.Append("</tbody></table></div>").ToString();
  }

  /// <summary>A row's cells with their inline markup kept (<see cref="Cells"/> strips it).</summary>
  private static string[] RawCells(string row)
  {
    var t = row.Trim();
    if (t.StartsWith('|')) t = t[1..];
    if (t.EndsWith('|') && !t.EndsWith("\\|")) t = t[..^1];
    return t.Split('|').Select(c => c.Trim()).ToArray();
  }
}

using System.Drawing;
using System.Globalization;
using System.Text;

namespace Civil3DMcpPlugin;

/// <summary>One piece of formatted text for <see cref="RtfFragment.Build"/>. Indents are in twips.</summary>
internal readonly record struct RtfRun(string Text, Color Color, Color Back, string Font, float Points,
  bool Bold = false, bool Italic = false, bool Underline = false, bool Strike = false, int IndentTwips = 0, int HangTwips = 0);

/// <summary>
/// Formatted runs as one RTF fragment, so a turn of the conversation is inserted with one
/// <c>SelectedRtf</c> instead of half a dozen RichEdit calls per run (each a round trip that
/// costs far more than building the text). No UI: unit tested.
///
/// Every run states all of its character formatting, so nothing depends on what the fragment is
/// inserted next to. A paragraph takes the indents of the last run with text in it (leading
/// newlines end the previous paragraph and don't count), the same rule the per-run path follows.
/// </summary>
internal static class RtfFragment
{
  public static string Build(IReadOnlyList<RtfRun> runs)
  {
    var fonts = new List<string>();
    var colors = new List<Color>();
    int FontIndex(string f) { int i = fonts.IndexOf(f); if (i < 0) { fonts.Add(f); i = fonts.Count - 1; } return i; }
    int ColorIndex(Color c)
    {
      int i = colors.FindIndex(x => x.R == c.R && x.G == c.G && x.B == c.B);
      if (i < 0) { colors.Add(c); i = colors.Count - 1; }
      return i + 1;   // entry 0 is "auto"
    }

    // Each paragraph's indents: from the last run with text in it
    var paragraphs = new List<(int Indent, int Hang)> { (0, 0) };
    foreach (var run in runs)
    {
      int lead = 0;
      while (lead < run.Text.Length && run.Text[lead] == '\n') lead++;
      for (int i = 0; i < lead; i++) paragraphs.Add((0, 0));
      for (int i = lead; i < run.Text.Length; i++)
      {
        paragraphs[^1] = (run.IndentTwips, run.HangTwips);
        if (run.Text[i] == '\n') paragraphs.Add((0, 0));
      }
    }
    // A paragraph opened by a run's trailing newline belongs to the next run with text (or none)
    // and was filled above when that run came; the default (0, 0) stays for an empty last line.

    var body = new StringBuilder();
    int paragraph = 0;
    void StartParagraph()
    {
      var (indent, hang) = paragraphs[paragraph];
      body.Append(@"\pard\li").Append(indent + hang).Append(@"\fi").Append(-hang).Append(' ');
    }
    StartParagraph();

    foreach (var run in runs)
    {
      if (run.Text.Length == 0) continue;
      body.Append(@"\f").Append(FontIndex(run.Font))
          .Append(@"\fs").Append(HalfPoints(run.Points))
          .Append(@"\cf").Append(ColorIndex(run.Color))
          .Append(@"\highlight").Append(ColorIndex(run.Back))
          .Append(run.Bold ? @"\b" : @"\b0")
          .Append(run.Italic ? @"\i" : @"\i0")
          .Append(run.Underline ? @"\ul" : @"\ulnone")
          .Append(run.Strike ? @"\strike" : @"\strike0")
          .Append(' ');
      foreach (var ch in run.Text)
      {
        switch (ch)
        {
          case '\n':
            body.Append(@"\par").Append('\n');
            paragraph++;
            StartParagraph();
            // \pard resets paragraph formatting only; character formatting carries on
            break;
          case '\r': break;
          case '\t': body.Append(@"\tab "); break;
          case '\\' or '{' or '}': body.Append('\\').Append(ch); break;
          default:
            if (ch > 127) body.Append(@"\u").Append((int)(short)ch).Append('?');
            else body.Append(ch);
            break;
        }
      }
    }

    var rtf = new StringBuilder(body.Length + 256);
    rtf.Append(@"{\rtf1\ansi\deff0{\fonttbl");
    for (int i = 0; i < fonts.Count; i++) rtf.Append(@"{\f").Append(i).Append(@"\fnil ").Append(Escape(fonts[i])).Append(";}");
    rtf.Append(@"}{\colortbl ;");
    foreach (var c in colors) rtf.Append(@"\red").Append(c.R).Append(@"\green").Append(c.G).Append(@"\blue").Append(c.B).Append(';');
    rtf.Append('}').Append(body).Append('}');
    return rtf.ToString();
  }

  /// <summary>Points as RTF half-points (\fs), the nearest RTF can say.</summary>
  public static int HalfPoints(float points) => Math.Max(1, (int)Math.Round(points * 2, MidpointRounding.AwayFromZero));

  /// <summary>
  /// Pixels (at <paramref name="dpi"/>) as twips, truncated the way RichTextBox converts
  /// SelectionIndent and SelectionHangingIndent, so both paths indent alike.
  /// </summary>
  public static int Twips(int pixels, float dpi) => (int)(pixels / (double)dpi * 72.0 * 20.0);

  private static string Escape(string name)
  {
    var sb = new StringBuilder();
    foreach (var ch in name)
    {
      if (ch is '\\' or '{' or '}' or ';') continue;
      if (ch > 127) sb.Append(@"\u").Append(((int)(short)ch).ToString(CultureInfo.InvariantCulture)).Append('?');
      else sb.Append(ch);
    }
    return sb.ToString();
  }
}

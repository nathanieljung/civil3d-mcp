using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Civil3DMcpPlugin;

/// <summary>
/// Rewrites a RichTextBox's RTF for a new theme: its color table, the UI font in its font
/// table, and font sizes. Text and formatting (bold, italic, links) stay as they are.
/// Pure string work, so it is unit tested.
/// </summary>
internal static class RtfTheme
{
  private static readonly Regex ColorEntry = new(@"\\red(\d+)\\green(\d+)\\blue(\d+)", RegexOptions.CultureInvariant);
  private static readonly Regex FontSizeWord = new(@"\\fs(\d+)(?![0-9])", RegexOptions.CultureInvariant);

  /// <param name="map">Old color (RGB, no alpha) to new color.</param>
  public static string Remap(string rtf, IReadOnlyDictionary<int, Color> map, string oldFont, string newFont, float oldSize, float newSize)
  {
    rtf = RewriteGroup(rtf, "{\\colortbl", table => ColorEntry.Replace(table, m =>
    {
      int rgb = (int.Parse(m.Groups[1].Value) << 16) | (int.Parse(m.Groups[2].Value) << 8) | int.Parse(m.Groups[3].Value);
      return map.TryGetValue(rgb, out var c) ? $"\\red{c.R}\\green{c.G}\\blue{c.B}" : m.Value;
    }));

    if (!string.Equals(oldFont, newFont, StringComparison.OrdinalIgnoreCase))
      rtf = RewriteGroup(rtf, "{\\fonttbl", table => table.Replace(" " + oldFont + ";", " " + newFont + ";"));

    if (Math.Abs(oldSize - newSize) > 0.01f)
    {
      // Sizes are in half-points; scale every one so relative sizes are kept
      double ratio = newSize / oldSize;
      rtf = FontSizeWord.Replace(rtf, m => "\\fs" + Math.Max(2, (int)Math.Round(int.Parse(m.Groups[1].Value) * ratio)).ToString(CultureInfo.InvariantCulture));
    }
    return rtf;
  }

  /// <summary>Apply <paramref name="rewrite"/> to the RTF group that starts with <paramref name="opener"/> (braces balanced).</summary>
  private static string RewriteGroup(string rtf, string opener, Func<string, string> rewrite)
  {
    int start = rtf.IndexOf(opener, StringComparison.Ordinal);
    if (start < 0) return rtf;
    int depth = 0, end = -1;
    for (int i = start; i < rtf.Length; i++)
    {
      if (rtf[i] == '\\') { i++; continue; }   // skip escaped characters such as \{
      if (rtf[i] == '{') depth++;
      else if (rtf[i] == '}' && --depth == 0) { end = i; break; }
    }
    if (end < 0) return rtf;
    var sb = new StringBuilder(rtf.Length);
    sb.Append(rtf, 0, start);
    sb.Append(rewrite(rtf.Substring(start, end - start + 1)));
    sb.Append(rtf, end + 1, rtf.Length - end - 1);
    return sb.ToString();
  }
}

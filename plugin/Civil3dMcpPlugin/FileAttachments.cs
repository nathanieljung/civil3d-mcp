using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Civil3DMcpPlugin;

internal enum AttachKind { Image, Pdf, Text, Spreadsheet }

/// <summary>
/// A file ready to go with the next message: its content blocks for Claude Code's stream-json user message,
/// how big they are (base64 or text characters), and a line for the chip ("PDF, 12 pages, about 19k tokens").
/// </summary>
internal sealed record Attachment(string Path, AttachKind Kind, long Bytes, IReadOnlyList<JsonObject> Blocks, long Chars, string Summary)
{
  public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// Files the user attaches to a message (docs/features/file-uploads.md): which types go and how, the limits, text
/// decoding and .xlsx to CSV. Images go as image blocks, PDFs as base64 documents, text and spreadsheets as text
/// documents titled with the file name. Pure work on bytes, unit tested; the palette side is FileAttachFeature.
/// </summary>
internal static class FileAttachments
{
  /// <summary>
  /// All attachments of one message, in base64 or text characters. Claude Code drops a document block over about
  /// 25 MiB encoded with no error (spike, 2026-12-30), so stay well under it: 20 M characters is 15 MB of file.
  /// </summary>
  public const long MaxMessageChars = 20_000_000;

  /// <summary>Text and CSV beyond this many characters are cut, with a note saying so.</summary>
  public const int MaxTextChars = 200_000;

  /// <summary>The API refuses images over 5 MB; FileAttachFeature scales larger ones down first.</summary>
  public const long MaxImageBytes = 5 * 1024 * 1024;

  /// <summary>Input tokens a PDF page cost in the spike (text page plus page image).</summary>
  public const int TokensPerPage = 1600;

  public static readonly string[] ImageTypes = { ".png", ".jpg", ".jpeg", ".gif", ".webp" };
  public static readonly string[] TextTypes = { ".txt", ".csv", ".tsv", ".md", ".json", ".xml", ".log", ".ini", ".yaml", ".yml" };

  /// <summary>The kind a file is sent as, or null with the reason it can't be sent.</summary>
  public static (AttachKind? Kind, string? Refusal) Classify(string path)
  {
    var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
    if (ImageTypes.Contains(ext)) return (AttachKind.Image, null);
    if (ext == ".pdf") return (AttachKind.Pdf, null);
    if (ext == ".xlsx" || ext == ".xlsm") return (AttachKind.Spreadsheet, null);
    if (TextTypes.Contains(ext)) return (AttachKind.Text, null);
    var name = System.IO.Path.GetFileName(path);
    return (null, ext switch
    {
      ".dwg" or ".dxf" => $"{name} is a drawing, which can't be attached. Open it, or ask Claude to read it (queries can open a drawing without showing it).",
      ".xls" => $"{name} is an old Excel file (.xls). Save it as .xlsx in Excel and attach that.",
      ".docx" or ".doc" => $"{name} is a Word file, which can't be attached yet. Save it as PDF and attach that.",
      "" => $"{name} has no file type, so it can't be attached.",
      _ => $"{name} can't be attached: {ext} files aren't supported. Images, PDFs, .xlsx and text files (.txt, .csv, .md, .json, .xml) are.",
    });
  }

  public static string Size(long bytes) => bytes switch
  {
    < 1024 => $"{bytes} B",
    < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
    _ => (bytes / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
  };

  private static string Tokens(long tokens) => tokens < 1000 ? "under 1k tokens" : $"about {(tokens + 500) / 1000}k tokens";

  /// <summary>Base64 characters for <paramref name="bytes"/> bytes.</summary>
  public static long Base64Chars(long bytes) => (bytes + 2) / 3 * 4;

  /// <summary>Why adding <paramref name="next"/> would make the message too big, or null when it fits.</summary>
  public static string? TooBig(IEnumerable<Attachment> pending, Attachment next)
  {
    long used = pending.Sum(a => a.Chars);
    if (used + next.Chars <= MaxMessageChars) return null;
    var room = Math.Max(0, MaxMessageChars - used) * 3 / 4;
    return used == 0
      ? $"{next.Name} is too big to send ({Size(next.Bytes)}; up to about {Size(MaxMessageChars * 3 / 4)} goes with one message)."
      : $"{next.Name} doesn't fit with the other attached files ({Size(next.Bytes)}, about {Size(room)} left for this message). Send it with the next message.";
  }

  // ---- Building the blocks -----------------------------------------------------------

  public static Attachment Pdf(string path, byte[] bytes)
  {
    var data = Convert.ToBase64String(bytes);
    var pages = CountPdfPages(bytes);
    var summary = pages is int p
      ? $"PDF, {p} page{(p == 1 ? "" : "s")}, {Tokens((long)p * TokensPerPage)}"
      : "PDF";
    var block = new JsonObject
    {
      ["type"] = "document",
      ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "application/pdf", ["data"] = data },
      ["title"] = System.IO.Path.GetFileName(path),
    };
    return new Attachment(path, AttachKind.Pdf, bytes.Length, new[] { block }, data.Length, summary);
  }

  /// <summary>An image block. <paramref name="mediaType"/> is the type of <paramref name="bytes"/> (which may be a scaled copy).</summary>
  public static Attachment Image(string path, long fileBytes, byte[] bytes, string mediaType, string summary)
  {
    var data = Convert.ToBase64String(bytes);
    var block = new JsonObject
    {
      ["type"] = "image",
      ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = mediaType, ["data"] = data },
    };
    return new Attachment(path, AttachKind.Image, fileBytes, new[] { block }, data.Length, summary);
  }

  public static string ImageMediaType(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
  {
    ".png" => "image/png",
    ".gif" => "image/gif",
    ".webp" => "image/webp",
    _ => "image/jpeg",
  };

  public static Attachment Text(string path, byte[] bytes)
  {
    var (text, cut) = Cut(DecodeText(bytes));
    var block = TextBlock(System.IO.Path.GetFileName(path), text, null);
    var lines = text.Count(c => c == '\n') + (text.Length > 0 && !text.EndsWith('\n') ? 1 : 0);
    var summary = $"Text, {lines} line{(lines == 1 ? "" : "s")}, {Tokens(text.Length / 4)}" + (cut ? $", cut to {MaxTextChars / 1000}k characters" : "");
    return new Attachment(path, AttachKind.Text, bytes.Length, new[] { block }, text.Length, summary);
  }

  public static Attachment Spreadsheet(string path, byte[] bytes)
  {
    var name = System.IO.Path.GetFileName(path);
    var sheets = XlsxToCsv(new MemoryStream(bytes));
    var blocks = new List<JsonObject>();
    long chars = 0;
    bool cut = false;
    foreach (var (sheet, csv) in sheets)
    {
      var left = MaxTextChars - (int)chars;
      if (left <= 0) { cut = true; break; }
      var (text, sheetCut) = Cut(csv, left);
      cut |= sheetCut;
      chars += text.Length;
      blocks.Add(TextBlock($"{name}, sheet \"{sheet}\"", text,
        $"Sheet \"{sheet}\" of the workbook {name}, as CSV: cell values as saved, not formulas; dates are Excel serial numbers."));
    }
    var summary = $"Workbook, {sheets.Count} sheet{(sheets.Count == 1 ? "" : "s")} as CSV, {Tokens(chars / 4)}" + (cut ? ", cut to 200k characters" : "");
    return new Attachment(path, AttachKind.Spreadsheet, bytes.Length, blocks, chars, summary);
  }

  private static JsonObject TextBlock(string title, string text, string? context)
  {
    var block = new JsonObject
    {
      ["type"] = "document",
      ["source"] = new JsonObject { ["type"] = "text", ["media_type"] = "text/plain", ["data"] = text.Length == 0 ? "(empty)" : text },
      ["title"] = title,
    };
    if (context != null) block["context"] = context;
    return block;
  }

  private static (string Text, bool Cut) Cut(string text, int max = MaxTextChars)
  {
    if (text.Length <= max) return (text, false);
    var note = $"\n\n[Cut here: the palette sends at most {MaxTextChars / 1000}k characters; the file has {text.Length:N0}.]";
    return (text[..Math.Max(0, max - note.Length)] + note, true);
  }

  // ---- Text --------------------------------------------------------------------------

  private static readonly UTF8Encoding StrictUtf8 = new(false, true);

  /// <summary>Text from a file: UTF-8 or UTF-16 by BOM, else UTF-8 if valid, else the Windows code page (1252).</summary>
  public static string DecodeText(byte[] bytes)
  {
    if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
    if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
    if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
    try { return StrictUtf8.GetString(bytes); }
    catch (DecoderFallbackException) { }
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    return Encoding.GetEncoding(1252).GetString(bytes);
  }

  // ---- PDF ---------------------------------------------------------------------------

  private static readonly Regex PageObject = new(@"/Type\s*/Page(?![a-zA-Z])");
  private static readonly Regex PagesCount = new(@"/Type\s*/Pages\b[^>]*?/Count\s+(\d+)|/Count\s+(\d+)[^>]*?/Type\s*/Pages\b");

  /// <summary>
  /// Pages in a PDF, roughly, without a PDF library: the page tree's largest /Count, else the page objects
  /// counted. Null when neither is readable (compressed object streams hide both).
  /// </summary>
  public static int? CountPdfPages(byte[] bytes)
  {
    var text = Encoding.Latin1.GetString(bytes);
    int best = 0;
    foreach (Match m in PagesCount.Matches(text))
    {
      var g = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
      if (int.TryParse(g, out var n)) best = Math.Max(best, n);
    }
    if (best == 0) best = PageObject.Matches(text).Count;
    return best > 0 ? best : null;
  }

  // ---- Spreadsheets ------------------------------------------------------------------

  private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
  private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
  private static readonly XNamespace PkgRel = "http://schemas.openxmlformats.org/package/2006/relationships";

  /// <summary>Each sheet of an .xlsx as CSV, in workbook order: saved values, not formulas. No package needed.</summary>
  public static List<(string Sheet, string Csv)> XlsxToCsv(Stream stream)
  {
    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
    XDocument Load(string entry) { using var s = zip.GetEntry(entry)!.Open(); return XDocument.Load(s); }

    var shared = new List<string>();
    if (zip.GetEntry("xl/sharedStrings.xml") != null)
      foreach (var si in Load("xl/sharedStrings.xml").Root!.Elements(Main + "si"))
        shared.Add(string.Concat(si.Descendants(Main + "t").Where(t => t.Parent?.Name != Main + "rPh").Select(t => t.Value)));

    var targets = new Dictionary<string, string>();
    if (zip.GetEntry("xl/_rels/workbook.xml.rels") != null)
      foreach (var rel in Load("xl/_rels/workbook.xml.rels").Root!.Elements(PkgRel + "Relationship"))
      {
        var target = (string?)rel.Attribute("Target") ?? "";
        targets[(string?)rel.Attribute("Id") ?? ""] = target.StartsWith('/') ? target[1..] : "xl/" + target;
      }

    var result = new List<(string, string)>();
    foreach (var sheet in Load("xl/workbook.xml").Root!.Element(Main + "sheets")?.Elements(Main + "sheet") ?? Enumerable.Empty<XElement>())
    {
      var name = (string?)sheet.Attribute("name") ?? "Sheet";
      if (!targets.TryGetValue((string?)sheet.Attribute(RelNs + "id") ?? "", out var entry) || zip.GetEntry(entry) == null) continue;
      result.Add((name, SheetCsv(Load(entry), shared)));
    }
    return result;
  }

  private static string SheetCsv(XDocument sheet, List<string> shared)
  {
    var sb = new StringBuilder();
    int lastRow = 0;
    foreach (var row in sheet.Descendants(Main + "row"))
    {
      int r = int.TryParse((string?)row.Attribute("r"), out var rn) ? rn : lastRow + 1;
      var cells = new SortedDictionary<int, string>();
      int next = 0;
      foreach (var c in row.Elements(Main + "c"))
      {
        int col = ColumnIndex((string?)c.Attribute("r")) ?? next;
        next = col + 1;
        var value = CellValue(c, shared);
        if (value.Length > 0) cells[col] = value;
      }
      if (cells.Count == 0) continue;
      // Keep row numbers: blank lines for empty rows in between
      for (int i = lastRow + 1; i < r; i++) sb.Append('\n');
      lastRow = r;
      int max = cells.Keys.Max();
      for (int i = 0; i <= max; i++)
      {
        if (i > 0) sb.Append(',');
        if (cells.TryGetValue(i, out var v)) sb.Append(Csv(v));
      }
      sb.Append('\n');
    }
    return sb.ToString();
  }

  private static string CellValue(XElement c, List<string> shared)
  {
    var v = c.Element(Main + "v")?.Value ?? "";
    return ((string?)c.Attribute("t")) switch
    {
      "s" => int.TryParse(v, out var i) && i >= 0 && i < shared.Count ? shared[i] : "",
      "inlineStr" => string.Concat(c.Element(Main + "is")?.Descendants(Main + "t").Select(t => t.Value) ?? Enumerable.Empty<string>()),
      "b" => v == "1" ? "TRUE" : "FALSE",
      _ => v,
    };
  }

  /// <summary>"C12" → 2 (zero-based column); null if the reference is missing.</summary>
  public static int? ColumnIndex(string? cellRef)
  {
    if (string.IsNullOrEmpty(cellRef)) return null;
    int col = 0, i = 0;
    while (i < cellRef.Length && char.IsAsciiLetter(cellRef[i])) col = col * 26 + (char.ToUpperInvariant(cellRef[i++]) - 'A' + 1);
    return i == 0 ? null : col - 1;
  }

  private static string Csv(string value) =>
    value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

  // ---- The message -------------------------------------------------------------------

  /// <summary>The marker the conversation shows before the prompt: "[file: a.pdf] [file: b.png]".</summary>
  public static string Marker(IEnumerable<Attachment> files) => string.Join(" ", files.Select(f => $"[file: {f.Name}]"));

  /// <summary>
  /// Markers for the files and pictures in a saved user message (resumed conversations): "[file: a.pdf]" for each
  /// document (a workbook's sheets count once), "[image]" for each picture. "" when there are none.
  /// </summary>
  public static string MarkersFromContent(JsonArray content)
  {
    var markers = new List<string>();
    foreach (var block in content.OfType<JsonObject>())
    {
      var type = block["type"]?.ToString();
      if (type == "image") markers.Add("[image]");
      else if (type == "document")
      {
        var title = block["title"]?.ToString() ?? "document";
        var sheet = title.IndexOf(", sheet \"", StringComparison.Ordinal);
        var marker = $"[file: {(sheet > 0 ? title[..sheet] : title)}]";
        if (!markers.Contains(marker)) markers.Add(marker);
      }
    }
    return string.Join(" ", markers);
  }

  /// <summary>The system prompt line naming the files, so Claude knows what they are and where they came from.</summary>
  public static string SystemPromptLine(IReadOnlyList<Attachment> files) =>
    "The user attached " + (files.Count == 1 ? "a file" : $"{files.Count} files") + " to this message, in this order: " +
    string.Join("; ", files.Select(f => $"{f.Name} ({f.Summary}" + (System.IO.Path.IsPathRooted(f.Path) ? $"; from {f.Path})" : ")"))) +
    ". Their content is in the message. Files stay in the conversation, so later messages can refer to them.";
}

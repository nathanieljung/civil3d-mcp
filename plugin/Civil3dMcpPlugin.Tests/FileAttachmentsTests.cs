using System.IO.Compression;
using System.Text;
using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

public class FileAttachmentsTests
{
  [Theory]
  [InlineData(@"C:\a\plan.PDF", "Pdf")]
  [InlineData(@"C:\a\photo.jpeg", "Image")]
  [InlineData(@"C:\a\index.xlsx", "Spreadsheet")]
  [InlineData(@"C:\a\points.csv", "Text")]
  public void Classify_Kinds(string path, string kind) => Assert.Equal(kind, FileAttachments.Classify(path).Kind?.ToString());

  [Theory]
  [InlineData(@"C:\a\G-006.dwg", "is a drawing")]
  [InlineData(@"C:\a\old.xls", "Save it as .xlsx")]
  [InlineData(@"C:\a\thing.exe", ".exe files aren't supported")]
  public void Classify_Refuses(string path, string reason)
  {
    var (kind, refusal) = FileAttachments.Classify(path);
    Assert.Null(kind);
    Assert.Contains(reason, refusal);
  }

  [Fact]
  public void DecodeText_Utf8_Bom_And_CodePage()
  {
    Assert.Equal("Ø 12\"", FileAttachments.DecodeText(Encoding.UTF8.GetBytes("Ø 12\"")));
    Assert.Equal("abc", FileAttachments.DecodeText(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'a', (byte)'b', (byte)'c' }));
    Assert.Equal("x°", FileAttachments.DecodeText(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("x°")).ToArray()));
    Assert.Equal("90°", FileAttachments.DecodeText(new byte[] { (byte)'9', (byte)'0', 0xB0 }));   // 1252, not valid UTF-8
  }

  [Fact]
  public void Text_IsATitledTextDocument_AndCutWhenLong()
  {
    var a = FileAttachments.Text(@"C:\a\points.csv", Encoding.UTF8.GetBytes("1,100,200\n2,110,210\n"));
    var block = a.Blocks.Single();
    Assert.Equal("document", (string?)block["type"]);
    Assert.Equal("text", (string?)block["source"]!["type"]);
    Assert.Equal("points.csv", (string?)block["title"]);
    Assert.StartsWith("Text, 2 lines", a.Summary);

    var big = FileAttachments.Text(@"C:\a\log.txt", Encoding.UTF8.GetBytes(new string('x', FileAttachments.MaxTextChars + 10)));
    var data = (string)big.Blocks[0]["source"]!["data"]!;
    Assert.Equal(FileAttachments.MaxTextChars, data.Length);
    Assert.Contains("[Cut here", data);
    Assert.Contains("cut to 200k", big.Summary);
  }

  [Fact]
  public void Pdf_IsABase64Document_WithPagesCounted()
  {
    var pdf = Encoding.Latin1.GetBytes("%PDF-1.4\n1 0 obj << /Type /Pages /Kids [2 0 R 3 0 R] /Count 2 >> endobj\n2 0 obj << /Type /Page /Parent 1 0 R >> endobj\n3 0 obj << /Type /Page >> endobj\n%%EOF");
    var a = FileAttachments.Pdf(@"C:\a\plan.pdf", pdf);
    Assert.Equal("base64", (string?)a.Blocks[0]["source"]!["type"]);
    Assert.Equal("application/pdf", (string?)a.Blocks[0]["source"]!["media_type"]);
    Assert.Equal("PDF, 2 pages, about 3k tokens", a.Summary);
    Assert.Equal(FileAttachments.Base64Chars(pdf.Length), a.Chars);
  }

  [Fact]
  public void CountPdfPages_FallsBackToPageObjects_OrNull()
  {
    Assert.Equal(3, FileAttachments.CountPdfPages(Encoding.Latin1.GetBytes("<< /Type /Page >> << /Type/Page >> << /Type /Page /X 1 >>")));
    Assert.Null(FileAttachments.CountPdfPages(Encoding.Latin1.GetBytes("%PDF-1.7 compressed")));
  }

  [Fact]
  public void TooBig_RefusesOverTheMessageLimit()
  {
    Attachment Of(long chars) => new(@"C:\a\f.pdf", AttachKind.Pdf, chars * 3 / 4, Array.Empty<System.Text.Json.Nodes.JsonObject>(), chars, "");
    Assert.Null(FileAttachments.TooBig(Array.Empty<Attachment>(), Of(FileAttachments.MaxMessageChars)));
    Assert.Contains("too big to send", FileAttachments.TooBig(Array.Empty<Attachment>(), Of(FileAttachments.MaxMessageChars + 1)));
    Assert.Contains("doesn't fit with the other", FileAttachments.TooBig(new[] { Of(15_000_000) }, Of(6_000_000)));
  }

  [Theory]
  [InlineData("A1", 0)]
  [InlineData("C12", 2)]
  [InlineData("AA3", 26)]
  [InlineData("", null)]
  public void ColumnIndex(string cellRef, int? index) => Assert.Equal(index, FileAttachments.ColumnIndex(cellRef));

  [Fact]
  public void XlsxToCsv_ReadsSharedInlineAndNumbers_KeepsRowNumbers_InSheetOrder()
  {
    var bytes = Xlsx(
      ("Index", """<row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c></row><row r="3"><c r="A3"><v>1</v></c><c r="C3" t="inlineStr"><is><t>Plan, "A"</t></is></c></row>"""),
      ("Roles", """<row r="1"><c r="A1" t="b"><v>1</v></c></row>"""));
    var sheets = FileAttachments.XlsxToCsv(new MemoryStream(bytes));
    Assert.Equal(new[] { "Index", "Roles" }, sheets.Select(s => s.Sheet));
    Assert.Equal("Sheet,Title\n\n1,,\"Plan, \"\"A\"\"\"\n", sheets[0].Csv);
    Assert.Equal("TRUE\n", sheets[1].Csv);

    var a = FileAttachments.Spreadsheet(@"C:\a\index.xlsx", bytes);
    Assert.Equal(2, a.Blocks.Count);
    Assert.Equal("index.xlsx, sheet \"Roles\"", (string?)a.Blocks[1]["title"]);
    Assert.StartsWith("Workbook, 2 sheets as CSV", a.Summary);
  }

  [Fact]
  public void MarkerAndSystemPromptLine()
  {
    var files = new[]
    {
      new Attachment(@"C:\p\plan.pdf", AttachKind.Pdf, 10, Array.Empty<System.Text.Json.Nodes.JsonObject>(), 16, "PDF, 2 pages, about 3k tokens"),
      new Attachment(@"C:\p\site.png", AttachKind.Image, 10, Array.Empty<System.Text.Json.Nodes.JsonObject>(), 16, "Image"),
    };
    Assert.Equal("[file: plan.pdf] [file: site.png]", FileAttachments.Marker(files));
    var line = FileAttachments.SystemPromptLine(files);
    Assert.Contains("2 files", line);
    Assert.Contains(@"plan.pdf (PDF, 2 pages, about 3k tokens; from C:\p\plan.pdf)", line);
  }

  [Fact]
  public void MarkersFromContent_NamesFilesOnce_AndImages()
  {
    var content = System.Text.Json.Nodes.JsonNode.Parse("""
      [{"type":"text","text":"hi"},
       {"type":"document","title":"index.xlsx, sheet \"A\""},{"type":"document","title":"index.xlsx, sheet \"B\""},
       {"type":"document","title":"plan.pdf"},{"type":"image"}]
      """)!.AsArray();
    Assert.Equal("[file: index.xlsx] [file: plan.pdf] [image]", FileAttachments.MarkersFromContent(content));
    Assert.Equal("", FileAttachments.MarkersFromContent(System.Text.Json.Nodes.JsonNode.Parse("""[{"type":"text","text":"hi"}]""")!.AsArray()));
  }

  /// <summary>A minimal .xlsx: shared strings "Sheet" and "Title", and the given sheets' row XML.</summary>
  private static byte[] Xlsx(params (string Name, string Rows)[] sheets)
  {
    const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    const string r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    var ms = new MemoryStream();
    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
    {
      void Add(string name, string xml) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(xml); }
      Add("xl/workbook.xml", $"<workbook xmlns=\"{ns}\" xmlns:r=\"{r}\"><sheets>" +
        string.Concat(sheets.Select((s, i) => $"<sheet name=\"{s.Name}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>")) + "</sheets></workbook>");
      Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        string.Concat(sheets.Select((s, i) => $"<Relationship Id=\"rId{i + 1}\" Target=\"worksheets/sheet{i + 1}.xml\" Type=\"x\"/>")) + "</Relationships>");
      Add("xl/sharedStrings.xml", $"<sst xmlns=\"{ns}\"><si><t>Sheet</t></si><si><r><t>Ti</t></r><r><t>tle</t></r></si></sst>");
      for (int i = 0; i < sheets.Length; i++)
        Add($"xl/worksheets/sheet{i + 1}.xml", $"<worksheet xmlns=\"{ns}\"><sheetData>{sheets[i].Rows}</sheetData></worksheet>");
    }
    return ms.ToArray();
  }
}

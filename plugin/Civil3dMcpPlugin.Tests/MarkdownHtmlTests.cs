using Civil3DMcpPlugin;
using Xunit;

namespace Civil3dMcpPlugin.Tests;

/// <summary>The WebView2 conversation's Markdown (MarkdownRenderer.RenderHtml).</summary>
public class MarkdownHtmlTests
{
  private static string Html(string markdown) => MarkdownRenderer.RenderHtml(markdown);

  [Fact]
  public void Inline_Markup()
  {
    Assert.Equal("<p>The pond needs <b>1,240 CY</b> of <i>fill</i>, <s>old</s> <code>EG</code> <b><i>now</i></b>.</p>",
      Html("The pond needs **1,240 CY** of *fill*, ~~old~~ `EG` ***now***."));
  }

  [Fact]
  public void Text_IsEncoded_AndScriptNeverSurvives()
  {
    var html = Html("<script>alert(1)</script> & `<b>` **<img src=x onerror=y>**");
    Assert.DoesNotContain("<script", html);
    Assert.DoesNotContain("<img", html);
    Assert.Contains("&lt;script&gt;", html);
    Assert.Contains("<code>&lt;b&gt;</code>", html);
    Assert.Contains("&amp;", html);
  }

  [Fact]
  public void Links_OnlyWebUrlsBecomeLinks()
  {
    Assert.Contains("<a href=\"https://example.com/a?b=1&amp;c=2\"", Html("[docs](https://example.com/a?b=1&c=2)"));
    var bad = Html("[run](javascript:alert(1)) [file](file:///C:/x)");
    Assert.DoesNotContain("<a ", bad);
    Assert.Contains("class=\"badlink\"", bad);
  }

  [Fact]
  public void Paragraphs_KeepLineBreaks_BlankLinesSplit()
  {
    Assert.Equal("<p>one<br>two</p><p>three</p>", Html("one\ntwo\n\nthree"));
  }

  [Fact]
  public void Headings_Lists_Quotes_Rules()
  {
    var html = Html("## Results\n- first\n  - nested\n3. third\n- [x] done\n> quoted\n> more\n\n---");
    Assert.Contains("<div class=\"h h2\">Results</div>", html);
    Assert.Contains("<div class=\"li\" style=\"--lvl:0\"><span class=\"mk\">•</span><span>first</span></div>", html);
    Assert.Contains("--lvl:1\"><span class=\"mk\">◦</span><span>nested</span>", html);
    Assert.Contains("<span class=\"mk num\">3.</span><span>third</span>", html);
    Assert.Contains("<span class=\"mk task done\">☑</span><span>done</span>", html);
    Assert.Contains("<blockquote>quoted<br>more</blockquote>", html);
    Assert.EndsWith("<hr>", html);
  }

  [Fact]
  public void CodeBlock_IsEncodedHighlightedAndLabeled()
  {
    var html = Html("```csharp\nvar x = \"<a>\"; // note\n```\nafter");
    Assert.Contains("<div class=\"lang\">C#</div>", html);
    Assert.Contains("<span class=\"sx-keyword\">var</span>", html);
    Assert.Contains("&lt;a&gt;", html);
    Assert.Contains("<span class=\"sx-comment\">// note</span>", html);
    Assert.EndsWith("<p>after</p>", html);
  }

  [Fact]
  public void CodeBlock_UnclosedWhileStreaming_RunsToTheEnd()
  {
    var html = Html("Here:\n```\nline 1\nline 2");
    Assert.Contains("<pre><code>line 1\nline 2</code></pre>", html);
  }

  [Fact]
  public void Table_WithAlignmentAndInlineMarkup()
  {
    var html = Html("| View | PVIs |\n|---|--:|\n| **PV-01** | 6 |\n| PV-02 | 9 |");
    Assert.Contains("<thead><tr><th>View</th><th class=\"r\">PVIs</th></tr></thead>", html);
    Assert.Contains("<tr><td><b>PV-01</b></td><td class=\"r\">6</td></tr>", html);
    Assert.Contains("<tr><td>PV-02</td><td class=\"r\">9</td></tr>", html);
  }

  [Fact]
  public void Table_ShortRowsArePadded()
  {
    var html = Html("| A | B | C |\n|---|---|---|\n| 1 |");
    Assert.Contains("<tr><td>1</td><td></td><td></td></tr>", html);
  }
}

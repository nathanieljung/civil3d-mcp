using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// A text box inside a thin border that turns the accent color while the box has focus, like
/// the input fields in Autodesk's dialogs. The box itself has no border and is centered
/// vertically in the frame.
/// </summary>
internal sealed class FieldFrame : Panel
{
  private readonly TextBox _box;

  public FieldFrame(TextBox box)
  {
    _box = box;
    box.BorderStyle = BorderStyle.None;
    box.Dock = DockStyle.None;
    box.Anchor = AnchorStyles.Left | AnchorStyles.Right;
    Controls.Add(box);
    SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    box.GotFocus += (_, _) => Invalidate();
    box.LostFocus += (_, _) => Invalidate();
    Click += (_, _) => box.Focus();
    Theme.Changed += OnThemeChanged;
    ApplyColors();
  }

  private void OnThemeChanged(PaletteTheme old, PaletteTheme now) => ApplyColors();

  private void ApplyColors()
  {
    var t = Theme.Current;
    BackColor = t.Field;
    _box.BackColor = t.Field;
    _box.ForeColor = t.Text;
    Invalidate();
  }

  protected override void OnLayout(LayoutEventArgs e)
  {
    base.OnLayout(e);
    const int inset = 6;
    // A multiline box fills the frame (less a little padding); a single-line one is centered
    if (_box.Multiline) _box.SetBounds(inset, 4, Math.Max(10, Width - inset * 2), Math.Max(_box.Font.Height, Height - 8));
    else _box.SetBounds(inset, Math.Max(1, (Height - _box.Height) / 2), Math.Max(10, Width - inset * 2), _box.Height);
  }

  protected override void OnPaint(PaintEventArgs e)
  {
    base.OnPaint(e);
    var t = Theme.Current;
    using var pen = new Pen(_box.Focused ? t.Accent : t.FieldBorder);
    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
  }

  protected override void Dispose(bool disposing)
  {
    if (disposing) Theme.Changed -= OnThemeChanged;
    base.Dispose(disposing);
  }
}

/// <summary>A toolbar button shown as its text followed by an on/off switch (e.g. Plan first).</summary>
internal sealed class ToolStripToggle : ToolStripButton
{
  private const int SwitchWidth = 26, SwitchHeight = 14, Gap = 6;

  public ToolStripToggle(string text) : base(text)
  {
    CheckOnClick = true;
    DisplayStyle = ToolStripItemDisplayStyle.Text;
  }

  public override Size GetPreferredSize(Size constrainingSize)
  {
    var size = base.GetPreferredSize(constrainingSize);
    return new Size(size.Width + SwitchWidth + Gap, Math.Max(size.Height, SwitchHeight + 6));
  }

  protected override void OnPaint(PaintEventArgs e)
  {
    var t = Theme.Current;
    var g = e.Graphics;
    g.SmoothingMode = SmoothingMode.AntiAlias;
    var bounds = new Rectangle(Point.Empty, Size);
    if (Selected || Pressed)
    {
      using var hover = new SolidBrush(Pressed ? t.ButtonPressed : t.ButtonHover);
      g.FillRectangle(hover, bounds);
    }

    var textWidth = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
    var textRect = new Rectangle(Padding.Left + 2, 0, textWidth + 2, Height);
    TextRenderer.DrawText(g, Text, Font, textRect, Enabled ? t.Text : t.Disabled,
      TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

    // The switch after the text: a pill with a knob, accent-filled when on
    var track = new Rectangle(Math.Min(textRect.Right + Gap, Width - SwitchWidth - 3), (Height - SwitchHeight) / 2, SwitchWidth, SwitchHeight);
    using (var path = Pill(track))
    {
      using var fill = new SolidBrush(Checked ? t.Accent : t.Field);
      g.FillPath(fill, path);
      using var pen = new Pen(Checked ? t.Accent : t.FieldBorder);
      g.DrawPath(pen, path);
    }
    int knob = SwitchHeight - 4;
    var knobRect = new Rectangle(Checked ? track.Right - knob - 2 : track.Left + 2, track.Top + 2, knob, knob);
    using (var knobBrush = new SolidBrush(Checked ? t.AccentText : t.TextDetail)) g.FillEllipse(knobBrush, knobRect);
  }

  internal static GraphicsPath Pill(Rectangle r)
  {
    var path = new GraphicsPath();
    int d = r.Height;
    path.AddArc(r.Left, r.Top, d, d, 90, 180);
    path.AddArc(r.Right - d, r.Top, d, d, 270, 180);
    path.CloseFigure();
    return path;
  }
}

/// <summary>
/// Draws the palette's toolbar and its menus in the current theme: flat panels, accent borders
/// on hover, the theme's text colors (overriding colors items set themselves), accent check marks.
/// Applied per toolbar and dropdown, never globally, so AutoCAD's own WinForms UI is untouched.
/// </summary>
internal sealed class PaletteRenderer : ToolStripProfessionalRenderer
{
  public static readonly PaletteRenderer Instance = new();

  private PaletteRenderer() : base(new Colors()) { RoundedEdges = false; }

  /// <summary>Theme <paramref name="dropDown"/> and every submenu added to it, now or later.</summary>
  public static void Attach(ToolStripDropDown dropDown)
  {
    dropDown.Renderer = Instance;
    // Items moved into the overflow menu otherwise keep its default white background behind white text
    void Colorize() { dropDown.BackColor = Theme.Current.Panel; dropDown.ForeColor = Theme.Current.Text; }
    Colorize();
    dropDown.Opening += (_, _) => Colorize();
    foreach (ToolStripItem item in dropDown.Items) AttachItem(item);
    dropDown.ItemAdded += (_, e) => { if (e.Item != null) AttachItem(e.Item); };
  }

  /// <summary>Theme the menu of a toolbar item (and its submenus).</summary>
  public static void AttachItem(ToolStripItem item)
  {
    if (item is ToolStripDropDownItem { DropDown: { } dropDown } && dropDown.Renderer != Instance) Attach(dropDown);
  }

  protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
  {
    var t = Theme.Current;
    bool inMenu = e.ToolStrip is ToolStripDropDown;
    e.TextColor = !e.Item.Enabled ? t.Disabled
      : inMenu && e.Item.Selected ? t.SelectionText
      : t.Text;
    base.OnRenderItemText(e);
  }

  protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
  {
    e.ArrowColor = e.Item?.Enabled == false ? Theme.Current.Disabled : Theme.Current.Text;
    base.OnRenderArrow(e);
  }

  protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
  {
    // An accent check mark instead of a highlighted box
    var t = Theme.Current;
    var r = e.ImageRectangle;
    var g = e.Graphics;
    g.SmoothingMode = SmoothingMode.AntiAlias;
    using var pen = new Pen(t.Accent, 2f);
    g.DrawLines(pen, new[]
    {
      new PointF(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.55f),
      new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.75f),
      new PointF(r.Left + r.Width * 0.8f, r.Top + r.Height * 0.3f),
    });
  }

  /// <summary>The overflow button: a clear » in the text color instead of a tiny dark arrow.</summary>
  protected override void OnRenderOverflowButtonBackground(ToolStripItemRenderEventArgs e)
  {
    var t = Theme.Current;
    var g = e.Graphics;
    var r = new Rectangle(Point.Empty, e.Item.Size);
    using (var back = new SolidBrush(e.Item.Pressed ? t.ButtonPressed : e.Item.Selected ? t.ButtonHover : t.Panel)) g.FillRectangle(back, r);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    using var pen = new Pen(t.Text, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
    float cy = r.Height / 2f, h = Math.Min(4.5f, r.Height / 4f), w = Math.Min(3.5f, r.Width / 4f);
    float x = r.Width / 2f - w;
    for (int i = 0; i < 2; i++, x += w + 1.5f)
      g.DrawLines(pen, new[] { new PointF(x, cy - h), new PointF(x + w, cy), new PointF(x, cy + h) });
  }

  protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
  {
    // Menus get a thin border; the toolbar none
    if (e.ToolStrip is not ToolStripDropDown) return;
    using var pen = new Pen(Theme.Current.FieldBorder);
    e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
  }

  /// <summary>Reads the current theme every time, so a theme switch needs no new renderer.</summary>
  private sealed class Colors : ProfessionalColorTable
  {
    private static PaletteTheme T => Theme.Current;
    public Colors() { UseSystemColors = false; }
    public override Color ToolStripGradientBegin => T.Panel;
    public override Color ToolStripGradientMiddle => T.Panel;
    public override Color ToolStripGradientEnd => T.Panel;
    public override Color ToolStripBorder => T.Panel;
    public override Color ToolStripDropDownBackground => T.Panel;
    public override Color ImageMarginGradientBegin => T.Panel;
    public override Color ImageMarginGradientMiddle => T.Panel;
    public override Color ImageMarginGradientEnd => T.Panel;
    public override Color MenuBorder => T.FieldBorder;
    public override Color MenuItemBorder => T.Selection;
    public override Color MenuItemSelected => T.Selection;
    public override Color MenuItemSelectedGradientBegin => T.Selection;
    public override Color MenuItemSelectedGradientEnd => T.Selection;
    public override Color MenuItemPressedGradientBegin => T.Selection;
    public override Color MenuItemPressedGradientMiddle => T.Selection;
    public override Color MenuItemPressedGradientEnd => T.Selection;
    public override Color ButtonSelectedHighlight => T.ButtonHover;
    public override Color ButtonSelectedHighlightBorder => T.Accent;
    public override Color ButtonSelectedBorder => T.Accent;
    public override Color ButtonSelectedGradientBegin => T.ButtonHover;
    public override Color ButtonSelectedGradientMiddle => T.ButtonHover;
    public override Color ButtonSelectedGradientEnd => T.ButtonHover;
    public override Color ButtonPressedGradientBegin => T.ButtonPressed;
    public override Color ButtonPressedGradientMiddle => T.ButtonPressed;
    public override Color ButtonPressedGradientEnd => T.ButtonPressed;
    public override Color ButtonPressedBorder => T.Accent;
    public override Color ButtonCheckedGradientBegin => T.Selection;
    public override Color ButtonCheckedGradientMiddle => T.Selection;
    public override Color ButtonCheckedGradientEnd => T.Selection;
    public override Color CheckBackground => T.Panel;
    public override Color CheckSelectedBackground => T.Selection;
    public override Color CheckPressedBackground => T.Selection;
    public override Color SeparatorDark => T.FieldBorder;
    public override Color SeparatorLight => T.Panel;
    public override Color OverflowButtonGradientBegin => T.Panel;
    public override Color OverflowButtonGradientMiddle => T.Panel;
    public override Color OverflowButtonGradientEnd => T.Panel;
    public override Color GripDark => T.Panel;
    public override Color GripLight => T.Panel;
  }
}

/// <summary>Dark or light Windows scroll bars for a control, following the theme.</summary>
internal static class ScrollBarTheme
{
  [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
  private static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

  /// <summary>Keep <paramref name="control"/>'s scroll bars in the current theme from now on.</summary>
  public static void Follow(Control control)
  {
    void Set()
    {
      if (!control.IsHandleCreated) return;
      try { SetWindowTheme(control.Handle, Theme.Current.IsDark ? "DarkMode_Explorer" : "Explorer", null); }
      catch { /* older Windows: default scroll bars */ }
    }
    control.HandleCreated += (_, _) => Set();
    void OnChanged(PaletteTheme old, PaletteTheme now) => Set();
    Theme.Changed += OnChanged;
    control.Disposed += (_, _) => Theme.Changed -= OnChanged;
    Set();
  }
}

/// <summary>A check box drawn as an on/off switch, like the toggles in Autodesk's dialogs.</summary>
internal sealed class ToggleCheckBox : CheckBox
{
  private const int SwitchWidth = 28, SwitchHeight = 15, Gap = 8;

  public ToggleCheckBox()
  {
    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    Cursor = Cursors.Hand;
  }

  public override Size GetPreferredSize(Size proposedSize)
  {
    var text = TextRenderer.MeasureText(Text.Length > 0 ? Text : " ", Font, new Size(MaximumSize.Width > 0 ? MaximumSize.Width - SwitchWidth - Gap : int.MaxValue, 0),
      TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    return new Size(SwitchWidth + Gap + text.Width + 2, Math.Max(SwitchHeight + 4, text.Height + 2));
  }

  protected override void OnPaint(PaintEventArgs e)
  {
    var t = Theme.Current;
    var g = e.Graphics;
    using (var back = new SolidBrush(Parent?.BackColor ?? t.Background)) g.FillRectangle(back, ClientRectangle);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    var track = new Rectangle(0, Math.Max(0, (Math.Min(Height, Font.Height + 4) - SwitchHeight) / 2), SwitchWidth, SwitchHeight);
    bool on = Checked;
    using (var path = ToolStripToggle.Pill(track))
    {
      using var fill = new SolidBrush(!Enabled ? t.Panel : on ? t.Accent : t.Field);
      g.FillPath(fill, path);
      using var pen = new Pen(Focused ? t.Accent : on ? t.Accent : t.FieldBorder);
      g.DrawPath(pen, path);
    }
    int knob = SwitchHeight - 5;
    var knobRect = new Rectangle(on ? track.Right - knob - 3 : track.Left + 3, track.Top + 2 + (SwitchHeight - 5 - knob) / 2 + 1, knob, knob);
    using (var knobBrush = new SolidBrush(on ? t.AccentText : t.TextDetail)) g.FillEllipse(knobBrush, knobRect);

    var textRect = new Rectangle(SwitchWidth + Gap, 0, Width - SwitchWidth - Gap, Height);
    TextRenderer.DrawText(g, Text, Font, textRect, Enabled ? t.Text : t.Disabled,
      TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
  }

  protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
}

/// <summary>
/// The conversation's text box. RichTextBox can only shade text with a square highlight, so
/// inline `code` spans (see <see cref="ConversationLog.InlineCodeSpans"/>) are painted over after
/// each paint: a rounded, padded box in the code color with a thin border in a color close to
/// the text's, and the code text drawn back on top. A span that wraps gets a box per line.
/// </summary>
internal sealed class ConversationBox : RichTextBox
{
  private const int WM_PAINT = 0x000F;

  /// <summary>The inline code spans to draw (absolute character positions).</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public Func<IEnumerable<(int Start, int Length, bool Bold)>>? CodeSpans { get; set; }

  /// <summary>The code blocks to frame (absolute character positions).</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public Func<IEnumerable<(int Start, int Length)>>? CodeBlocks { get; set; }

  protected override void WndProc(ref Message m)
  {
    base.WndProc(ref m);
    if (m.Msg == WM_PAINT && IsHandleCreated && TextLength > 0)
    {
      // Cosmetic overlays must never break the conversation
      try { if (CodeBlocks != null) PaintCodeBlocks(); } catch { }
      try { if (CodeSpans != null) PaintCodeSpans(); } catch { }
    }
  }

  /// <summary>
  /// Frame each code block: its lines are padded to one width, so the RichTextBox's shading is a
  /// rectangle. Only the area around it is painted (padding in the code color, rounded corners, a
  /// thin border), so the highlighted code itself is never drawn over.
  /// </summary>
  private void PaintCodeBlocks()
  {
    int first = GetCharIndexFromPosition(Point.Empty);
    int last = GetCharIndexFromPosition(new Point(ClientSize.Width - 1, ClientSize.Height - 1));
    var blocks = CodeBlocks!().Where(b => b.Start <= last && b.Start + b.Length >= first).ToList();
    if (blocks.Count == 0) return;

    var t = Theme.Current;
    using var g = CreateGraphics();
    g.SmoothingMode = SmoothingMode.AntiAlias;
    using var fill = new SolidBrush(t.Code);
    using var border = new Pen(PaletteButton.Blend(t.Text, t.Code, 0.45));
    var text = Text;

    foreach (var (start, length) in blocks)
    {
      int end = Math.Min(start + length, text.Length);
      if (end <= start) continue;
      int firstLine = GetLineFromCharIndex(start), lastLine = GetLineFromCharIndex(end - 1);
      var topLeft = GetPositionFromCharIndex(start);
      // The first line's end: where its newline (or the next line) starts
      int lineEnd = text.IndexOf('\n', start);
      if (lineEnd < 0 || lineEnd > end) lineEnd = end;
      int right = GetPositionFromCharIndex(Math.Min(lineEnd, text.Length - 1)).X;
      if (lineEnd >= text.Length - 1) right += 7;
      int lastTop = GetPositionFromCharIndex(GetFirstCharIndexFromLine(lastLine)).Y;
      int afterLine = GetFirstCharIndexFromLine(lastLine + 1);
      int lineHeight = afterLine > 0
        ? GetPositionFromCharIndex(afterLine).Y - lastTop
        : (lastLine > firstLine ? (lastTop - topLeft.Y) / (lastLine - firstLine) : Font.Height + 2);
      var inner = new Rectangle(topLeft.X, topLeft.Y, Math.Max(8, right - topLeft.X), lastTop + lineHeight - topLeft.Y);
      if (inner.Bottom < 0 || inner.Top > ClientSize.Height) continue;

      var outer = new RectangleF(inner.Left - 1.5f, inner.Top - 4.5f, inner.Width + 3f, inner.Height + 9f);
      using var path = Rounded(outer, 5f);
      using (var around = new Region(path))
      {
        around.Exclude(inner);
        g.FillRegion(fill, around);
      }
      g.DrawPath(border, path);
    }
  }

  private void PaintCodeSpans()
  {
    int first = GetCharIndexFromPosition(Point.Empty);
    int last = GetCharIndexFromPosition(new Point(ClientSize.Width - 1, ClientSize.Height - 1));
    var spans = CodeSpans!().Where(s => s.Start <= last && s.Start + s.Length >= first).ToList();
    if (spans.Count == 0) return;

    var t = Theme.Current;
    using var g = CreateGraphics();
    g.SmoothingMode = SmoothingMode.AntiAlias;
    using var codeFont = new Font(Fonts.Resolve(t.CodeFontFamily, "Consolas"), t.CodeFontSize * Font.Size / t.FontSize);
    using var boldFont = new Font(codeFont, FontStyle.Bold);
    using var page = new SolidBrush(t.Background);
    using var fill = new SolidBrush(t.Code);
    using var border = new Pen(PaletteButton.Blend(t.Text, t.Code, 0.45));
    var text = Text;

    foreach (var (start, length, bold) in spans)
    {
      int end = Math.Min(start + length, text.Length);
      // One box per line the span is on
      int segStart = start;
      while (segStart < end)
      {
        int line = GetLineFromCharIndex(segStart);
        int nextLineStart = GetFirstCharIndexFromLine(line + 1);
        int segEnd = nextLineStart > segStart && nextLineStart < end ? nextLineStart : end;
        PaintSegment(g, text, segStart, segEnd, line, bold ? boldFont : codeFont, fill, border, page, t);
        segStart = segEnd;
      }
    }
  }

  private void PaintSegment(Graphics g, string text, int start, int end, int line, Font codeFont, Brush fill, Pen border, Brush page, PaletteTheme t)
  {
    var p0 = GetPositionFromCharIndex(start);
    int xEnd = end < text.Length && GetLineFromCharIndex(end) == line
      ? GetPositionFromCharIndex(end).X
      : GetPositionFromCharIndex(end - 1).X + TextRenderer.MeasureText(text[end - 1].ToString(), codeFont, Size.Empty, TextFormatFlags.NoPadding).Width;
    int next = GetFirstCharIndexFromLine(line + 1);
    int lineHeight = next > 0 ? Math.Max(Font.Height, GetPositionFromCharIndex(next).Y - p0.Y) : Font.Height + 4;
    if (p0.Y + lineHeight < 0 || p0.Y > ClientSize.Height) return;

    var box = new RectangleF(p0.X - 0.5f, p0.Y + 1.5f, Math.Max(4, xEnd - p0.X), lineHeight - 3f);
    if (text[start..end].Trim(' ').Length == 0)
    {
      // Only padding on this line (the span wrapped right after it): no box, and no square shading
      // (to the right edge: the shading of a space at a line's end can reach past the measured width)
      g.FillRectangle(page, p0.X, p0.Y, Math.Max(1, ClientSize.Width - p0.X), lineHeight);
      return;
    }
    // Clear the RichTextBox's square shading first (it's taller than the box and showed past the
    // rounded corners); the code text is drawn again below
    g.FillRectangle(page, p0.X - 1, p0.Y, Math.Max(1, xEnd - p0.X) + 2, lineHeight);
    using (var path = Rounded(box, 3.5f))
    {
      g.FillPath(fill, path);
      g.DrawPath(border, path);
    }

    // The code back on top (without the padding spaces), where the RichTextBox drew it
    var code = text[start..end];
    int lead = code.Length - code.TrimStart(' ').Length;
    code = code.Trim(' ');
    if (code.Length == 0) return;
    var at = GetPositionFromCharIndex(start + lead);
    var textBox = new Rectangle(at.X, p0.Y, Math.Max(1, xEnd - at.X + 4), lineHeight);
    TextRenderer.DrawText(g, code, codeFont, textBox, t.Text,
      TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
  }

  private static GraphicsPath Rounded(RectangleF r, float radius)
  {
    var path = new GraphicsPath();
    float d = radius * 2;
    path.AddArc(r.Left, r.Top, d, d, 180, 90);
    path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
    path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
    path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
    path.CloseFigure();
    return path;
  }
}

/// <summary>
/// A read-only code box with syntax highlighting (the same tokenizer and theme colors as code
/// blocks in the conversation), for the approval dialog and the step viewer. The colored text is
/// built as RTF in one go, so long scripts appear at once.
/// </summary>
internal sealed class CodeView : RichTextBox
{
  public CodeView()
  {
    ReadOnly = true;
    WordWrap = false;
    ScrollBars = RichTextBoxScrollBars.Both;
    BorderStyle = BorderStyle.FixedSingle;
    DetectUrls = false;
    var t = Theme.Current;
    BackColor = t.Code;
    ForeColor = t.Text;
    Font = t.CreateCodeFont();
  }

  /// <summary>Show <paramref name="code"/>, highlighted as <paramref name="language"/> ("" for plain).</summary>
  public void SetCode(string code, string language)
  {
    var t = Theme.Current;
    var colors = new[] { t.Text, t.SyntaxKeyword, t.SyntaxString, t.SyntaxComment, t.SyntaxNumber, t.SyntaxType };
    int Index(Syntax s) => s switch
    {
      Syntax.Keyword => 2, Syntax.String => 3, Syntax.Comment => 4, Syntax.Number => 5, Syntax.Type => 6, _ => 1,
    };

    var rtf = new System.Text.StringBuilder(code.Length * 2 + 256);
    rtf.Append(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fmodern ").Append(Font.FontFamily.Name).Append(@";}}{\colortbl ;");
    foreach (var c in colors) rtf.Append($@"\red{c.R}\green{c.G}\blue{c.B};");
    rtf.Append(@"}\f0\fs").Append((int)Math.Round(Font.SizeInPoints * 2)).Append(' ');

    bool inComment = false;
    var lines = code.Replace("\r\n", "\n").Split('\n');
    for (int n = 0; n < lines.Length; n++)
    {
      var line = lines[n];
      int at = 0;
      foreach (var token in SyntaxHighlighter.Tokenize(line, language, ref inComment).OrderBy(x => x.Start))
      {
        if (token.Start > at) Append(rtf, 1, line[at..token.Start]);
        Append(rtf, Index(token.Kind), line.Substring(token.Start, token.Length));
        at = token.Start + token.Length;
      }
      if (at < line.Length) Append(rtf, 1, line[at..]);
      if (n < lines.Length - 1) rtf.Append(@"\par").Append('\n');
    }
    rtf.Append('}');
    Rtf = rtf.ToString();
    Select(0, 0);
  }

  private static void Append(System.Text.StringBuilder rtf, int color, string text)
  {
    rtf.Append(@"\cf").Append(color).Append(' ');
    foreach (var ch in text)
    {
      if (ch is '\\' or '{' or '}') rtf.Append('\\').Append(ch);
      else if (ch > 127) rtf.Append(@"\u").Append((int)(short)ch).Append('?');
      else rtf.Append(ch);
    }
  }
}

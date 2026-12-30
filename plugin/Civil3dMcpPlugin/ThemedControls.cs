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

  private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ToolStrip, System.Runtime.CompilerServices.StrongBox<int>> TextLefts = new();

  /// <summary>Where a menu's item text starts (seen when its items were drawn), so a <see cref="MenuNote"/> lines up with it.</summary>
  public static int? TextLeft(ToolStrip? menu) => menu != null && TextLefts.TryGetValue(menu, out var box) ? box.Value : null;

  protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
  {
    if (e.Item is ToolStripMenuItem && e.ToolStrip is ToolStripDropDownMenu menu)
      TextLefts.GetOrCreateValue(menu).Value = e.TextRectangle.X;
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

/// <summary>
/// A quiet note at the bottom of a menu ("Changes apply to your next message."), lined up with the items' text.
/// Not a menu item: a menu makes every menu item as tall as its tallest, so a three-line note made each row three
/// lines tall (Skills, Connectors, Model).
/// </summary>
internal sealed class MenuNote : ToolStripLabel
{
  private const TextFormatFlags Flags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix;

  public MenuNote(string text) : base(text)
  {
    Font = Theme.Current.CreateFont(FontStyle.Italic, Theme.Current.FontSize - 1);
    Margin = new Padding(0, 3, 0, 4);
  }

  private int Left => PaletteRenderer.TextLeft(Owner) ?? (int)(32 * (Owner?.DeviceDpi ?? 96) / 96.0);

  public override Size GetPreferredSize(Size constrainingSize)
  {
    var text = TextRenderer.MeasureText(Text, Font, Size.Empty, Flags);
    return new Size(Left + text.Width + 12, text.Height + 2);
  }

  protected override void OnPaint(PaintEventArgs e) =>
    TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(Left, 1, Math.Max(1, Width - Left), Height), Theme.Current.Disabled, Flags);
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
///
/// Where each span and block goes is measured once and kept in document coordinates (client
/// position plus scroll), because measuring costs several RichEdit round trips per span and a
/// paint happens on every scroll while text streams in. Text appended at the end never moves what
/// is above it, so the shapes stay valid until <see cref="InvalidateOverlay"/> (text re-drawn in
/// place), a width or font change, or the text getting shorter.
/// </summary>
internal sealed class ConversationBox : RichTextBox
{
  private const int WM_PAINT = 0x000F;
  private const int EM_GETSCROLLPOS = 0x0400 + 221;

  /// <summary>The inline code spans to draw (absolute character positions).</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public Func<IEnumerable<(int Start, int Length, bool Bold)>>? CodeSpans { get; set; }

  /// <summary>The code blocks to frame (absolute character positions).</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public Func<IEnumerable<(int Start, int Length)>>? CodeBlocks { get; set; }

  // ---- Measured shapes, in document coordinates ------------------------------------

  /// <summary>A code block's frame: the rounded outline and the code area it leaves unpainted.</summary>
  private sealed record BlockShape(RectangleF Outer, Rectangle Inner);

  /// <summary>One line of an inline span: the page-colored clear, the rounded box, and the code drawn back.</summary>
  private sealed record SpanShape(Rectangle Clear, RectangleF? Box, string Code, Rectangle CodeRect, bool Bold);

  private readonly Dictionary<(int, int), BlockShape?> _blocks = new();
  private readonly Dictionary<(int, int, bool), SpanShape[]> _spans = new();
  private string? _text;          // the text the shapes were measured from (a prefix of the current text)
  private int _measuredWidth = -1;
  private int _measuredLength;

  /// <summary>Forget the measured shapes: text before the end was replaced, or its look changed.</summary>
  public void InvalidateOverlay()
  {
    _blocks.Clear();
    _spans.Clear();
    _text = null;
  }

  protected override void OnFontChanged(EventArgs e) { InvalidateOverlay(); base.OnFontChanged(e); }

  private Font? _codeFont, _boldCodeFont;
  private (string Family, float Size) _codeFontKey;

  private Font CodeFont(bool bold)
  {
    var t = Theme.Current;
    var key = (Fonts.Resolve(t.CodeFontFamily, "Consolas"), t.CodeFontSize * Font.Size / t.FontSize);
    if (_codeFont == null || _codeFontKey != key)
    {
      _codeFont?.Dispose();
      _boldCodeFont?.Dispose();
      _codeFont = new Font(key.Item1, key.Item2);
      _boldCodeFont = new Font(_codeFont, FontStyle.Bold);
      _codeFontKey = key;
    }
    return bold ? _boldCodeFont! : _codeFont;
  }

  protected override void Dispose(bool disposing)
  {
    if (disposing) { _codeFont?.Dispose(); _boldCodeFont?.Dispose(); }
    base.Dispose(disposing);
  }

  [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref Point lParam);

  private Point ScrollPos()
  {
    var p = Point.Empty;
    SendMessage(Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref p);
    return p;
  }

  /// <summary>The text up to at least <paramref name="end"/>. Text before the end only changes with an invalidation.</summary>
  private string TextTo(int end)
  {
    if (_text == null || _text.Length < end) _text = Text;
    return _text;
  }

  [StructLayout(LayoutKind.Sequential)]
  private struct RECT { public int Left, Top, Right, Bottom; }

  [DllImport("user32.dll")] private static extern bool GetUpdateRect(IntPtr hWnd, out RECT rect, bool erase);
  [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr src, int srcX, int srcY, int rop);
  private const int SRCCOPY = 0x00CC0020;

  protected override void WndProc(ref Message m)
  {
    if (m.Msg != WM_PAINT || !IsHandleCreated)
    {
      base.WndProc(ref m);
      return;
    }
    // Only the part being painted needs the overlay again: while text streams in, a scroll
    // repaints just the strip that came into view, and drawing every visible shape each time
    // was most of the cost
    var dirty = GetUpdateRect(Handle, out var r, false) ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : Rectangle.Empty;
    base.WndProc(ref m);
    if (dirty.IsEmpty || TextLength == 0) return;
    // Cosmetic overlays must never break the conversation
    try { PaintOverlay(dirty); } catch { }
  }

  private void PaintOverlay(Rectangle dirty)
  {
    if (CodeBlocks == null && CodeSpans == null) return;
    int length = TextLength;
    if (ClientSize.Width != _measuredWidth || length < _measuredLength)
    {
      InvalidateOverlay();
      _measuredWidth = ClientSize.Width;
    }
    _measuredLength = length;
    // Shapes reach a few pixels past their text (frames, padding): look a little beyond the dirty area
    var area = Rectangle.Intersect(Rectangle.Inflate(dirty, 0, 12), ClientRectangle);
    int first = GetCharIndexFromPosition(new Point(0, area.Top));
    int last = GetCharIndexFromPosition(new Point(ClientSize.Width - 1, area.Bottom - 1));
    var blocks = CodeBlocks?.Invoke().Where(b => b.Start <= last && b.Start + b.Length >= first).ToList();
    var spans = CodeSpans?.Invoke().Where(s => s.Start <= last && s.Start + s.Length >= first).ToList();
    if ((blocks == null || blocks.Count == 0) && (spans == null || spans.Count == 0)) return;

    var scroll = ScrollPos();
    var t = Theme.Current;
    // Drawn off screen and copied once: many small GDI+ calls straight to the window cost about
    // 2 ms each. The buffer starts as a copy of what RichEdit just painted.
    using var window = CreateGraphics();
    using var buffer = BufferedGraphicsManager.Current.Allocate(window, dirty);
    var g = buffer.Graphics;
    var to = g.GetHdc();
    var from = window.GetHdc();
    try { BitBlt(to, dirty.X, dirty.Y, dirty.Width, dirty.Height, from, dirty.X, dirty.Y, SRCCOPY); }
    finally { window.ReleaseHdc(from); g.ReleaseHdc(to); }
    g.SetClip(dirty);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    using var fill = new SolidBrush(t.Code);
    using var border = new Pen(PaletteButton.Blend(t.Text, t.Code, 0.45));
    using var page = new SolidBrush(t.Background);
    var view = new Rectangle(scroll.X + dirty.X, scroll.Y + dirty.Y, dirty.Width, dirty.Height);   // the dirty area, in document coordinates

    if (blocks != null)
    {
      foreach (var (start, len) in blocks)
      {
        if (!_blocks.TryGetValue((start, len), out var shape))
        {
                shape = MeasureBlock(start, len, scroll, out bool keep);
          if (keep) _blocks[(start, len)] = shape;
        }
        if (shape == null || !shape.Outer.IntersectsWith(view)) continue;
        var outer = shape.Outer; outer.Offset(-scroll.X, -scroll.Y);
        var inner = shape.Inner; inner.Offset(-scroll.X, -scroll.Y);
        using var path = Rounded(outer, 5f);
        using (var around = new Region(path))
        {
          around.Exclude(inner);
          g.FillRegion(fill, around);
        }
        g.DrawPath(border, path);
      }
    }

    if (spans != null)
    {
      foreach (var (start, len, bold) in spans)
      {
        if (!_spans.TryGetValue((start, len, bold), out var shapes))
        {
                shapes = MeasureSpan(start, len, bold, scroll, out bool keep);
          if (keep) _spans[(start, len, bold)] = shapes;
        }
        foreach (var s in shapes)
        {
          if (!s.Clear.IntersectsWith(view)) continue;
          var clear = s.Clear; clear.Offset(-scroll.X, -scroll.Y);
          g.FillRectangle(page, clear);
          if (s.Box is not { } box) continue;
          box.Offset(-scroll.X, -scroll.Y);
          using (var path = Rounded(box, 3.5f))
          {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
          }
          if (s.Code.Length > 0)
          {
            var r = s.CodeRect; r.Offset(-scroll.X, -scroll.Y);
            TextRenderer.DrawText(g, s.Code, CodeFont(s.Bold), r, t.Text,
              TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
              TextFormatFlags.PreserveGraphicsClipping);
          }
        }
      }
    }
    buffer.Render(window);
  }

  /// <summary>
  /// Frame a code block: its lines are padded to one width, so the RichTextBox's shading is a
  /// rectangle. Only the area around it is painted (padding in the code color, rounded corners, a
  /// thin border), so the highlighted code itself is never drawn over. <paramref name="keep"/> is
  /// false while the block reaches the last line, whose height isn't known until more text follows.
  /// </summary>
  private BlockShape? MeasureBlock(int start, int length, Point scroll, out bool keep)
  {
    keep = true;
    var text = TextTo(start + length);
    int end = Math.Min(start + length, text.Length);
    if (end <= start) return null;
    int firstLine = GetLineFromCharIndex(start), lastLine = GetLineFromCharIndex(end - 1);
    var topLeft = GetPositionFromCharIndex(start);
    // The first line's end: where its newline (or the next line) starts
    int lineEnd = text.IndexOf('\n', start);
    if (lineEnd < 0 || lineEnd > end) lineEnd = end;
    int right = GetPositionFromCharIndex(Math.Min(lineEnd, text.Length - 1)).X;
    if (lineEnd >= text.Length - 1) { right += 7; keep = false; }
    int lastTop = GetPositionFromCharIndex(GetFirstCharIndexFromLine(lastLine)).Y;
    int afterLine = GetFirstCharIndexFromLine(lastLine + 1);
    if (afterLine <= 0) keep = false;
    int lineHeight = afterLine > 0
      ? GetPositionFromCharIndex(afterLine).Y - lastTop
      : (lastLine > firstLine ? (lastTop - topLeft.Y) / (lastLine - firstLine) : Font.Height + 2);
    var inner = new Rectangle(topLeft.X + scroll.X, topLeft.Y + scroll.Y, Math.Max(8, right - topLeft.X), lastTop + lineHeight - topLeft.Y);
    var outer = new RectangleF(inner.Left - 1.5f, inner.Top - 4.5f, inner.Width + 3f, inner.Height + 9f);
    return new BlockShape(outer, inner);
  }

  /// <summary>An inline span, one shape per line it is on. Not kept while it reaches the last line.</summary>
  private SpanShape[] MeasureSpan(int start, int length, bool bold, Point scroll, out bool keep)
  {
    keep = true;
    var text = TextTo(start + length);
    int end = Math.Min(start + length, text.Length);
    var shapes = new List<SpanShape>();
    int segStart = start;
    while (segStart < end)
    {
      int line = GetLineFromCharIndex(segStart);
      int nextLineStart = GetFirstCharIndexFromLine(line + 1);
      int segEnd = nextLineStart > segStart && nextLineStart < end ? nextLineStart : end;
      if (nextLineStart <= 0 || segEnd >= text.Length) keep = false;
      if (MeasureSegment(text, segStart, segEnd, line, bold, scroll) is { } shape) shapes.Add(shape);
      segStart = segEnd;
    }
    return shapes.ToArray();
  }

  private SpanShape? MeasureSegment(string text, int start, int end, int line, bool bold, Point scroll)
  {
    var codeFont = CodeFont(bold);
    var p0 = GetPositionFromCharIndex(start);
    int xEnd = end < text.Length && GetLineFromCharIndex(end) == line
      ? GetPositionFromCharIndex(end).X
      : GetPositionFromCharIndex(end - 1).X + TextRenderer.MeasureText(text[end - 1].ToString(), codeFont, Size.Empty, TextFormatFlags.NoPadding).Width;
    int next = GetFirstCharIndexFromLine(line + 1);
    int lineHeight = next > 0 ? Math.Max(Font.Height, GetPositionFromCharIndex(next).Y - p0.Y) : Font.Height + 4;
    int x = p0.X + scroll.X, y = p0.Y + scroll.Y;

    if (text[start..end].Trim(' ').Length == 0)
    {
      // Only padding on this line (the span wrapped right after it): no box, and no square shading
      // (to the right edge: the shading of a space at a line's end can reach past the measured width)
      return new SpanShape(new Rectangle(x, y, Math.Max(1, ClientSize.Width - p0.X), lineHeight), null, "", Rectangle.Empty, bold);
    }
    // Clear the RichTextBox's square shading first (it's taller than the box and showed past the
    // rounded corners); the code text is drawn again on top
    var clear = new Rectangle(x - 1, y, Math.Max(1, xEnd - p0.X) + 2, lineHeight);
    var box = new RectangleF(x - 0.5f, y + 1.5f, Math.Max(4, xEnd - p0.X), lineHeight - 3f);

    // The code back on top (without the padding spaces), where the RichTextBox drew it
    var code = text[start..end];
    int lead = code.Length - code.TrimStart(' ').Length;
    code = code.Trim(' ');
    var codeRect = Rectangle.Empty;
    if (code.Length > 0)
    {
      var at = GetPositionFromCharIndex(start + lead);
      codeRect = new Rectangle(at.X + scroll.X, y, Math.Max(1, xEnd - at.X + 4), lineHeight);
    }
    return new SpanShape(clear, box, code, codeRect, bold);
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

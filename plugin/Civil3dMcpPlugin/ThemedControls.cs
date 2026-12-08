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
    _box.SetBounds(inset, Math.Max(1, (Height - _box.Height) / 2), Math.Max(10, Width - inset * 2), _box.Height);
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

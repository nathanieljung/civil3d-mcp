using System.Drawing;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// Keeps AutoCAD's palette host from running MFC dialog-key handling over the palette.
/// AutoCAD's palette set passes keystrokes through MFC's IsDialogMessage, which walks the
/// palette's child windows (_AfxNextControl) to find the next tab stop, default button or
/// mnemonic. On the WinForms control tree that walk can recurse without end; Civil 3D 2027
/// crashed with a stack overflow there while typing in the palette. It also swallowed Enter.
/// Every control answers WM_GETDLGCODE with DLGC_WANTALLKEYS, so keys go straight to the
/// control and the walk never runs.
/// </summary>
internal static class DialogKeyGuard
{
  internal const int WM_GETDLGCODE = 0x0087;
  internal const int DLGC_WANTALLKEYS = 0x0004;

  /// <summary>Guard <paramref name="root"/> and every control added under it, now and later.</summary>
  public static void Protect(Control root)
  {
    Attach(root);
    root.ControlAdded += (_, e) => { if (e.Control != null) Protect(e.Control); };
    foreach (Control child in root.Controls) Protect(child);
  }

  private static void Attach(Control control)
  {
    if (control is PromptBox) return; // handles WM_GETDLGCODE itself
    if (control.IsHandleCreated) Hook.For(control);
    control.HandleCreated += (_, _) => Hook.For(control);
  }

  private sealed class Hook : NativeWindow
  {
    public static void For(Control control)
    {
      try { new Hook().AssignHandle(control.Handle); }
      catch { /* a control without its own window: nothing to guard */ }
    }

    protected override void WndProc(ref Message m)
    {
      base.WndProc(ref m);
      // (NativeWindow releases itself when the window is destroyed)
      if (m.Msg == WM_GETDLGCODE) m.Result = (IntPtr)(m.Result.ToInt64() | DLGC_WANTALLKEYS);
    }
  }
}

/// <summary>
/// The palette's input box. Enter sends; the host window would otherwise treat Enter as a
/// dialog key (AutoCAD's palette set runs IsDialogMessage on it) and the box never sees it.
/// </summary>
internal sealed class PromptBox : TextBox
{
  private const int WM_GETDLGCODE = DialogKeyGuard.WM_GETDLGCODE;
  private const int DLGC_WANTALLKEYS = DialogKeyGuard.DLGC_WANTALLKEYS;

  private bool _submittedOnKeyDown;

  /// <summary>Enter was pressed (without Shift).</summary>
  public event Action? Submitted;

  /// <summary>
  /// Asked first about Up, Down, Tab, Enter and Esc (no Shift or Ctrl); return true to take the key
  /// (the slash command list uses this while it is open).
  /// </summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public Func<Keys, bool>? KeyIntercept { get; set; }

  private bool Intercepted(Keys keyData) =>
    keyData is Keys.Up or Keys.Down or Keys.Tab or Keys.Enter or Keys.Escape && KeyIntercept?.Invoke(keyData) == true;

  /// <summary>The number of lines the text needs changed (typing, wrapping, resizing).</summary>
  public event Action? LinesChanged;

  private int _lines = 1;

  public PromptBox()
  {
    // Shift+Enter adds a line; Enter sends (see OnKeyDown)
    Multiline = true;
    AcceptsReturn = true;
    WordWrap = true;
    ScrollBars = ScrollBars.None;
    // No length limit: the TextBox default (32,767) silently cut long pastes such as handoff notes.
    // 0 means as much as memory allows; the prompt goes to Claude Code on stdin, which has no limit.
    MaxLength = 0;
  }

  /// <summary>Lines the text takes at the current width, wrapped lines included.</summary>
  public int LinesNeeded => TextLength == 0 ? 1 : GetLineFromCharIndex(TextLength) + 1 + (Text.EndsWith('\n') ? 1 : 0);

  private void CheckLines()
  {
    int lines = LinesNeeded;
    if (lines == _lines) return;
    _lines = lines;
    LinesChanged?.Invoke();
  }

  protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); CheckLines(); }
  protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); CheckLines(); }

  private const int WM_PASTE = 0x0302;

  /// <summary>Asked first on a paste (Ctrl+V, Shift+Insert, the context menu); return true to take it (files, pictures).</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public Func<bool>? PasteIntercept { get; set; }

  protected override void WndProc(ref Message m)
  {
    if (m.Msg == WM_PASTE && PasteIntercept?.Invoke() == true) return;
    base.WndProc(ref m);
    // Ask the host's dialog manager to pass Enter (and Tab, Esc…) through to the box
    if (m.Msg == WM_GETDLGCODE) m.Result = (IntPtr)(m.Result.ToInt64() | DLGC_WANTALLKEYS);
  }

  protected override bool IsInputKey(Keys keyData) =>
    (keyData & Keys.KeyCode) == Keys.Enter || base.IsInputKey(keyData);

  protected override bool ProcessDialogKey(Keys keyData)
  {
    if (Intercepted(keyData))
    {
      if (keyData == Keys.Enter) _submittedOnKeyDown = true;
      return true;
    }
    // Some hosts route Enter here instead of KeyDown
    if (keyData == Keys.Enter)
    {
      _submittedOnKeyDown = true;
      Submit();
      return true;
    }
    return base.ProcessDialogKey(keyData);
  }

  protected override void OnKeyDown(KeyEventArgs e)
  {
    if (Intercepted(e.KeyData))
    {
      e.Handled = e.SuppressKeyPress = true;
      if (e.KeyCode == Keys.Enter) _submittedOnKeyDown = true;
      return;
    }
    if (e.KeyCode == Keys.Enter && !e.Shift)
    {
      e.Handled = e.SuppressKeyPress = true;
      _submittedOnKeyDown = true;
      Submit();
      return;
    }
    base.OnKeyDown(e);
  }

  protected override void OnKeyPress(KeyPressEventArgs e)
  {
    if (e.KeyChar == '\r' && (ModifierKeys & Keys.Shift) == 0)
    {
      // The Enter character: already sent on KeyDown, or the host only delivered the character
      e.Handled = true;
      if (!_submittedOnKeyDown) Submit();
      _submittedOnKeyDown = false;
      return;
    }
    base.OnKeyPress(e);
  }

  protected override void OnKeyUp(KeyEventArgs e)
  {
    if (e.KeyCode == Keys.Enter) _submittedOnKeyDown = false;
    base.OnKeyUp(e);
  }

  private void Submit() => Submitted?.Invoke();
}

/// <summary>
/// A push button drawn by the plugin in the current theme's colors. Civil 3D 2027 doesn't give
/// the palette modern visual styles, so a disabled standard button drew etched text (grey plus
/// an offset white copy). This one shows plain dimmed text when disabled, and simple hover and
/// pressed states. <see cref="Primary"/> buttons are filled with the accent color, like the
/// blue Create button in Autodesk's dialogs.
/// </summary>
internal sealed class PaletteButton : Button
{
  private bool _hover, _pressed;

  /// <summary>The main action: filled with the theme's accent color.</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public bool Primary { get; set; }

  /// <summary>Drawn instead of the text (which stays the button's name, for its tooltip and screen readers).</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public ButtonIcon Icon { get; set; }

  public PaletteButton()
  {
    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
             ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    Theme.Changed += OnThemeChanged;
  }

  private void OnThemeChanged(PaletteTheme old, PaletteTheme now) => Invalidate();

  protected override void Dispose(bool disposing)
  {
    if (disposing) Theme.Changed -= OnThemeChanged;
    base.Dispose(disposing);
  }

  protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
  protected override void OnMouseLeave(EventArgs e) { _hover = _pressed = false; Invalidate(); base.OnMouseLeave(e); }
  protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
  protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
  protected override void OnEnabledChanged(EventArgs e) { _hover = _pressed = false; Invalidate(); base.OnEnabledChanged(e); }

  protected override void OnPaint(PaintEventArgs e)
  {
    var g = e.Graphics;
    var t = Theme.Current;
    (Color back, Color border, Color text) =
      !Enabled ? (Primary ? Blend(t.Accent, t.Panel, 0.55) : t.Button, Primary ? Color.Empty : t.ButtonBorder, t.Disabled)
      : Primary ? (_pressed ? Blend(t.Accent, Color.Black, 0.2) : _hover ? t.AccentHover : t.Accent, Color.Empty, t.AccentText)
      : _pressed ? (t.ButtonPressed, t.Accent, t.Text)
      : _hover ? (t.ButtonHover, t.Accent, t.Text)
      : (t.Button, t.ButtonBorder, t.Text);

    using (var parentBack = new SolidBrush(Parent?.BackColor ?? t.Panel)) g.FillRectangle(parentBack, ClientRectangle);
    var box = new Rectangle(0, 0, Width - 1, Height - 1);
    using (var fill = new SolidBrush(back)) g.FillRectangle(fill, box);
    var outline = Focused && Enabled && !_hover && !Primary ? t.Accent : border;
    if (!outline.IsEmpty) using (var pen = new Pen(outline)) g.DrawRectangle(pen, box);

    if (Icon != ButtonIcon.None) { DrawIcon(g, text); return; }
    TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
      TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
  }

  /// <summary>The icon, centered, in the text color: a paper plane, a square, a plus.</summary>
  private void DrawIcon(Graphics g, Color color)
  {
    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
    float s = Math.Min(Width, Height) * 0.5f;          // icon size
    float cx = Width / 2f, cy = Height / 2f;
    using var brush = new SolidBrush(color);
    using var pen = new Pen(color, Math.Max(1.6f, s / 7f)) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
    switch (Icon)
    {
      case ButtonIcon.Send:
      {
        // Paper plane pointing right, with a notch at the back
        float l = cx - s / 2, r = cx + s / 2, t = cy - s * 0.42f, b = cy + s * 0.42f;
        g.FillPolygon(brush, new[]
        {
          new PointF(l, t), new PointF(r, cy), new PointF(l, b), new PointF(l + s * 0.22f, cy),
        });
        break;
      }
      case ButtonIcon.Stop:
      {
        float side = s * 0.72f;
        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        var box = new RectangleF(cx - side / 2, cy - side / 2, side, side);
        float d = side * 0.3f;
        path.AddArc(box.Left, box.Top, d, d, 180, 90);
        path.AddArc(box.Right - d, box.Top, d, d, 270, 90);
        path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
        path.AddArc(box.Left, box.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        g.FillPath(brush, path);
        break;
      }
      case ButtonIcon.New:
      {
        float h = s * 0.45f;
        g.DrawLine(pen, cx - h, cy, cx + h, cy);
        g.DrawLine(pen, cx, cy - h, cx, cy + h);
        break;
      }
    }
  }

  /// <summary>Mix <paramref name="a"/> toward <paramref name="b"/> by <paramref name="amount"/> (0..1).</summary>
  internal static Color Blend(Color a, Color b, double amount) => Color.FromArgb(
    (int)(a.R + (b.R - a.R) * amount), (int)(a.G + (b.G - a.G) * amount), (int)(a.B + (b.B - a.B) * amount));
}

/// <summary>Icons a <see cref="PaletteButton"/> can show instead of its text.</summary>
internal enum ButtonIcon { None, Send, Stop, New }

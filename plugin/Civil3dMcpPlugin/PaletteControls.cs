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

  protected override void WndProc(ref Message m)
  {
    base.WndProc(ref m);
    // Ask the host's dialog manager to pass Enter (and Tab, Esc…) through to the box
    if (m.Msg == WM_GETDLGCODE) m.Result = (IntPtr)(m.Result.ToInt64() | DLGC_WANTALLKEYS);
  }

  protected override bool IsInputKey(Keys keyData) =>
    (keyData & Keys.KeyCode) == Keys.Enter || base.IsInputKey(keyData);

  protected override bool ProcessDialogKey(Keys keyData)
  {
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
    if (e.KeyChar == '\r')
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
/// A push button drawn by the plugin. Civil 3D 2027 doesn't give the palette modern visual
/// styles, so a disabled standard button drew etched text (grey plus an offset white copy).
/// This one shows plain grey text when disabled, and simple hover and pressed states.
/// </summary>
internal sealed class PaletteButton : Button
{
  private static readonly Color Back = Color.FromArgb(0xFD, 0xFD, 0xFD);
  private static readonly Color Border = Color.FromArgb(0xC8, 0xC8, 0xC8);
  private static readonly Color HoverBack = Color.FromArgb(0xE5, 0xF1, 0xFB);
  private static readonly Color HoverBorder = Color.FromArgb(0x00, 0x78, 0xD4);
  private static readonly Color PressedBack = Color.FromArgb(0xCC, 0xE4, 0xF7);
  private static readonly Color PressedBorder = Color.FromArgb(0x00, 0x54, 0x99);
  private static readonly Color DisabledBack = Color.FromArgb(0xF4, 0xF4, 0xF4);
  private static readonly Color DisabledBorder = Color.FromArgb(0xDD, 0xDD, 0xDD);
  private static readonly Color DisabledText = Color.FromArgb(0xA0, 0xA0, 0xA0);

  private bool _hover, _pressed;

  public PaletteButton()
  {
    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
             ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
  }

  protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
  protected override void OnMouseLeave(EventArgs e) { _hover = _pressed = false; Invalidate(); base.OnMouseLeave(e); }
  protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
  protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
  protected override void OnEnabledChanged(EventArgs e) { _hover = _pressed = false; Invalidate(); base.OnEnabledChanged(e); }

  protected override void OnPaint(PaintEventArgs e)
  {
    var g = e.Graphics;
    (Color back, Color border, Color text) =
      !Enabled ? (DisabledBack, DisabledBorder, DisabledText)
      : _pressed ? (PressedBack, PressedBorder, ForeColor)
      : _hover ? (HoverBack, HoverBorder, ForeColor)
      : (Back, Border, ForeColor);

    using (var parentBack = new SolidBrush(Parent?.BackColor ?? SystemColors.Control)) g.FillRectangle(parentBack, ClientRectangle);
    var box = new Rectangle(0, 0, Width - 1, Height - 1);
    using (var fill = new SolidBrush(back)) g.FillRectangle(fill, box);
    using (var pen = new Pen(Focused && Enabled && !_hover ? HoverBorder : border)) g.DrawRectangle(pen, box);

    TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
      TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
  }
}

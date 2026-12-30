using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// Styles a dialog and its controls in the current theme, the way Autodesk's dialogs look: the
/// theme's surfaces and fonts, recessed text fields, flat buttons with one accent-filled primary
/// button, a dark title bar in dark themes. Works on standard WinForms controls, so every
/// dialog only needs one call; controls added later are styled too.
/// </summary>
internal static class DialogTheme
{
  /// <summary>Marks a control whose colors the themer must leave alone (set Tag to this).</summary>
  public static readonly object KeepColors = new();

  /// <summary>Theme <paramref name="form"/>. <paramref name="primary"/> is drawn as the accent button (default: the AcceptButton).</summary>
  public static void Apply(Form form, Button? primary = null)
  {
    var t = Theme.Current;
    form.Font = t.CreateFont();
    form.BackColor = t.Background;
    form.ForeColor = t.Text;
    DarkTitleBar(form, t.IsDark);
    var main = primary ?? form.AcceptButton as Button;
    ApplyTree(form, t, main);
    form.ControlAdded += (_, e) => { if (e.Control != null) ApplyTree(e.Control, Theme.Current, main); };
  }

  private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ComboBox, object> Drawn = new();

  /// <summary>
  /// A drop-down list drawn by us in the theme's colors. Left to Windows, the same flat combo came out dark in one
  /// place and white in another in the same dialog (Settings: Text size and Density white, Model dark).
  /// </summary>
  private static void DrawInTheme(ComboBox combo)
  {
    if (combo.DropDownStyle != ComboBoxStyle.DropDownList || combo.DrawMode != DrawMode.Normal || Drawn.TryGetValue(combo, out _)) return;
    Drawn.Add(combo, new object());
    combo.DrawMode = DrawMode.OwnerDrawFixed;
    combo.ItemHeight = Math.Max(combo.ItemHeight, combo.Font.Height + 4);
    combo.DrawItem += (_, e) =>
    {
      var t = Theme.Current;
      bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
      bool selected = (e.State & DrawItemState.Selected) != 0 && !edit;
      using (var back = new SolidBrush(selected ? t.Selection : t.Field)) e.Graphics.FillRectangle(back, e.Bounds);
      if (e.Index < 0 || e.Index >= combo.Items.Count) return;
      var text = combo.GetItemText(combo.Items[e.Index]);
      var bounds = new Rectangle(e.Bounds.X + 3, e.Bounds.Y, e.Bounds.Width - 3, e.Bounds.Height);
      TextRenderer.DrawText(e.Graphics, text, combo.Font, bounds, selected ? t.SelectionText : combo.Enabled ? t.Text : t.Disabled,
        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    };
  }

  /// <summary>Theme one control and everything under it.</summary>
  public static void ApplyTree(Control root, PaletteTheme t, Button? primary = null)
  {
    ApplyOne(root, t, primary);
    foreach (Control child in root.Controls) ApplyTree(child, t, primary);
  }

  private static void ApplyOne(Control c, PaletteTheme t, Button? primary)
  {
    if (ReferenceEquals(c.Tag, KeepColors)) return;
    switch (c)
    {
      case Button b:
        StyleButton(b, t, b == primary);
        break;
      case LinkLabel link:
        link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = t.Link;
        link.DisabledLinkColor = t.Disabled;
        link.ForeColor = t.Text;
        link.BackColor = Color.Transparent;
        break;
      case Label label:
        // Hints written in GrayText become the theme's detail color
        label.ForeColor = IsGray(label.ForeColor) ? t.TextDetail : t.Text;
        if (label.BackColor != Color.Transparent && !IsRule(label)) label.BackColor = Color.Transparent;
        if (IsRule(label)) label.BackColor = t.FieldBorder;
        break;
      case TextBoxBase box:
        box.BackColor = box is TextBox { ReadOnly: true, Multiline: true } or RichTextBox { ReadOnly: true } ? t.Code : t.Field;
        box.ForeColor = t.Text;
        if (box.BorderStyle == BorderStyle.Fixed3D) box.BorderStyle = BorderStyle.FixedSingle;
        if (box.Multiline) ScrollBarTheme.Follow(box);
        break;
      case ListBox list:
        list.BackColor = t.Field;
        list.ForeColor = t.Text;
        list.BorderStyle = BorderStyle.FixedSingle;
        ScrollBarTheme.Follow(list);
        break;
      case ComboBox combo:
        combo.FlatStyle = FlatStyle.Flat;
        combo.BackColor = t.Field;
        combo.ForeColor = t.Text;
        DrawInTheme(combo);
        break;
      case NumericUpDown number:
        number.BackColor = t.Field;
        number.ForeColor = t.Text;
        number.BorderStyle = BorderStyle.FixedSingle;
        break;
      case CheckBox or RadioButton:
        c.ForeColor = t.Text;
        c.BackColor = Color.Transparent;
        break;
      case TreeView tree:
        tree.BackColor = t.Field;
        tree.ForeColor = t.Text;
        tree.LineColor = t.FieldBorder;
        ScrollBarTheme.Follow(tree);
        break;
      case ListView view:
        view.BackColor = t.Field;
        view.ForeColor = t.Text;
        ScrollBarTheme.Follow(view);
        break;
      case ToolStrip strip:
        strip.Renderer = PaletteRenderer.Instance;
        strip.BackColor = t.Panel;
        strip.ForeColor = t.Text;
        break;
      case SplitContainer split:
        split.BackColor = t.FieldBorder;   // the splitter line
        split.Panel1.BackColor = split.Panel2.BackColor = t.Background;
        break;
      case Panel or TableLayoutPanel or FlowLayoutPanel or GroupBox or TabPage or UserControl:
        // Containers take the dialog's surface (scrolling ones get matching scroll bars)
        if (c.BackColor != Color.Transparent) c.BackColor = t.Background;
        c.ForeColor = t.Text;
        if (c is ScrollableControl { AutoScroll: true }) ScrollBarTheme.Follow(c);
        break;
    }
  }

  /// <summary>Flat buttons: the primary one filled with the accent color, the rest outlined.</summary>
  public static void StyleButton(Button b, PaletteTheme t, bool primary)
  {
    if (b is PaletteButton pb) { pb.Primary = primary; pb.Invalidate(); return; }
    b.FlatStyle = FlatStyle.Flat;
    b.UseVisualStyleBackColor = false;
    b.BackColor = primary ? t.Accent : t.Button;
    b.ForeColor = primary ? t.AccentText : t.Text;
    b.FlatAppearance.BorderColor = primary ? t.Accent : t.ButtonBorder;
    b.FlatAppearance.MouseOverBackColor = primary ? t.AccentHover : t.ButtonHover;
    b.FlatAppearance.MouseDownBackColor = primary ? PaletteButton.Blend(t.Accent, Color.Black, 0.2) : t.ButtonPressed;
  }

  private static bool IsGray(Color c) =>
    c == SystemColors.GrayText || c.ToArgb() == SystemColors.GrayText.ToArgb() ||
    c.ToArgb() == Themes.Classic.TextDetail.ToArgb() || c.ToArgb() == Themes.Classic.TextMuted.ToArgb() ||
    c.ToArgb() == Theme.Current.TextDetail.ToArgb() || c.ToArgb() == Theme.Current.TextMuted.ToArgb();

  /// <summary>A 1-2 px label used as a horizontal rule.</summary>
  private static bool IsRule(Label l) => !l.AutoSize && l.Height <= 2 && string.IsNullOrEmpty(l.Text);

  // ---- Dark title bar ------------------------------------------------------------

  [DllImport("dwmapi.dll")]
  private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

  /// <summary>Windows 10 20H1+ / 11: a dark caption to match a dark theme.</summary>
  public static void DarkTitleBar(Form form, bool dark)
  {
    void Set()
    {
      try
      {
        int on = dark ? 1 : 0;
        if (DwmSetWindowAttribute(form.Handle, 20, ref on, sizeof(int)) != 0)
          DwmSetWindowAttribute(form.Handle, 19, ref on, sizeof(int));   // older builds used 19
      }
      catch { /* not supported: default caption */ }
    }
    if (form.IsHandleCreated) Set();
    else form.HandleCreated += (_, _) => Set();
  }
}

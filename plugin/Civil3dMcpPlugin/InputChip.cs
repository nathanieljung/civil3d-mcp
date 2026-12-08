using System.Drawing;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// A small chip for the row above the palette's input box, e.g. "3 selected objects  ✕".
/// Clicking ✕ raises <see cref="Dismissed"/>; the owner decides what that means.
/// With a <see cref="Preview"/>, hovering the chip shows the picture.
/// </summary>
internal sealed class InputChip : FlowLayoutPanel
{
  private bool _active = true;

  private readonly Label _text;
  private readonly Label _close;
  private readonly ToolTip _tip = new();
  private readonly ImageTip _previewTip = new();
  private Image? _preview;

  /// <summary>A picture shown above the chip while the mouse is over it (null for none).</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public Image? Preview
  {
    get => _preview;
    set
    {
      _preview = value;
      _previewTip.Hide();
      if (value != null) _tip.SetToolTip(_text, null);
    }
  }

  /// <summary>Line under the preview picture.</summary>
  [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
  public string? PreviewCaption { get; set; }

  /// <summary>Raised when the user clicks ✕.</summary>
  public event Action? Dismissed;

  /// <summary>Raised when the user clicks the chip's text.</summary>
  public event Action? TextClicked;

  public InputChip()
  {
    AutoSize = true;
    AutoSizeMode = AutoSizeMode.GrowAndShrink;
    WrapContents = false;
    Margin = new Padding(0, 0, 4, 2);
    Padding = new Padding(4, 1, 2, 1);
    Visible = false;

    SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
    _text = new Label { AutoSize = true, Margin = new Padding(0, 2, 2, 0), UseMnemonic = false, BackColor = Color.Transparent };
    // (Artifakt Element has no ✕; a symbol font draws it the same in every theme)
    _close = new Label { AutoSize = true, Text = "✕", Margin = new Padding(2, 2, 0, 0), Cursor = Cursors.Hand, BackColor = Color.Transparent,
                         Font = new Font("Segoe UI Symbol", 8f) };
    _close.Click += (_, _) => Dismissed?.Invoke();
    _text.Click += (_, _) => TextClicked?.Invoke();
    foreach (var c in new Control[] { this, _text, _close })
    {
      c.MouseEnter += (_, _) => ShowPreview();
      c.MouseLeave += (_, _) => HidePreviewIfOutside();
    }
    _text.Click += (_, _) => _previewTip.Hide();
    VisibleChanged += (_, _) => { if (!Visible) _previewTip.Hide(); };
    Controls.Add(_text);
    Controls.Add(_close);
    SetActive(true);
    Theme.Changed += OnThemeChanged;
  }

  private void OnThemeChanged(PaletteTheme old, PaletteTheme now) => SetActive(_active);

  public void SetText(string text, string? tooltip = null)
  {
    _text.Text = text;
    _tip.SetToolTip(_text, tooltip);
  }

  /// <summary>Active chips are blue; inactive (excluded) ones are gray.</summary>
  public void SetActive(bool active)
  {
    _active = active;
    var t = Theme.Current;
    Invalidate();
    _text.ForeColor = active ? t.ChipText : t.ChipOffText;
    _close.ForeColor = active ? t.ChipText : t.ChipOffText;
    _close.Visible = active;
  }

  /// <summary>A rounded pill on the row's color (the panel itself stays the row's color).</summary>
  protected override void OnPaintBackground(PaintEventArgs e)
  {
    var t = Theme.Current;
    using (var row = new SolidBrush(Parent?.BackColor ?? t.Panel)) e.Graphics.FillRectangle(row, ClientRectangle);
    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
    var r = new Rectangle(0, 0, Width - 1, Height - 1);
    using var path = new System.Drawing.Drawing2D.GraphicsPath();
    int d = Math.Min(8, r.Height);
    path.AddArc(r.Left, r.Top, d, d, 180, 90);
    path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
    path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
    path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
    path.CloseFigure();
    using var fill = new SolidBrush(_active ? t.ChipBack : t.ChipOffBack);
    e.Graphics.FillPath(fill, path);
  }

  private void ShowPreview()
  {
    if (_preview == null || !IsHandleCreated) return;
    try { _previewTip.Show(_preview, PreviewCaption, this, ClientRectangle, _preview); }
    catch { /* a preview is a nicety */ }
  }

  /// <summary>Moving between the chip's parts raises MouseLeave too: hide only when the mouse left the chip.</summary>
  private void HidePreviewIfOutside()
  {
    if (!ClientRectangle.Contains(PointToClient(Cursor.Position))) _previewTip.Hide();
  }

  protected override void Dispose(bool disposing)
  {
    if (disposing)
    {
      Theme.Changed -= OnThemeChanged;
      _tip.Dispose();
      _previewTip.Dispose();
    }
    base.Dispose(disposing);
  }
}

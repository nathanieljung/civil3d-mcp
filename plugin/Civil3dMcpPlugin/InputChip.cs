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
  private static readonly Color OnBack = Color.FromArgb(0xE8, 0xF0, 0xFA);
  private static readonly Color OnText = Color.FromArgb(0x1F, 0x4E, 0x8C);
  private static readonly Color OffBack = Color.FromArgb(0xF0, 0xF0, 0xF0);
  private static readonly Color OffText = Color.FromArgb(0x8A, 0x8A, 0x8A);

  private readonly Label _text;
  private readonly Label _close;
  private readonly ToolTip _tip = new();
  private readonly ToolTip _previewTip = new() { OwnerDraw = true, InitialDelay = 250, ReshowDelay = 100, AutoPopDelay = 30000 };
  private Image? _preview;
  private const int PreviewMaxWidth = 420, PreviewMaxHeight = 320, CaptionHeight = 22;

  /// <summary>A picture shown while the mouse is over the chip (null for none).</summary>
  public Image? Preview
  {
    get => _preview;
    set
    {
      _preview = value;
      // An owner-drawn tooltip: a separate popup window didn't show inside the AutoCAD palette
      _previewTip.SetToolTip(_text, value == null ? null : " ");
      _previewTip.SetToolTip(this, value == null ? null : " ");
      if (value != null) _tip.SetToolTip(_text, null);
    }
  }

  /// <summary>Line under the preview picture.</summary>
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

    _text = new Label { AutoSize = true, Margin = new Padding(0, 2, 2, 0), UseMnemonic = false };
    _close = new Label { AutoSize = true, Text = "✕", Margin = new Padding(2, 2, 0, 0), Cursor = Cursors.Hand };
    _close.Click += (_, _) => Dismissed?.Invoke();
    _text.Click += (_, _) => TextClicked?.Invoke();
    _previewTip.Popup += OnPreviewPopup;
    _previewTip.Draw += OnPreviewDraw;
    Controls.Add(_text);
    Controls.Add(_close);
    SetActive(true);
  }

  public void SetText(string text, string? tooltip = null)
  {
    _text.Text = text;
    _tip.SetToolTip(_text, tooltip);
  }

  /// <summary>Active chips are blue; inactive (excluded) ones are gray.</summary>
  public void SetActive(bool active)
  {
    BackColor = active ? OnBack : OffBack;
    _text.ForeColor = active ? OnText : OffText;
    _close.ForeColor = active ? OnText : OffText;
    _close.Visible = active;
  }

  private Size PreviewImageSize()
  {
    if (_preview == null) return Size.Empty;
    double scale = Math.Min(1.0, Math.Min((double)PreviewMaxWidth / _preview.Width, (double)PreviewMaxHeight / _preview.Height));
    return new Size(Math.Max(1, (int)(_preview.Width * scale)), Math.Max(1, (int)(_preview.Height * scale)));
  }

  private void OnPreviewPopup(object? sender, PopupEventArgs e)
  {
    if (_preview == null) { e.Cancel = true; return; }
    var size = PreviewImageSize();
    int captionHeight = string.IsNullOrEmpty(PreviewCaption) ? 0 : CaptionHeight;
    e.ToolTipSize = new Size(Math.Max(size.Width, 200) + 8, size.Height + captionHeight + 8);
  }

  private void OnPreviewDraw(object? sender, DrawToolTipEventArgs e)
  {
    var g = e.Graphics;
    g.FillRectangle(Brushes.White, e.Bounds);
    if (_preview != null)
    {
      var size = PreviewImageSize();
      g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
      g.DrawImage(_preview, new Rectangle(4, 4, size.Width, size.Height));
      if (!string.IsNullOrEmpty(PreviewCaption))
      {
        var captionBox = new Rectangle(4, 4 + size.Height, e.Bounds.Width - 8, CaptionHeight);
        TextRenderer.DrawText(g, PreviewCaption, Font, captionBox, Color.FromArgb(0x55, 0x55, 0x55),
          TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
      }
    }
    using var pen = new Pen(Color.FromArgb(0xB0, 0xB0, 0xB0));
    g.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
  }

  protected override void Dispose(bool disposing)
  {
    if (disposing)
    {
      _tip.Dispose();
      _previewTip.Dispose();
    }
    base.Dispose(disposing);
  }
}

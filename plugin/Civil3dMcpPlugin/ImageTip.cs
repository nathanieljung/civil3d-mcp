using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// A picture with a caption, shown as an owner-drawn tooltip next to a part of a control:
/// above it when there is room, else below, and always kept on the screen. (A separate
/// popup window didn't show inside the AutoCAD palette; tooltips do.)
/// </summary>
internal sealed class ImageTip : IDisposable
{
  public const int MaxWidth = 420, MaxHeight = 320;
  private const int CaptionHeight = 22, Pad = 4, Gap = 4;

  private readonly ToolTip _tip = new() { OwnerDraw = true, UseAnimation = false, UseFading = false };
  private Image? _image;
  private string? _caption;
  private Font _font = SystemFonts.DefaultFont;
  private Control? _shownOn;
  private object? _key;

  public ImageTip()
  {
    _tip.Popup += (_, e) => e.ToolTipSize = TipSize();
    _tip.Draw += OnDraw;
  }

  /// <summary>
  /// Show <paramref name="image"/> next to <paramref name="anchor"/> (client coordinates of
  /// <paramref name="control"/>). Calls with the same <paramref name="key"/> while shown do nothing.
  /// </summary>
  public void Show(Image image, string? caption, Control control, Rectangle anchor, object key)
  {
    if (_shownOn == control && Equals(_key, key)) return;
    Hide();
    _image = image;
    _caption = caption;
    _font = control.Font;

    var size = TipSize();
    var screen = Screen.FromControl(control).WorkingArea;
    var a = control.RectangleToScreen(anchor);
    int x = Math.Max(screen.Left, Math.Min(a.Left, screen.Right - size.Width));
    int y = a.Top - size.Height - Gap;                       // above, normally
    if (y < screen.Top) y = a.Bottom + Gap;                  // no room: below
    y = Math.Max(screen.Top, Math.Min(y, screen.Bottom - size.Height));

    _shownOn = control;
    _key = key;
    _tip.Show(" ", control, control.PointToClient(new Point(x, y)));
  }

  public void Hide()
  {
    if (_shownOn == null) return;
    try { _tip.Hide(_shownOn); } catch { }
    _shownOn = null;
    _key = null;
  }

  /// <summary>A copy of <paramref name="image"/> no larger than the tip shows it.</summary>
  public static Bitmap Thumbnail(Image image)
  {
    double scale = Math.Min(1.0, Math.Min((double)MaxWidth / image.Width, (double)MaxHeight / image.Height));
    var size = new Size(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
    var thumb = new Bitmap(size.Width, size.Height);
    using var g = Graphics.FromImage(thumb);
    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    g.DrawImage(image, new Rectangle(Point.Empty, size));
    return thumb;
  }

  private Size ImageSize()
  {
    if (_image == null) return Size.Empty;
    double scale = Math.Min(1.0, Math.Min((double)MaxWidth / _image.Width, (double)MaxHeight / _image.Height));
    return new Size(Math.Max(1, (int)(_image.Width * scale)), Math.Max(1, (int)(_image.Height * scale)));
  }

  private Size TipSize()
  {
    var image = ImageSize();
    int caption = string.IsNullOrEmpty(_caption) ? 0 : CaptionHeight;
    return new Size(Math.Max(image.Width, 200) + 2 * Pad, image.Height + caption + 2 * Pad);
  }

  private void OnDraw(object? sender, DrawToolTipEventArgs e)
  {
    var g = e.Graphics;
    g.FillRectangle(Brushes.White, e.Bounds);
    if (_image != null)
    {
      var size = ImageSize();
      g.InterpolationMode = InterpolationMode.HighQualityBicubic;
      g.DrawImage(_image, new Rectangle(Pad, Pad, size.Width, size.Height));
      if (!string.IsNullOrEmpty(_caption))
      {
        var box = new Rectangle(Pad, Pad + size.Height, e.Bounds.Width - 2 * Pad, CaptionHeight);
        TextRenderer.DrawText(g, _caption, _font, box, Color.FromArgb(0x55, 0x55, 0x55),
          TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
      }
    }
    using var pen = new Pen(Color.FromArgb(0xB0, 0xB0, 0xB0));
    g.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
  }

  public void Dispose() => _tip.Dispose();
}

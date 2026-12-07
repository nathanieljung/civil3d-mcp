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
  private ImagePopup? _popup;

  /// <summary>A picture shown while the mouse is over the chip (null for none).</summary>
  public Image? Preview { get; set; }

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
    _text.MouseEnter += (_, _) => ShowPreview();
    _text.MouseLeave += (_, _) => HidePreview();
    _text.Click += (_, _) => HidePreview();
    VisibleChanged += (_, _) => { if (!Visible) HidePreview(); };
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

  private void ShowPreview()
  {
    if (Preview == null || !IsHandleCreated) return;
    try
    {
      _popup ??= new ImagePopup();
      _popup.Show(Preview, PreviewCaption, _text.RectangleToScreen(_text.ClientRectangle));
    }
    catch
    {
      // A preview is a nicety; never let it break the palette
    }
  }

  private void HidePreview()
  {
    try { _popup?.Hide(); } catch { }
  }

  protected override void Dispose(bool disposing)
  {
    if (disposing)
    {
      _tip.Dispose();
      _popup?.Dispose();
    }
    base.Dispose(disposing);
  }

  /// <summary>Borderless window with a picture and a caption, shown next to the chip without taking focus.</summary>
  private sealed class ImagePopup : Form
  {
    private const int MaxWidth = 420, MaxHeight = 320;
    private readonly PictureBox _picture = new() { SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill };
    private readonly Label _caption = new()
    {
      Dock = DockStyle.Bottom, AutoSize = false, Height = 20, TextAlign = ContentAlignment.MiddleLeft,
      ForeColor = Color.FromArgb(0x55, 0x55, 0x55), Padding = new Padding(4, 0, 4, 0),
    };

    public ImagePopup()
    {
      FormBorderStyle = FormBorderStyle.None;
      ShowInTaskbar = false;
      StartPosition = FormStartPosition.Manual;
      TopMost = true;
      BackColor = Color.White;
      Padding = new Padding(1);
      Controls.Add(_picture);
      Controls.Add(_caption);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
      get
      {
        var cp = base.CreateParams;
        cp.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x00000080 /* WS_EX_TOOLWINDOW */;
        cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
        return cp;
      }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
      base.OnPaint(e);
      using var pen = new Pen(Color.FromArgb(0xB0, 0xB0, 0xB0));
      e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    public void Show(Image image, string? caption, Rectangle anchor)
    {
      _picture.Image = image;
      _caption.Text = caption ?? "";
      _caption.Visible = !string.IsNullOrEmpty(caption);

      double scale = Math.Min(1.0, Math.Min((double)MaxWidth / image.Width, (double)MaxHeight / image.Height));
      int width = Math.Max(160, (int)(image.Width * scale)) + 2;
      int height = (int)(image.Height * scale) + 2 + (_caption.Visible ? _caption.Height : 0);
      Size = new Size(width, height);

      // Above the chip if it fits, else below; kept on the chip's screen
      var screen = Screen.FromRectangle(anchor).WorkingArea;
      int x = Math.Max(screen.Left, Math.Min(anchor.Left, screen.Right - width));
      int y = anchor.Top - height - 4;
      if (y < screen.Top) y = Math.Min(anchor.Bottom + 4, screen.Bottom - height);
      Location = new Point(x, y);

      if (!Visible) Show();
      Invalidate();
    }
  }
}

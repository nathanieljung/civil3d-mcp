using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// "Show Claude the screen": the Attach view button takes a picture of the current drawing
/// view and adds a chip; the next message carries the picture. Hovering the chip shows it,
/// clicking the chip's text retakes it. Without it, Claude only knows the drawing through queries.
/// Hovering "[view attached]" on a sent message in the conversation shows the picture that went with it.
/// </summary>
internal sealed class ViewImageFeature : IPaletteFeature
{
  /// <summary>Longest side of the image; larger images are scaled down by the API anyway.</summary>
  private const int MaxSide = 1568;

  private const string Caption = "Goes with your next message · click the chip to retake";
  private const string Marker = "[view attached]";
  private const string TurnImageKey = "viewImage.picture";

  private readonly ImageTip _logTip = new();
  private Bitmap? _sentPicture;   // set by BeforeLaunch, attached to the task in TurnStarted

  private readonly InputChip _chip = new();
  private ClaudePaletteControl? _palette;
  private ToolStripButton? _button;

  /// <summary>The picture waiting to be sent (PNG, base64), or null.</summary>
  private string? _pending;
  private Bitmap? _preview;

  public int Order => 50;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    _chip.SetText("Current view attached");
    _chip.PreviewCaption = Caption;
    _chip.Dismissed += Clear;
    _chip.TextClicked += () => { Capture(); palette.FocusInput(); };
    palette.AddInputAccessory(_chip);

    _button = new ToolStripButton("Attach view")
    {
      ToolTipText = "Take a picture of the current drawing view to send with your next message.\n" +
                    "Hover the chip above the input box to see it; click the button again to remove it.",
    };
    _button.Click += (_, _) =>
    {
      if (_pending != null) Clear(); else Capture();
      palette.FocusInput();
    };
    palette.AddToolbarItem(_button, ToolbarSlot.AttachView);

    palette.Conversation.TurnStarted += turn =>
    {
      if (_sentPicture == null) return;
      // Only on the message it went with (a launch can still be cancelled after BeforeLaunch)
      if (turn.Prompt.StartsWith(Marker, StringComparison.Ordinal)) turn.Data[TurnImageKey] = _sentPicture;
      _sentPicture = null;
    };
    var log = palette.ConversationView;
    log.MouseMove += (_, e) => HoverLog(palette, e.Location);
    log.MouseLeave += (_, _) => _logTip.Hide();
    log.MouseWheel += (_, _) => _logTip.Hide();
  }

  public IEnumerable<SlashCommand> SlashCommands => new[]
  {
    new SlashCommand("attach", "Attach a picture of the current view", args =>
    {
      if (args.Equals("clear", StringComparison.OrdinalIgnoreCase)) Clear(); else Capture();
      _palette?.FocusInput();
    })
    {
      ArgumentHint = "[clear]",
      Choices = SlashChoice.FirstArg("clear|Remove the attached view"),
      Preview = args => args.Equals("clear", StringComparison.OrdinalIgnoreCase)
        ? (_pending != null ? "Remove the attached view." : "No view is attached.")
        : _pending != null
          ? "A view is attached. Run again to retake it, or add \"clear\" to remove it."
          : "Take a picture of the current drawing view to send with your next message.",
      NeedsIdle = false,
    },
  };

  /// <summary>Over "[view attached]" of a sent message: show the picture that was sent.</summary>
  private void HoverLog(ClaudePaletteControl palette, Point location)
  {
    try
    {
      if (palette.Conversation.PromptAt(location) is { } hit
          && hit.Index < Marker.Length
          && hit.Turn.Prompt.StartsWith(Marker, StringComparison.Ordinal)
          && hit.Turn.Data.TryGetValue(TurnImageKey, out var value) && value is Image picture)
      {
        _logTip.Show(picture, $"The view sent with task {hit.Turn.Number}", palette.ConversationView, hit.Line, hit.Turn);
        return;
      }
    }
    catch
    {
      // Hover is a nicety
    }
    _logTip.Hide();
  }

  /// <summary>Take the picture now (UI thread) and show the chip.</summary>
  private void Capture()
  {
    var doc = App.DocumentManager.MdiActiveDocument;
    if (doc == null)
    {
      _palette?.AppendError("No drawing is open, so there is no view to attach.");
      return;
    }

    try
    {
      using Bitmap image = CaptureView(doc);
      using var stream = new MemoryStream();
      image.Save(stream, ImageFormat.Png);
      var preview = ImageTip.Thumbnail(image);

      _pending = Convert.ToBase64String(stream.ToArray());
      SetPreview(preview);
      _chip.Visible = true;
      if (_button != null) _button.Checked = true;
    }
    catch (Exception ex)
    {
      _palette?.AppendError($"Could not capture the drawing view ({ex.Message}).");
    }
  }

  private void Clear()
  {
    _pending = null;
    SetPreview(null);
    _chip.Visible = false;
    if (_button != null) _button.Checked = false;
  }

  private void SetPreview(Bitmap? preview)
  {
    var old = _preview;
    _preview = preview;
    _chip.Preview = preview;
    old?.Dispose();
  }

  public void BeforeLaunch(LaunchContext launch)
  {
    if (_pending == null) return;
    var data = _pending;
    // The task keeps its own copy for hovering later (the chip's is disposed when it clears)
    _sentPicture = _preview != null ? new Bitmap(_preview) : null;
    // One picture per capture: later messages don't resend it
    ClaudePalette.Post(_ => Clear());
    _pending = null;

    var shown = launch.DisplayText ?? launch.Prompt;
    launch.Content.Add(new JsonObject
    {
      ["type"] = "image",
      ["source"] = new JsonObject
      {
        ["type"] = "base64",
        ["media_type"] = "image/png",
        ["data"] = data,
      },
    });
    launch.SystemPrompt.Add("The user attached an image of the current Civil 3D drawing view to this message.");
    launch.DisplayText = Marker + " " + shown;
  }

  /// <summary>The active view as a bitmap, with the drawing window's aspect ratio.</summary>
  private static Bitmap CaptureView(Document doc)
  {
    // The current view's width/height in drawing units has the same aspect ratio as the window
    double aspect = 1.6;
    try
    {
      using var view = doc.Editor.GetCurrentView();
      if (view.Width > 0 && view.Height > 0) aspect = view.Width / view.Height;
    }
    catch
    {
      // Keep the default aspect ratio
    }

    uint width, height;
    if (aspect >= 1) { width = MaxSide; height = (uint)Math.Max(1, Math.Round(MaxSide / aspect)); }
    else { height = MaxSide; width = (uint)Math.Max(1, Math.Round(MaxSide * aspect)); }

    return doc.CapturePreviewImage(width, height)
           ?? throw new InvalidOperationException("Civil 3D returned no image");
  }
}

using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// "Show Claude the screen": the Attach view button adds a chip, and the next message
/// carries a picture of the current drawing view. Without it, Claude only knows the
/// drawing through queries.
/// </summary>
internal sealed class ViewImageFeature : IPaletteFeature
{
  /// <summary>Longest side of the image; larger images are scaled down by the API anyway.</summary>
  private const int MaxSide = 1568;

  private readonly InputChip _chip = new();
  private bool _attached;

  public int Order => 50;

  public void Attach(ClaudePaletteControl palette)
  {
    _chip.SetText("Current view attached", "A picture of the drawing view goes with your next message. Click ✕ to remove it.");
    _chip.Dismissed += () => SetAttached(false);
    palette.AddInputAccessory(_chip);

    var button = new ToolStripButton("Attach view")
    {
      ToolTipText = "Send a picture of the current drawing view with your next message.",
    };
    button.Click += (_, _) => { SetAttached(!_attached); palette.FocusInput(); };
    palette.AddToolbarItem(button);
  }

  private void SetAttached(bool attached)
  {
    _attached = attached;
    _chip.Visible = attached;
  }

  public void BeforeLaunch(LaunchContext launch)
  {
    if (!_attached) return;
    // One picture per click: the view is captured now, so later messages don't resend it
    SetAttached(false);

    var doc = App.DocumentManager.MdiActiveDocument;
    if (doc == null)
    {
      ClaudePalette.Post(c => c.AppendError("No drawing is open, so no view was attached."));
      return;
    }

    string base64;
    try
    {
      base64 = CaptureView(doc);
    }
    catch (Exception ex)
    {
      var message = ex.Message;
      ClaudePalette.Post(c => c.AppendError($"Could not capture the drawing view ({message}). Sent without it."));
      return;
    }

    var shown = launch.DisplayText ?? launch.Prompt;
    launch.Content.Add(new JsonObject
    {
      ["type"] = "image",
      ["source"] = new JsonObject
      {
        ["type"] = "base64",
        ["media_type"] = "image/png",
        ["data"] = base64,
      },
    });
    launch.SystemPrompt.Add("The user attached an image of the current Civil 3D drawing view to this message.");
    launch.DisplayText = "[view attached] " + shown;
  }

  /// <summary>The active view as a PNG (base64), with the drawing window's aspect ratio.</summary>
  private static string CaptureView(Document doc)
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

    using Bitmap image = doc.CapturePreviewImage(width, height)
      ?? throw new InvalidOperationException("Civil 3D returned no image");
    using var stream = new MemoryStream();
    image.Save(stream, ImageFormat.Png);
    return Convert.ToBase64String(stream.ToArray());
  }
}

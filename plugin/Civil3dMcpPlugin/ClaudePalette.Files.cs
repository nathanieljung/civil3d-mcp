using System.Drawing;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// Files given to the palette (docs/features/file-uploads.md): dropped anywhere on it (the conversation page,
/// the message box, the toolbar…) or pasted into the message box. The palette only reports them; FileAttachFeature
/// decides what to do. The spike (2026-12-30) found every drop reaches the palette, .dwg files included: AutoCAD
/// doesn't take drops aimed at it.
/// </summary>
internal sealed partial class ClaudePaletteControl
{
  /// <summary>Files dropped on the palette or pasted into the message box: their full paths (UI thread).</summary>
  internal event Action<string[]>? FilesGiven;

  /// <summary>A picture pasted into the message box with no text on the clipboard (UI thread; the receiver owns it).</summary>
  internal event Action<Image>? ImagePasted;

  private void EnableFileDrops()
  {
    AcceptDrops(this);
    _conversation.FilesDropped += paths => FilesGiven?.Invoke(paths);
    _input.PasteIntercept = TakePaste;
  }

  /// <summary>Drops on <paramref name="control"/> and everything in it, now and added later.</summary>
  private void AcceptDrops(Control control)
  {
    // The WebView2 page takes its own drops (the page sends them; see ConversationLog.FilesDropped)
    if (control.GetType().Name == "WebView2") return;
    try { control.AllowDrop = true; }
    catch (Exception ex) { PluginLog.Write($"Palette: drops on {control.GetType().Name} can't be turned on: {ex.Message}"); return; }
    control.DragEnter += OnDragOver;
    control.DragOver += OnDragOver;
    control.DragDrop += OnDragDrop;
    foreach (Control child in control.Controls) AcceptDrops(child);
    control.ControlAdded += (_, e) => { if (e.Control != null) AcceptDrops(e.Control); };
  }

  private static void OnDragOver(object? sender, DragEventArgs e) =>
    e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;

  private void OnDragDrop(object? sender, DragEventArgs e)
  {
    if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths) FilesGiven?.Invoke(paths);
  }

  /// <summary>
  /// The message row's controls for /doctor: each one's type, visibility, bounds, window handle and parent, to find
  /// out why the message box stopped drawing (seen once, 2026-12-30, after a paste into the drawing).
  /// </summary>
  internal string LayoutReport()
  {
    var lines = new List<string> { $"  Palette {Bounds}, handle {IsHandleCreated}, focus in palette {ContainsFocus}" };
    void Walk(Control c, int depth)
    {
      lines.Add($"  {new string(' ', depth * 2)}{c.GetType().Name}: visible {c.Visible}, bounds {c.Bounds}, handle {c.IsHandleCreated}" +
        (c.IsDisposed ? ", DISPOSED" : "") + (c.Dock != DockStyle.None ? $", dock {c.Dock}" : ""));
      foreach (Control child in c.Controls) Walk(child, depth + 1);
    }
    Walk(_bottom, 0);
    lines.Add($"  Message box: parent {(_input.Parent?.GetType().Name ?? "none")}, disposed {_input.IsDisposed}, handle {_input.IsHandleCreated}, " +
      $"bounds {_input.Bounds}, text length {_input.TextLength}");
    return string.Join("\n", lines);
  }

  /// <summary>Ctrl+V in the message box: files copied in Explorer, or a picture, are attached instead of pasted.</summary>
  private bool TakePaste()
  {
    try
    {
      if (Clipboard.ContainsFileDropList())
      {
        var paths = Clipboard.GetFileDropList().Cast<string>().ToArray();
        if (paths.Length == 0 || FilesGiven == null) return false;
        FilesGiven.Invoke(paths);
        return true;
      }
      // Text wins: Excel and Word put a picture of the copied cells next to the text
      if (Clipboard.ContainsImage() && !Clipboard.ContainsText() && ImagePasted != null && Clipboard.GetImage() is { } image)
      {
        ImagePasted.Invoke(image);
        return true;
      }
    }
    catch (Exception ex)
    {
      PluginLog.Write("Palette: reading the clipboard failed: " + ex.Message);
    }
    return false;
  }
}

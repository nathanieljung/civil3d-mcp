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
    GuardMessageBox();
  }

  private ToolStripDropDownButton? _attach;
  private readonly Dictionary<ToolStripItem, int> _attachOrder = new();

  /// <summary>
  /// Add an entry to the toolbar's Attach menu (Current view, Files…), placed by <paramref name="order"/>. The
  /// button is created with the first entry; what is attached shows as chips above the message box.
  /// </summary>
  internal void AddAttachItem(ToolStripMenuItem item, int order)
  {
    if (_attach == null)
    {
      _attach = new ToolStripDropDownButton("Attach")
      {
        ToolTipText = "Send the current view or files with your next message.\n" +
                      "You can also drop files anywhere on the palette, or paste them into the message box.",
      };
      AddToolbarItem(_attach, ToolbarSlot.AttachView);
    }
    _attachOrder[item] = order;
    int index = 0;
    var items = _attach.DropDownItems;
    while (index < items.Count && _attachOrder.TryGetValue(items[index], out int other) && other <= order) index++;
    items.Insert(index, item);
  }

  private bool _healing;

  /// <summary>
  /// The message box's frame was seen hidden with its window destroyed (2026-12-30: files pasted into the palette,
  /// then Ctrl+V in the drawing), while the rest of the palette was fine, so the box was gone until Civil 3D
  /// restarted. Log who hid or destroyed it (the stack), and build the window again.
  /// </summary>
  private void GuardMessageBox()
  {
    if (_input.Parent is not { } frame) return;
    frame.VisibleChanged += (_, _) =>
    {
      if (!frame.Visible && !_healing && !IsDisposed && Visible)
        PluginLog.Write("Message box frame hidden. Stack:\n" + Environment.StackTrace);
    };
    frame.HandleDestroyed += (_, _) =>
    {
      if (IsDisposed || Disposing || frame.RecreatingHandle || _healing) return;
      PluginLog.Write($"Message box frame window destroyed (palette handle {IsHandleCreated}, row handle {_bottom.IsHandleCreated}). Stack:\n" + Environment.StackTrace);
      BeginHeal(frame);
    };
  }

  private void BeginHeal(Control frame)
  {
    if (!IsHandleCreated) return;   // the whole palette is going: nothing to put back
    BeginInvoke(() =>
    {
      // Only when the row around it is still there (not a palette closing or docking)
      if (IsDisposed || frame.IsDisposed || frame.IsHandleCreated || !_bottom.IsHandleCreated) return;
      _healing = true;
      try
      {
        frame.Visible = true;
        _input.Visible = true;
        frame.CreateControl();
        _bottom.PerformLayout();
        frame.Invalidate(true);
        PluginLog.Write($"Message box put back (frame handle {frame.IsHandleCreated}, box handle {_input.IsHandleCreated}).");
      }
      catch (Exception ex)
      {
        PluginLog.Write("Message box couldn't be put back: " + ex);
      }
      finally
      {
        _healing = false;
      }
    });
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

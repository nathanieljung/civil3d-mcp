using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// SPIKE (docs/features/file-uploads.md, phase 0), removed before merge: does a file dropped on the palette
/// reach its controls, or does AutoCAD take it? Turns on drops for every control in the palette and writes what
/// arrives (on which control, which formats, which paths) to the conversation and the plugin log. Drops on the
/// WebView2 conversation page come through <see cref="WebConversationView.FilesDropped"/>.
/// </summary>
internal sealed class DropSpikeFeature : IPaletteFeature
{
  private ClaudePaletteControl? _palette;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    Hook(palette);
    WebConversationView.FilesDropped += paths => Report("conversation page (WebView2)", paths);
  }

  private void Hook(Control control)
  {
    if (control is not Microsoft.Web.WebView2.WinForms.WebView2)
    {
      try { control.AllowDrop = true; }
      catch (Exception ex) { PluginLog.Write($"Drop spike: AllowDrop on {Name(control)} failed: {ex.Message}"); }
      control.DragEnter += (_, e) =>
      {
        var formats = e.Data?.GetFormats() ?? Array.Empty<string>();
        e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        PluginLog.Write($"Drop spike: DragEnter on {Name(control)}, formats {string.Join(", ", formats)}");
      };
      control.DragDrop += (_, e) =>
      {
        var paths = e.Data?.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>();
        Report(Name(control), paths);
      };
    }
    foreach (Control child in control.Controls) Hook(child);
    control.ControlAdded += (_, e) => { if (e.Control != null) Hook(e.Control); };
  }

  private void Report(string where, IReadOnlyList<string> paths)
  {
    var text = $"Drop spike: {paths.Count} file(s) dropped on {where}: " +
      string.Join("; ", paths.Select(p => File.Exists(p) ? $"{p} ({new FileInfo(p).Length / 1024} KB)" : p));
    PluginLog.Write(text);
    _palette?.BeginInvoke(() => _palette.AppendInfo(text));
  }

  private static string Name(Control c) => c.GetType().Name + (string.IsNullOrEmpty(c.Name) ? "" : $" \"{c.Name}\"");
}

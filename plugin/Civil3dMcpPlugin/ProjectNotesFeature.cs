using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// Project notes: standards Claude follows for a project (layer names, label styles,
/// naming, client conventions). A "claude-notes.md" in the drawing's folder or one of
/// its parents applies to that project; notes.md in the palette's work folder applies
/// to every drawing. Both go into the system prompt of each turn.
/// </summary>
internal sealed class ProjectNotesFeature : IPaletteFeature
{
  public const string ProjectFileName = "claude-notes.md";
  private const string PersonalFileName = "notes.md";

  /// <summary>How many parent folders above the drawing's folder are searched.</summary>
  private const int ParentLevels = 4;

  /// <summary>Each notes file is cut off here so a runaway file can't flood the prompt.</summary>
  private const int MaxChars = 20_000;

  private ToolStripDropDownButton? _button;

  // "drawing|notes" pairs already announced in the palette this session
  private readonly HashSet<string> _announced = new(StringComparer.OrdinalIgnoreCase);

  public int Order => 50;

  // ---- Launch ----------------------------------------------------------------

  public void BeforeLaunch(LaunchContext launch)
  {
    var project = FindProjectNotes(launch.Drawing);
    if (project != null && ReadNotes(project) is { } projectText)
    {
      launch.SystemPrompt.Add(
        $"Project notes from {project} (the project's standards: follow them, e.g. layer names, label styles, " +
        "naming and client conventions, unless the user says otherwise):\n" + projectText);

      if (_announced.Add(launch.Drawing + "|" + project))
      {
        var path = project;
        ClaudePalette.Post(c => c.AppendInfo($"Using project notes from {path}"));
      }
    }

    var personal = PersonalNotesPath;
    if (File.Exists(personal) && ReadNotes(personal) is { } personalText)
    {
      launch.SystemPrompt.Add(
        $"The user's own notes for all drawings, from {personal} (follow them unless the user says otherwise; " +
        "project notes win where they disagree):\n" + personalText);
    }
  }

  /// <summary>The notes text, or null when empty or unreadable. Long files are cut off, saying so.</summary>
  private static string? ReadNotes(string path)
  {
    try
    {
      var text = File.ReadAllText(path).Trim();
      if (text.Length == 0) return null;
      if (text.Length > MaxChars)
      {
        text = text[..MaxChars] + $"\n[Notes truncated: only the first {MaxChars:N0} characters are included.]";
      }
      return text;
    }
    catch
    {
      return null;
    }
  }

  // ---- Finding the notes ------------------------------------------------------

  private static string PersonalNotesPath => Path.Combine(ClaudePaths.WorkDir, PersonalFileName);

  /// <summary>The folder of a saved drawing, or null for no drawing or an unsaved one ("Drawing1.dwg").</summary>
  private static string? DrawingFolder(string drawing)
  {
    try
    {
      if (string.IsNullOrEmpty(drawing) || !Path.IsPathRooted(drawing) || !File.Exists(drawing)) return null;
      return Path.GetDirectoryName(drawing);
    }
    catch
    {
      return null;
    }
  }

  /// <summary>The nearest claude-notes.md: the drawing's folder, then up to four parents.</summary>
  internal static string? FindProjectNotes(string drawing)
  {
    var dir = DrawingFolder(drawing);
    for (int i = 0; i <= ParentLevels && dir != null; i++)
    {
      var candidate = Path.Combine(dir, ProjectFileName);
      try { if (File.Exists(candidate)) return candidate; } catch { }
      dir = Path.GetDirectoryName(dir);
    }
    return null;
  }

  private static string ActiveDrawing
  {
    get
    {
      try { return App.DocumentManager.MdiActiveDocument?.Name ?? ""; }
      catch { return ""; }
    }
  }

  // ---- Toolbar menu -----------------------------------------------------------

  public void Attach(ClaudePaletteControl palette)
  {
    var menu = new ContextMenuStrip { ShowItemToolTips = true };
    _button = new ToolStripDropDownButton("Notes") { DropDown = menu, ForeColor = Color.FromArgb(0x6B, 0x6B, 0x6B) };
    menu.Opening += (_, _) => RebuildMenu(menu);
    palette.AddToolbarItem(_button);

    // Keep the button's text in step with the active drawing
    try { App.DocumentManager.DocumentActivated += (_, _) => UiThread.Post(UpdateButton); } catch { }
    palette.BusyChanged += _ => UpdateButton();
    UpdateButton();
  }

  private void UpdateButton()
  {
    if (_button == null) return;
    var project = FindProjectNotes(ActiveDrawing);
    bool personal = File.Exists(PersonalNotesPath);
    _button.Text = project != null ? "Notes (project)" : personal ? "Notes (mine)" : "Notes";
    var tip = new List<string>();
    tip.Add(project != null ? $"Project notes: {project}" : "No project notes for this drawing.");
    if (personal) tip.Add($"Your notes: {PersonalNotesPath}");
    _button.ToolTipText = string.Join("\n", tip);
  }

  private void RebuildMenu(ContextMenuStrip menu)
  {
    UpdateButton();
    var items = menu.Items;
    items.Clear();

    var drawing = ActiveDrawing;
    var folder = DrawingFolder(drawing);
    var project = FindProjectNotes(drawing);

    items.Add(new ToolStripMenuItem(project != null ? "Edit project notes…" : "Create project notes…", null, (_, _) => EditProjectNotes(drawing))
    {
      Enabled = folder != null,
      ToolTipText = folder == null
        ? "Save the drawing first: project notes live next to it."
        : project ?? $"Create {ProjectFileName} for this drawing's project.",
    });
    items.Add(new ToolStripMenuItem("Edit my notes (all drawings)…", null, (_, _) => EditPersonalNotes())
    {
      ToolTipText = PersonalNotesPath,
    });
    items.Add(new ToolStripMenuItem("Open notes folder", null, (_, _) => OpenFolder(project != null ? Path.GetDirectoryName(project) : folder))
    {
      Enabled = folder != null,
      ToolTipText = project != null ? Path.GetDirectoryName(project) : folder,
    });
    items.Add(new ToolStripSeparator());
    items.Add(new ToolStripMenuItem(
      $"Claude follows {ProjectFileName} from the drawing's folder\n(or up to {ParentLevels} folders above it) and your own notes.\nChanges apply to your next message.")
    {
      Enabled = false,
      Font = new Font("Segoe UI", 8f, FontStyle.Italic),
    });
  }

  private void EditProjectNotes(string drawing)
  {
    var existing = FindProjectNotes(drawing);
    if (existing != null)
    {
      OpenInNotepad(existing);
      return;
    }

    var folder = DrawingFolder(drawing);
    if (folder == null) return;

    var answer = MessageBox.Show(
      $"There are no project notes for this drawing yet.\n\n" +
      $"Yes: create {ProjectFileName} in the drawing's folder:\n{folder}\n\n" +
      "No: choose another folder, e.g. the project root, so the notes apply to every drawing below it.",
      "Create project notes", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
    if (answer == DialogResult.Cancel) return;

    if (answer == DialogResult.No)
    {
      using var dialog = new FolderBrowserDialog
      {
        Description = "Folder for the project notes (they apply to drawings in this folder and its subfolders)",
        UseDescriptionForTitle = true,
        SelectedPath = folder,
      };
      if (dialog.ShowDialog() != DialogResult.OK) return;
      folder = dialog.SelectedPath;
    }

    var path = Path.Combine(folder, ProjectFileName);
    if (CreateFromTemplate(path, ProjectTemplate)) OpenInNotepad(path);
    UpdateButton();
  }

  private void EditPersonalNotes()
  {
    var path = PersonalNotesPath;
    if (File.Exists(path) || CreateFromTemplate(path, PersonalTemplate)) OpenInNotepad(path);
    UpdateButton();
  }

  private static bool CreateFromTemplate(string path, string template)
  {
    try
    {
      if (!File.Exists(path)) File.WriteAllText(path, template.Replace("\n", "\r\n"), new UTF8Encoding(false));
      return true;
    }
    catch (Exception ex)
    {
      MessageBox.Show($"Could not create {path}:\n{ex.Message}", "Notes", MessageBoxButtons.OK, MessageBoxIcon.Warning);
      return false;
    }
  }

  private static void OpenInNotepad(string path)
  {
    try
    {
      var psi = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
      psi.ArgumentList.Add(path);
      Process.Start(psi);
    }
    catch (Exception ex)
    {
      MessageBox.Show($"Could not open {path}:\n{ex.Message}", "Notes", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
  }

  private static void OpenFolder(string? folder)
  {
    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
    try
    {
      var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
      psi.ArgumentList.Add(folder);
      Process.Start(psi);
    }
    catch { }
  }

  private const string ProjectTemplate =
    "# Project notes for Claude\n" +
    "\n" +
    "Claude reads this file for every drawing in this folder and the folders below it.\n" +
    "Write short, plain rules. Delete the headings you don't need.\n" +
    "\n" +
    "## Layers\n" +
    "- e.g. Proposed curb: C-ROAD-CURB; existing: V-ROAD-CURB\n" +
    "\n" +
    "## Label styles\n" +
    "- e.g. Alignments: \"Major and Minor Stations\"\n" +
    "\n" +
    "## Naming\n" +
    "- e.g. Alignments: CL-<street name>; profiles: <alignment>-FG\n" +
    "\n" +
    "## Units and datum\n" +
    "- e.g. US survey feet, NAD83 State Plane, NAVD88\n" +
    "\n" +
    "## Client preferences\n" +
    "- \n" +
    "\n" +
    "## Don'ts\n" +
    "- e.g. Don't edit objects in the existing-conditions xref\n";

  private const string PersonalTemplate =
    "# My notes for Claude (all drawings)\n" +
    "\n" +
    "Claude reads this file for every drawing. Project notes (claude-notes.md) win where they disagree.\n" +
    "\n" +
    "## How I like to work\n" +
    "- e.g. Ask before erasing anything\n" +
    "\n" +
    "## Standards I use everywhere\n" +
    "- \n";
}

using System.Drawing;
using System.Windows.Forms;
using ToolStep = Civil3DMcpPlugin.ConversationLog.ToolStep;

namespace Civil3DMcpPlugin;

/// <summary>Asks for a name, a description and which of a turn's change steps to save as a command.</summary>
internal sealed class SaveCommandForm : Form
{
  private readonly TextBox _name;
  private readonly TextBox _description;
  private readonly CheckedListBox _steps;
  private readonly Label _error;
  private readonly IReadOnlyList<ToolStep> _stepList;

  /// <summary>The command to save, once the user clicked Save and everything checked out.</summary>
  public SavedCommand? Result { get; private set; }

  public SaveCommandForm(IReadOnlyList<ToolStep> steps, string prompt, string? drawing)
  {
    _stepList = steps;
    Text = "Save as command";
    StartPosition = FormStartPosition.CenterScreen;
    Size = new Size(560, 480);
    MinimumSize = new Size(420, 380);
    ShowInTaskbar = false;
    MinimizeBox = false;
    MaximizeBox = false;
    Font = new Font("Segoe UI", 9f);
    Load += (_, _) => DialogTheme.Apply(this);
    Padding = new Padding(10);

    Label Caption(string text) => new() { Text = text, Dock = DockStyle.Top, Height = 22, TextAlign = ContentAlignment.BottomLeft };

    _name = new TextBox { Dock = DockStyle.Top, CharacterCasing = CharacterCasing.Upper, MaxLength = SavedCommands.MaxNameLength };
    _description = new TextBox { Dock = DockStyle.Top, Text = ConversationLog.FirstLine(prompt, 200) };
    _steps = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
    for (int i = 0; i < steps.Count; i++) _steps.Items.Add($"{i + 1}. {steps[i].Text}", true);

    var note = new Label
    {
      Dock = DockStyle.Bottom,
      Height = 50,
      ForeColor = SystemColors.GrayText,
      Padding = new Padding(0, 6, 0, 0),
      Text = "Type the name in Civil 3D to run these steps again, on whatever drawing is open. " +
             "Saved commands run without the approval dialog, since you saved them yourself. " +
             "Only the changes are saved, not Claude's reasoning: steps that relied on earlier answers may need a look first.",
    };
    _error = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Theme.Current.Error, Tag = DialogTheme.KeepColors };

    var save = new Button { Text = "Save", AutoSize = true, DialogResult = DialogResult.None };
    save.Click += (_, _) => TrySave(prompt, drawing);
    var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
    var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 4, 0, 0) };
    buttons.Controls.AddRange(new Control[] { cancel, save });
    AcceptButton = save;
    CancelButton = cancel;

    // Docked controls stack in reverse order of adding
    Controls.Add(_steps);
    Controls.Add(Caption("Steps to include (changes to the drawing):"));
    Controls.Add(_description);
    Controls.Add(Caption("Description:"));
    Controls.Add(_name);
    Controls.Add(Caption("Command name (letters, digits, _):"));
    Controls.Add(_error);
    Controls.Add(note);
    Controls.Add(buttons);
  }

  private void TrySave(string prompt, string? drawing)
  {
    var name = _name.Text.Trim().ToUpperInvariant();
    if (!SavedCommands.IsValidName(name))
    {
      ShowError($"Use 1-{SavedCommands.MaxNameLength} letters, digits or _, starting with a letter.");
      return;
    }
    if (SavedCommands.IsTakenByAutoCad(name))
    {
      ShowError($"{name} is already a Civil 3D command or alias. Pick another name.");
      return;
    }

    var chosen = _steps.CheckedIndices.Cast<int>().Select(i => _stepList[i]).ToList();
    if (chosen.Count == 0)
    {
      ShowError("Pick at least one step.");
      return;
    }

    if (SavedCommands.Exists(name) &&
        MessageBox.Show(this, $"A saved command named {name} already exists. Replace it?", "Save as command",
          MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
    {
      return;
    }

    Result = new SavedCommand(
      name,
      _description.Text.Trim().Length > 0 ? _description.Text.Trim() : name,
      DateTime.Now,
      string.IsNullOrEmpty(drawing) ? null : drawing,
      prompt.Length > 0 ? prompt : null,
      chosen.Select(s => new SavedStep(s.Text, s.Code!)).ToList());
    DialogResult = DialogResult.OK;
  }

  private void ShowError(string text)
  {
    _error.Text = text;
    System.Media.SystemSounds.Beep.Play();
  }
}

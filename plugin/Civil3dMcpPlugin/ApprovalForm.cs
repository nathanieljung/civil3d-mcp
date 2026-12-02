using System.Drawing;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// Modal dialog asking the user to approve a tool call requested by a Claude
/// session started from the CLAUDE command. Deny is the default/escape action;
/// Enter does not approve, so a stray keypress can't change the drawing.
/// </summary>
internal sealed class ApprovalForm : Form
{
  public ApprovalForm(string heading, string details, string body)
  {
    Text = "Claude: approve this action?";
    StartPosition = FormStartPosition.CenterScreen;
    Size = new Size(780, 540);
    MinimumSize = new Size(480, 320);
    ShowInTaskbar = false;
    MinimizeBox = false;
    Font = new Font("Segoe UI", 9f);

    var headingLabel = new Label
    {
      Text = heading,
      Dock = DockStyle.Top,
      AutoSize = false,
      Height = 28,
      Font = new Font("Segoe UI", 11f, FontStyle.Bold),
      Padding = new Padding(8, 6, 8, 0),
    };

    var detailsLabel = new Label
    {
      Text = details,
      Dock = DockStyle.Top,
      AutoSize = false,
      Height = 44,
      Padding = new Padding(8, 4, 8, 4),
    };

    var bodyBox = new TextBox
    {
      Text = body.Replace("\r\n", "\n").Replace("\n", "\r\n"),
      Dock = DockStyle.Fill,
      Multiline = true,
      ReadOnly = true,
      ScrollBars = ScrollBars.Both,
      WordWrap = false,
      Font = new Font("Consolas", 9.5f),
      BackColor = SystemColors.Window,
    };

    var approve = new Button { Text = "Approve", DialogResult = DialogResult.Yes, AutoSize = true, Padding = new Padding(10, 2, 10, 2) };
    var deny = new Button { Text = "Deny", DialogResult = DialogResult.No, AutoSize = true, Padding = new Padding(10, 2, 10, 2) };

    var buttons = new FlowLayoutPanel
    {
      Dock = DockStyle.Bottom,
      FlowDirection = FlowDirection.RightToLeft,
      Height = 44,
      Padding = new Padding(8),
    };
    buttons.Controls.Add(deny);
    buttons.Controls.Add(approve);

    // Fill control first so it is docked last
    Controls.Add(bodyBox);
    Controls.Add(buttons);
    Controls.Add(detailsLabel);
    Controls.Add(headingLabel);

    CancelButton = deny;
    Shown += (_, _) => deny.Focus();
  }
}

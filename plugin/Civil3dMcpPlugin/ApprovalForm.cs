using System.Drawing;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// Modal dialog asking the user to approve a tool call requested by a Claude
/// session started from the CLAUDE command. Deny is the default/escape action;
/// Enter does not approve, so a stray keypress can't change the drawing.
/// For drawing scripts it also offers to approve the rest of the message or the
/// conversation (see <see cref="ApprovalPolicy"/>); <see cref="Scope"/> says which.
/// </summary>
internal sealed class ApprovalForm : Form
{
  /// <summary>What an approval covers (only meaningful when the result is Yes).</summary>
  public ApprovalScope Scope { get; private set; } = ApprovalScope.Once;

  /// <param name="reason">Why this asks although approval is lowered (e.g. "this script deletes objects").</param>
  /// <param name="canWiden">Offer "approve the rest of this message / conversation".</param>
  public ApprovalForm(string heading, string details, string body, string? reason = null, bool canWiden = false)
  {
    Text = "Claude: approve this action?";
    StartPosition = FormStartPosition.CenterScreen;
    Size = new Size(820, 540);
    MinimumSize = new Size(560, 320);
    ShowInTaskbar = false;
    MinimizeBox = false;
    Font = new Font("Segoe UI", 9f);

    var headingLabel = new Label
    {
      Text = heading,
      Dock = DockStyle.Top,
      AutoSize = false,
      Height = 28,
      Font = Theme.Current.CreateFont(FontStyle.Bold, Theme.Current.FontSize + 2),
      Padding = new Padding(8, 6, 8, 0),
    };

    var reasonLabel = reason == null ? null : new Label
    {
      Text = $"⚠ Asking because {reason}.",
      Dock = DockStyle.Top,
      AutoSize = false,
      Height = 22,
      ForeColor = Theme.Current.Warning,
      Font = Theme.Current.CreateFont(FontStyle.Bold),
      Tag = DialogTheme.KeepColors,
      Padding = new Padding(8, 3, 8, 0),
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
      Font = Theme.Current.CreateCodeFont(),
    };

    Button Make(string text, DialogResult result, ApprovalScope scope)
    {
      var button = new Button { Text = text, DialogResult = result, AutoSize = true, Padding = new Padding(10, 2, 10, 2) };
      button.Click += (_, _) => Scope = scope;
      return button;
    }
    var approve = Make("Approve", DialogResult.Yes, ApprovalScope.Once);
    var deny = Make("Deny", DialogResult.No, ApprovalScope.Once);

    var buttons = new FlowLayoutPanel
    {
      Dock = DockStyle.Bottom,
      FlowDirection = FlowDirection.RightToLeft,
      Height = 44,
      Padding = new Padding(8),
    };
    buttons.Controls.Add(deny);
    if (canWiden)
    {
      var conversation = Make("Approve all in this conversation", DialogResult.Yes, ApprovalScope.RestOfConversation);
      var message = Make("Approve rest of this message", DialogResult.Yes, ApprovalScope.RestOfMessage);
      var tips = new ToolTip();
      tips.SetToolTip(message, "This and Claude's other changes until its reply ends run without asking." +
                               (reason == null ? "" : "\nRisky scripts still ask."));
      tips.SetToolTip(conversation, "Changes run without asking until you start a New conversation." +
                                    (reason == null ? "" : "\nRisky scripts still ask."));
      buttons.Controls.Add(conversation);
      buttons.Controls.Add(message);
    }
    buttons.Controls.Add(approve);

    // Fill control first so it is docked last
    Controls.Add(bodyBox);
    Controls.Add(buttons);
    Controls.Add(detailsLabel);
    if (reasonLabel != null) Controls.Add(reasonLabel);
    Controls.Add(headingLabel);

    CancelButton = deny;
    Shown += (_, _) => deny.Focus();

    // Approve is drawn as the primary button; Deny keeps focus, so Enter never approves
    var headingFont = headingLabel.Font;
    DialogTheme.Apply(this, primary: approve);
    headingLabel.Font = headingFont;
    bodyBox.Font = Theme.Current.CreateCodeFont();
  }
}

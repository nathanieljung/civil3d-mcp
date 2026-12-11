using System.Drawing;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// While a Claude script waits for the user to finish in Civil 3D, a prompt above the input says
/// what it's waiting for and when it will be dropped, with choices: wait longer, drop the script
/// now, or cancel the user's command so the script runs (for a command started by mistake).
/// Not a dialog, so it never gets in the way of the command the user is finishing.
/// </summary>
internal sealed class ScriptWaitFeature : IPaletteFeature
{
  private static ScriptWaitFeature? _instance;

  private readonly Panel _panel = new() { Visible = false, Margin = new Padding(0, 0, 0, 4), Padding = new Padding(6, 4, 6, 4) };
  private readonly Label _message = new() { AutoSize = true, UseMnemonic = false, Margin = Padding.Empty };
  private readonly FlowLayoutPanel _actions = new() { AutoSize = true, WrapContents = true, Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 0) };
  private readonly LinkLabel _force;
  private readonly System.Windows.Forms.Timer _clock = new() { Interval = 1000 };
  private ScriptWatch? _watch;

  public int Order => 36;

  public ScriptWaitFeature()
  {
    _instance = this;
    LinkLabel Action(string text, Action<ScriptWatch> act)
    {
      var link = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(0, 0, 12, 0) };
      link.LinkClicked += (_, _) => { if (_watch is { } w) { act(w); Refresh(); } };
      return link;
    }
    _actions.Controls.Add(Action("Wait 1 more min", w => w.Extend(TimeSpan.FromMinutes(1))));
    _actions.Controls.Add(Action("Wait 5 more min", w => w.Extend(TimeSpan.FromMinutes(5))));
    _actions.Controls.Add(Action("Drop the script", w => w.Drop()));
    _force = Action("Cancel my command and run it", w => w.Force());
    _actions.Controls.Add(_force);

    var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
    stack.Controls.Add(_message);
    stack.Controls.Add(_actions);
    _panel.Controls.Add(stack);
    _panel.Paint += (_, e) =>
    {
      using var pen = new Pen(Theme.Current.NoticeBorder);
      e.Graphics.DrawRectangle(pen, 0, 0, _panel.Width - 1, _panel.Height - 1);
    };
    _clock.Tick += (_, _) => Refresh();
    ApplyColors();
    Theme.Changed += (_, _) => ApplyColors();
  }

  private void ApplyColors()
  {
    var t = Theme.Current;
    _panel.BackColor = t.NoticeBack;
    _message.ForeColor = t.NoticeText;
    foreach (var link in _actions.Controls.OfType<LinkLabel>())
    {
      link.LinkColor = link.ActiveLinkColor = t.Link;
      link.DisabledLinkColor = t.Disabled;
    }
    _panel.Invalidate();
  }

  public void Attach(ClaudePaletteControl palette)
  {
    palette.AddInputAccessory(_panel);
    // Full width of the row, wrapping its text
    void Fit()
    {
      if (_panel.Parent is not { } row) return;
      int width = Math.Max(120, row.ClientSize.Width - row.Padding.Horizontal - 2);
      _message.MaximumSize = new Size(width - _panel.Padding.Horizontal, 0);
      _actions.MaximumSize = new Size(width - _panel.Padding.Horizontal, 0);
      var content = _panel.Controls[0].GetPreferredSize(new Size(width - _panel.Padding.Horizontal, 0));
      _panel.Size = new Size(width, content.Height + _panel.Padding.Vertical);
    }
    _panel.ParentChanged += (_, _) => { if (_panel.Parent != null) _panel.Parent.Resize += (_, _) => Fit(); Fit(); };
    _panel.VisibleChanged += (_, _) => Fit();
    _fit = Fit;
  }

  private Action? _fit;

  /// <summary>Show the prompt for <paramref name="watch"/> (any thread).</summary>
  public static void Show(ScriptWatch watch) => UiThread.Post(() =>
  {
    if (_instance is not { } self) return;
    self._watch = watch;
    self.Refresh();
    self._panel.Visible = true;
    self._clock.Start();
  });

  /// <summary>Hide the prompt if it's showing <paramref name="watch"/> (any thread).</summary>
  public static void Hide(ScriptWatch watch) => UiThread.Post(() =>
  {
    if (_instance is not { } self || self._watch != watch) return;
    self._watch = null;
    self._clock.Stop();
    self._panel.Visible = false;
  });

  private void Refresh()
  {
    if (_watch is not { } w) return;
    var left = w.Remaining;
    string when = w.Forced ? "Cancelling your command so it can run…"
      : w.Dropped ? "Dropping it…"
      : left <= TimeSpan.Zero ? "Dropping it now."
      : $"It will be dropped in {(left.TotalSeconds < 60 ? $"{Math.Ceiling(left.TotalSeconds):0}s" : $"{left.TotalMinutes:0.#} min")} if you're still busy.";
    _message.Text = $"Claude's change \"{w.Description}\" is waiting because {w.Reason}. {when}";
    // Only the user's own command can be cancelled, not another Claude script
    _force.Visible = w.CanForce;
    _actions.Enabled = !w.Forced && !w.Dropped;
    _fit?.Invoke();
  }
}

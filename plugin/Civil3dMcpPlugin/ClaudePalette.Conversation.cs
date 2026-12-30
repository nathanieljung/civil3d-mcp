using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>Which control draws the conversation: the WebView2 page, or the classic RichTextBox.</summary>
internal sealed partial class ClaudePaletteControl
{
  /// <summary>
  /// The WebView2 page, or null with the reason. Out of line: if the WebView2 assemblies can't
  /// load, the exception comes from the call (which the constructor catches), not from compiling it.
  /// </summary>
  [MethodImpl(MethodImplOptions.NoInlining)]
  private static IConversationPage? CreatePage(Action<string> onFailed, out string? reason) =>
    WebConversationView.TryCreate(onFailed, out reason);

  /// <summary>The classic view: a RichTextBox with the palette's click, cursor and menu handling.</summary>
  private ConversationBox CreateClassicView()
  {
    var theme = Theme.Current;
    var box = new ConversationBox
    {
      Dock = DockStyle.Fill,
      ReadOnly = true,
      BorderStyle = BorderStyle.None,
      BackColor = theme.Background,
      ForeColor = theme.Text,
      // Set explicitly so a palette font change never resets the conversation's formatting
      Font = theme.CreateFont(),
      DetectUrls = true,
      HideSelection = false,
      ContextMenuStrip = _logMenu,
    };
    _log = box;

    // Click a work line ("▸ Read the drawing (4)") to list its steps, or a step to open its code
    box.MouseUp += (_, e) =>
    {
      if (e.Button != MouseButtons.Left || box.SelectionLength > 0) return;
      // After a click on a line or link, the cursor goes back to the message box: every edit of the
      // conversation costs 10 to 35 times more while it has the focus (measured with PaletteBench),
      // so streaming stayed slow until the user clicked back. Not when the click opened a window
      // (the step viewer has the focus then), and not for clicks on plain text (Ctrl+A, selecting)
      if (_conversation.ClickAt(e.Location) && box.Focused) BeginInvoke(new Action(FocusInput));
    };
    box.MouseMove += (_, e) => box.Cursor = _conversation.IsOverClickable(e.Location) ? Cursors.Hand : Cursors.IBeam;
    ScrollBarTheme.Follow(box);
    return box;
  }

  /// <summary>WebView2 failed after the palette opened: swap in the classic view and re-draw the conversation there.</summary>
  private void FallBackToClassic(string reason)
  {
    if (IsDisposed || !_conversation.IsPage) return;
    var page = _conversation.View;
    // The log needs the box before CreateClassicView's handlers can run
    var box = CreateClassicView();
    box.CodeSpans = _conversation.InlineCodeSpans;
    box.CodeBlocks = _conversation.CodeBlockSpans;
    _logHost.Controls.Remove(page);
    _logHost.Controls.Add(box);
    _conversation.FallBackTo(box);
    page.Dispose();
    AppendError("The new conversation view couldn't start, so the classic view is used: " + reason);
  }
}

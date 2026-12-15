using System.Drawing;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// History menu: start a new conversation, resume a recent one (its past turns are
/// replayed into the palette), and export or copy the conversation as Markdown.
/// </summary>
internal sealed class ConversationHistoryFeature : IPaletteFeature
{
  private const int MenuEntries = 15;

  private ClaudePaletteControl? _palette;
  private readonly ContextMenuStrip _menu = new() { ShowItemToolTips = true };

  // What the turn being launched is about, until its init event says which session it is
  private readonly object _gate = new();
  private (string Title, string Drawing, string? PreviousId)? _pending;

  /// <summary>Late, so the display text other features set (e.g. "[3 selected objects] …") is what gets recorded.</summary>
  public int Order => 900;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    var button = new ToolStripDropDownButton("History")
    {
      DropDown = _menu,
      ToolTipText = "Resume an earlier conversation, or export this one",
    };
    _menu.Opening += (_, _) => Rebuild();
    palette.AddToolbarItem(button, ToolbarSlot.History);
  }

  public bool AppliesToSlashCommands => true;   // /compact can give the conversation a new session id

  public void BeforeLaunch(LaunchContext launch)
  {
    var title = ConversationLog.FirstLine(launch.DisplayText ?? launch.Prompt, 80);
    var drawing = string.IsNullOrEmpty(launch.Drawing) ? "" : Path.GetFileName(launch.Drawing);
    lock (_gate) _pending = (title, drawing, launch.SessionId);
  }

  public void OnEvent(JsonObject evt)
  {
    if (evt["type"]?.ToString() != "system" || evt["subtype"]?.ToString() != "init") return;
    if (evt["session_id"]?.ToString() is not { Length: > 0 } sessionId) return;

    (string Title, string Drawing, string? PreviousId)? pending;
    lock (_gate) { pending = _pending; _pending = null; }
    if (pending is not { } p) return;   // one record per turn
    ConversationHistory.RecordTurn(sessionId, p.PreviousId, p.Title, p.Drawing);
  }

  // ---- Menu ------------------------------------------------------------------

  private enum MenuAction { New, Export, Copy, Clear }

  private void Rebuild()
  {
    var items = _menu.Items;
    items.Clear();
    bool busy = ClaudeSession.IsRunning;
    var current = ClaudeSession.CurrentSessionId;

    items.Add(Item("New conversation", MenuAction.New, enabled: !busy && current != null));
    items.Add(new ToolStripSeparator());
    items.Add(new ToolStripMenuItem("Recent conversations") { Enabled = false, Font = new Font(_menu.Font, FontStyle.Bold) });

    var recent = ConversationHistory.Recent(MenuEntries);
    if (recent.Count == 0) items.Add(Note("No conversations yet."));
    foreach (var entry in recent)
    {
      var title = entry.Title.Length > 45 ? entry.Title[..45].TrimEnd() + "…" : entry.Title;
      var text = $"{entry.LastUsed:MMM d} · {(title.Length > 0 ? title : "(untitled)")}" +
                 (entry.Drawing.Length > 0 ? $" · {entry.Drawing}" : "");
      var item = new ToolStripMenuItem(text.Replace("&", "&&"))
      {
        Tag = entry,
        Checked = entry.SessionId == current,
        Enabled = !busy,
        ToolTipText = $"{entry.Title}\nStarted {entry.Started:MMM d, h:mm tt} · {entry.Turns} message{(entry.Turns == 1 ? "" : "s")}" +
                      (entry.Drawing.Length > 0 ? $"\nDrawing: {entry.Drawing}" : "") +
                      (entry.SessionId == current ? "\nThis is the current conversation." : "\nClick to continue it."),
      };
      item.Click += (_, _) => Resume(entry);
      items.Add(item);
    }

    bool hasTurns = _palette?.Conversation.Turns.Count > 0;
    items.Add(new ToolStripSeparator());
    items.Add(Item("Export conversation…", MenuAction.Export, enabled: hasTurns));
    items.Add(Item("Copy conversation", MenuAction.Copy, enabled: hasTurns));
    items.Add(Item("Clear history", MenuAction.Clear, enabled: !ConversationHistory.IsEmpty));
    if (busy) items.Add(Note("Wait for Claude to finish to switch conversations."));
  }

  private ToolStripMenuItem Item(string text, MenuAction action, bool enabled)
  {
    var item = new ToolStripMenuItem(text) { Enabled = enabled };
    item.Click += (_, _) => Run(action);
    return item;
  }

  private static ToolStripMenuItem Note(string text) =>
    new(text) { Enabled = false, Font = new Font("Segoe UI", 8f, FontStyle.Italic) };

  private void Run(MenuAction action)
  {
    if (_palette == null) return;
    switch (action)
    {
      case MenuAction.New:
        ClaudeSession.ResetConversation();
        break;
      case MenuAction.Export:
        Export();
        break;
      case MenuAction.Copy:
        Clipboard.SetText(ToMarkdown(_palette.Conversation));
        break;
      case MenuAction.Clear:
        if (MessageBox.Show(
              "Clear the list of recent conversations?\n\nThis only clears the palette's list; Claude Code keeps its own records.",
              "Clear history", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
        {
          ConversationHistory.Clear();
        }
        break;
    }
  }

  private void Resume(HistoryEntry entry)
  {
    if (_palette == null || entry.SessionId == ClaudeSession.CurrentSessionId) return;
    ClaudeSession.ResumeSession(entry.SessionId, entry.Started, _palette.Conversation);
  }

  private void Export()
  {
    if (_palette == null) return;
    using var dialog = new SaveFileDialog
    {
      Title = "Export conversation",
      Filter = "Markdown (*.md)|*.md|Text (*.txt)|*.txt",
      FileName = $"Claude conversation {DateTime.Now:yyyy-MM-dd HHmm}.md",
    };
    if (dialog.ShowDialog() != DialogResult.OK) return;
    try
    {
      File.WriteAllText(dialog.FileName, ToMarkdown(_palette.Conversation), new UTF8Encoding(false));
    }
    catch (Exception ex)
    {
      MessageBox.Show($"Couldn't save the file: {ex.Message}", "Export conversation", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
  }

  // ---- Markdown --------------------------------------------------------------

  /// <summary>Each turn as the prompt, its steps (with the C# of Civil 3D steps) and Claude's recap.</summary>
  internal static string ToMarkdown(ConversationLog log)
  {
    var s = new StringBuilder();
    s.AppendLine("# Claude conversation");
    s.AppendLine();
    s.AppendLine($"Exported {DateTime.Now:MMMM d, yyyy h:mm tt}");

    foreach (var turn in log.Turns)
    {
      s.AppendLine();
      s.AppendLine("---");
      s.AppendLine();
      s.AppendLine($"**You:** {(turn.Prompt.Length > 0 ? turn.Prompt : "(no prompt)")}");

      var steps = turn.ToolSteps.ToList();
      // Replayed steps have no real timing, so their status leaves the duration out
      bool replayed = turn.Data.ContainsKey("history.replayed");
      if (steps.Count > 0)
      {
        s.AppendLine();
        foreach (var step in steps)
        {
          var status = replayed
            ? string.Join(", ", new[]
              {
                step.Approved == true ? "approved" : null,
                step.Approved == false ? "denied" : step.IsError ? "error: " + ConversationLog.ErrorSummary(step.Result ?? "", 60) : null,
              }.Where(x => x != null))
            : ConversationLog.StepStatus(step, live: false);
          s.AppendLine($"- {step.Text} ({step.ShortName}{(status.Length > 0 ? ", " + status : "")})");
          if (step.IsCivil3dCode)
          {
            s.AppendLine();
            s.AppendLine("  ```csharp");
            foreach (var line in step.Code!.Replace("\r\n", "\n").TrimEnd().Split('\n')) s.AppendLine("  " + line);
            s.AppendLine("  ```");
            s.AppendLine();
          }
        }
      }

      foreach (var error in turn.Errors)
      {
        s.AppendLine();
        s.AppendLine($"> Error: {error}");
      }

      var recap = turn.TextShown.Length > 0 ? turn.TextShown : turn.Text.ToString().Trim();
      if (recap.Length > 0)
      {
        s.AppendLine();
        s.AppendLine($"**Claude:** {recap}");
      }
    }
    return s.ToString();
  }
}

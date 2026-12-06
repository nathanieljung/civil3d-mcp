using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using App = Autodesk.AutoCAD.ApplicationServices.Application;
using Turn = Civil3DMcpPlugin.ConversationLog.Turn;
using TurnAction = Civil3DMcpPlugin.ConversationLog.TurnAction;

namespace Civil3DMcpPlugin;

/// <summary>
/// "Undo turn" link under a turn that changed the drawing. Before Claude's first change in a
/// turn, an UNDO mark is set; undoing runs UNDO Back, which returns to that mark.
///
/// UNDO Back only goes back to the most recent mark, so the links work as a stack: only the
/// newest turn that still has changes can be undone, and once it is, the turn before it can be.
/// </summary>
internal sealed class UndoTurnFeature : IPaletteFeature
{
  private const string DataKey = "undo-turn";

  private ClaudePaletteControl? _palette;

  /// <summary>Turns with committed changes, oldest first.</summary>
  private readonly List<Turn> _stack = new();

  /// <summary>Notes for Claude about undone turns, sent with the next message.</summary>
  private readonly List<string> _pendingNotes = new();

  private sealed class UndoInfo
  {
    public required Document Document;
    public int Committed;
    public bool Undone;
    public bool Closed;
    public bool Undoing;
    public TurnAction? Link;
  }

  public int Order => 10;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    CivilExecution.WriteStarting += OnWriteStarting;
    CivilExecution.WriteFinished += OnWriteFinished;
    palette.Conversation.TurnEnded += OnTurnEnded;
    App.DocumentManager.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
  }

  public void BeforeLaunch(LaunchContext launch)
  {
    if (_pendingNotes.Count == 0) return;
    // A new conversation never saw those changes, so the note only matters when continuing
    if (!launch.NewConversation) launch.SystemPrompt.AddRange(_pendingNotes);
    _pendingNotes.Clear();
  }

  // ---- Tracking writes ---------------------------------------------------------

  /// <summary>Main thread, command context, before the drawing is locked.</summary>
  private void OnWriteStarting(WriteOperation operation)
  {
    // Only writes Claude makes during a turn (not step viewer re-runs)
    var turn = _palette?.Conversation.LiveTurn;
    if (turn == null) return;
    // Already marked this turn. A write to another drawing in the same turn isn't covered by this undo.
    if (turn.Data.ContainsKey(DataKey)) return;

    operation.Document.Editor.Command("_.UNDO", "_Mark");
    turn.Data[DataKey] = new UndoInfo { Document = operation.Document };
  }

  private void OnWriteFinished(WriteOperation operation)
  {
    if (!operation.Committed) return;
    var turn = _palette?.Conversation.LiveTurn;
    if (turn == null || !turn.Data.TryGetValue(DataKey, out var value) || value is not UndoInfo info) return;
    if (info.Document == operation.Document) info.Committed++;
  }

  private void OnTurnEnded(Turn turn)
  {
    if (_palette == null || !turn.Data.TryGetValue(DataKey, out var value) || value is not UndoInfo info) return;
    if (info.Committed == 0) return;

    info.Link = _palette.Conversation.AddAction(turn, LinkText(info), Undo);
    _stack.Add(turn);
    UpdateLinks();
  }

  private void OnDocumentToBeDestroyed(object? sender, DocumentCollectionEventArgs e)
  {
    bool changed = false;
    foreach (var turn in _stack)
    {
      if (Info(turn) is { } info && info.Document == e.Document && !info.Closed)
      {
        info.Closed = true;
        changed = true;
      }
    }
    if (changed) UpdateLinks();
  }

  // ---- Links -------------------------------------------------------------------

  private static UndoInfo? Info(Turn turn) =>
    turn.Data.TryGetValue(DataKey, out var value) ? value as UndoInfo : null;

  private static string LinkText(UndoInfo info) =>
    info.Undone ? "Undone"
    : info.Closed ? "Undo turn (drawing closed)"
    : info.Undoing ? "Undoing…"
    : info.Committed == 1 ? "Undo turn (1 change)" : $"Undo turn ({info.Committed} changes)";

  /// <summary>The newest turn whose changes are still in its drawing: the only one UNDO Back can reach.</summary>
  private Turn? Top => _stack.LastOrDefault(t => Info(t) is { Undone: false, Closed: false });

  private void UpdateLinks()
  {
    if (_palette == null) return;
    var top = Top;
    foreach (var turn in _stack)
    {
      if (Info(turn) is not { Link: { } link } info) continue;
      var text = LinkText(info);
      bool enabled = turn == top && !info.Undoing;
      if (link.Text == text && link.Enabled == enabled) continue;
      link.Text = text;
      link.Enabled = enabled;
      _palette.Conversation.Refresh(turn);
    }
  }

  // ---- Undo --------------------------------------------------------------------

  private async void Undo(Turn turn)
  {
    var palette = _palette;
    if (palette == null || Info(turn) is not { } info || turn != Top) return;

    if (palette.IsBusy)
    {
      palette.AppendError("Wait for Claude to finish before undoing a turn.");
      return;
    }

    var name = SafeFileName(info.Document);
    if (App.DocumentManager.MdiActiveDocument != info.Document)
    {
      palette.AppendError($"Turn {turn.Number} changed {name}. Switch to that drawing to undo it.");
      return;
    }

    var answer = MessageBox.Show(palette,
      $"Roll {name} back to before Claude's first change in turn {turn.Number}?\n\n" +
      "This also undoes anything else done in the drawing since then.",
      "Undo Claude's changes", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
    if (answer != DialogResult.Yes) return;

    info.Undoing = true;
    UpdateLinks();
    try
    {
      await App.DocumentManager.ExecuteInCommandContextAsync(async _ =>
      {
        // Goes back to the mark set before the turn's first change
        info.Document.Editor.Command("_.UNDO", "_Back");
        await Task.CompletedTask;
      }, null);

      info.Undone = true;
      _pendingNotes.Add(
        $"Note: the user undid all drawing changes from an earlier request (turn {turn.Number}: " +
        $"\"{ConversationLog.FirstLine(turn.Prompt, 120)}\"). Those changes no longer exist in the drawing.");
    }
    catch (Exception ex)
    {
      palette.AppendError($"Could not undo turn {turn.Number}: {ex.Message}");
    }
    finally
    {
      info.Undoing = false;
      UpdateLinks();
    }
  }

  private static string SafeFileName(Document doc)
  {
    try { return Path.GetFileName(doc.Name); } catch { return "the drawing"; }
  }
}

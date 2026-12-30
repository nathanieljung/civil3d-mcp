namespace Civil3DMcpPlugin;

/// <summary>Claude's questions (AskUserQuestion and civil3d_ask) in the panel above the message box.</summary>
internal sealed partial class ClaudePaletteControl
{
  private QuestionPanel? _questionPanel;

  /// <summary>True while a question from Claude waits for an answer.</summary>
  public bool IsAsking => _questionPanel?.IsOpen == true;

  /// <summary>
  /// Show Claude's questions (UI thread). <paramref name="done"/> gets the answers, or null when the
  /// user skips, clicks Stop or the turn ends first.
  /// </summary>
  public void ShowQuestions(List<AskQuestion> questions, Action<Dictionary<string, string>?> done)
  {
    if (_questionPanel == null)
    {
      _questionPanel = new QuestionPanel
      {
        Font = Font,
        // Picking in the drawing (civil3d_ask): an object, or a station on an alignment or in a profile view
        Picker = q => (DrawingPicker.Pick(q, out var problem), problem),
        StationPicker = prompt =>
        {
          var (station, alignment) = DrawingPicker.PickStation(prompt, out var problem);
          return (station, alignment, problem);
        },
      };
      FontChanged += (_, _) => _questionPanel.Font = Font;
      AddInputPanel(_questionPanel);
    }
    SetActivity("Waiting for your answer");
    _questionPanel.Open(questions, answers =>
    {
      SetActivity(null);
      done(answers);
    });
    // A typed question's box takes the keyboard; otherwise the message box (for an answer of one's own)
    if (!_questionPanel.FocusField()) FocusInput();
  }

  /// <summary>Close any open question without an answer (the turn is over or was stopped).</summary>
  public void CloseQuestions() => _questionPanel?.Close();

  /// <summary>
  /// Text sent from the message box while a question is open is the answer to it. True when a question
  /// is open; <paramref name="accepted"/> says whether the text was a valid answer (if not, it stays in the box).
  /// </summary>
  private bool AnswerQuestion(string text, out bool accepted)
  {
    accepted = false;
    if (!IsAsking) return false;
    accepted = _questionPanel!.AnswerWithText(text);
    return true;
  }
}

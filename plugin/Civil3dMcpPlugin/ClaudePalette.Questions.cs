namespace Civil3DMcpPlugin;

/// <summary>Claude's questions (AskUserQuestion) in the panel above the message box.</summary>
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
      _questionPanel = new QuestionPanel { Font = Font };
      FontChanged += (_, _) => _questionPanel.Font = Font;
      AddInputPanel(_questionPanel);
    }
    SetActivity("Waiting for your answer");
    _questionPanel.Open(questions, answers =>
    {
      SetActivity(null);
      done(answers);
    });
    FocusInput();
  }

  /// <summary>Close any open question without an answer (the turn is over or was stopped).</summary>
  public void CloseQuestions() => _questionPanel?.Close();

  /// <summary>Text sent from the message box while a question is open is the answer to it.</summary>
  private bool AnswerQuestion(string text)
  {
    if (!IsAsking) return false;
    _questionPanel!.AnswerWithText(text);
    return true;
  }
}

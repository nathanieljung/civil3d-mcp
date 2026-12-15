using System.Text;
using System.Windows.Forms;

namespace Civil3DMcpPlugin;

/// <summary>
/// Typing "/" in the message box lists the commands that can run, with a preview of what the
/// highlighted one does. Up and Down move, Tab completes the name, Enter runs it, Esc closes the
/// list. Text starting with "/" that is not a command is sent to Claude as ordinary text.
///
/// Features add their own commands through <see cref="IPaletteFeature.SlashCommands"/>; this
/// feature adds the conversation commands (new, stop, context, cost, compact, help) and one
/// command for each saved command.
/// </summary>
internal sealed class SlashCommandsFeature : IPaletteFeature
{
  private ClaudePaletteControl? _palette;
  private SlashPopup? _popup;
  private string? _dismissedFor;   // the text Esc was pressed on: the list stays closed until it changes

  public int Order => 1;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    _popup = new SlashPopup { Font = palette.Font };
    _popup.Chosen += command => Complete(command);
    palette.AddInputPanel(_popup);

    palette.InputTextChanged += Refresh;
    palette.InputKeyHandler = OnKey;
    palette.BeforeSubmit = OnSubmit;
    palette.FontChanged += (_, _) => { if (_popup != null) _popup.Font = palette.Font; };
  }

  // ---- The commands ----------------------------------------------------------

  /// <summary>Every command: the features' own first, then saved commands (so a clash keeps the palette's).</summary>
  private List<SlashCommand> AllCommands()
  {
    var all = new List<SlashCommand>();
    foreach (var feature in PaletteFeatures.All)
    {
      try { all.AddRange(feature.SlashCommands); }
      catch (Exception ex) { PluginLog.Write($"{feature.GetType().Name}.SlashCommands failed: {ex.Message}"); }
    }
    all.AddRange(SavedCommandItems());
    return all;
  }

  public IEnumerable<SlashCommand> SlashCommands => new[]
  {
    new SlashCommand("new", "Start a new conversation", _ => ClaudeSession.ResetConversation())
    {
      Preview = _ => "Start a fresh conversation. Claude forgets this one (it stays in History).",
    },
    new SlashCommand("clear", "Clear the screen and start a new conversation", _ =>
    {
      _palette?.ClearLog();
      ClaudeSession.ResetConversation();
    })
    {
      Preview = _ => "Empty the log and start a fresh conversation. Claude forgets this one (it stays in History).",
    },
    new SlashCommand("stop", "Stop Claude's current turn", _ => ClaudeSession.Stop())
    {
      Preview = _ => _palette is { IsBusy: true } ? "Stop what Claude is doing now." : "Claude is not running.",
      NeedsIdle = false,
    },
    new SlashCommand("context", "Show what fills the conversation's context", _ => _palette?.SendCommand("/context"))
    {
      Preview = _ => "Table of tokens by category and tool, with the autocompact buffer. Answered by Claude Code: no model turn, no cost.",
    },
    new SlashCommand("cost", "Show plan usage for this session and week", _ => _palette?.SendCommand("/cost"))
    {
      Preview = _ => "Plan usage for the current session and week. Answered by Claude Code: no model turn, no cost.",
    },
    new SlashCommand("compact", "Shrink the conversation to a summary", Compact)
    {
      ArgumentHint = "[what to keep]",
      Preview = args => ClaudeSession.HasSession
        ? "Replace the conversation so far with a summary" + (args.Length > 0 ? $", keeping: {args}" : "") + ". Uses one model turn over the whole conversation."
        : "Nothing to compact yet: send a message first.",
    },
    new SlashCommand("help", "List the slash commands", _ => ShowHelp())
    {
      Preview = _ => "List every command with what it does.",
      NeedsIdle = false,
    },
  };

  private void Compact(string args)
  {
    if (!ClaudeSession.HasSession)
    {
      _palette?.AppendInfo("Nothing to compact yet: send a message first.");
      return;
    }
    _palette?.SendCommand(args.Length > 0 ? "/compact " + args : "/compact");
  }

  private void ShowHelp()
  {
    var text = new StringBuilder("Slash commands (type / to list them):");
    foreach (var c in SlashMatcher.Filter(AllCommands(), "/"))
    {
      text.Append("\n  /").Append(c.Name);
      if (!string.IsNullOrEmpty(c.ArgumentHint)) text.Append(' ').Append(c.ArgumentHint);
      text.Append("  ").Append(c.Description);
    }
    _palette?.AppendInfo(text.ToString());
  }

  /// <summary>One command per saved command: runs it on the open drawing, without Claude.</summary>
  private static IEnumerable<SlashCommand> SavedCommandItems()
  {
    List<SavedCommand> saved;
    try { saved = SavedCommands.LoadAll().ToList(); }
    catch { yield break; }

    foreach (var cmd in saved)
    {
      var name = cmd.Name;
      yield return new SlashCommand(name, string.IsNullOrWhiteSpace(cmd.Description) ? "Saved command" : cmd.Description,
        _ => SavedCommands.RunFromPalette(name))
      {
        Preview = _ => $"Run your saved command on the open drawing, without Claude ({cmd.Steps.Count} step{(cmd.Steps.Count == 1 ? "" : "s")}): "
                       + string.Join("; ", cmd.Steps.Take(3).Select(s => ConversationLog.FirstLine(s.Title, 40)))
                       + (cmd.Steps.Count > 3 ? "…" : ""),
        NeedsIdle = false,
      };
    }
  }

  // ---- The list ---------------------------------------------------------------

  /// <summary>Show, update or hide the list for the text in the box.</summary>
  private void Refresh()
  {
    if (_palette == null || _popup == null) return;
    var text = _palette.InputText;
    if (_dismissedFor != null && text != _dismissedFor) _dismissedFor = null;
    if (!text.StartsWith('/') || text == _dismissedFor) { Hide(); return; }

    var all = AllCommands();
    List<SlashCommand> items;
    if (SlashMatcher.IsListing(text))
    {
      items = SlashMatcher.Filter(all, text);
    }
    else if (SlashMatcher.TryParse(all, text, out var typed, out _))
    {
      items = new List<SlashCommand> { typed };   // arguments are being typed: show just that command and its preview
    }
    else
    {
      items = new List<SlashCommand>();
    }

    if (items.Count == 0) { Hide(); return; }
    _popup.SetItems(items, _popup.Visible ? _popup.Selected?.Name : null, "");
    _popup.SetDetail(DetailFor(_popup.Selected, text));
    _popup.Visible = true;
  }

  private void Hide()
  {
    if (_popup is { Visible: true }) _popup.Visible = false;
  }

  private static string ArgsOf(string text)
  {
    int space = text.IndexOfAny(new[] { ' ', '\t' });
    return space < 0 ? "" : text[(space + 1)..].Trim();
  }

  private static string DetailFor(SlashCommand? command, string text)
  {
    if (command == null) return "";
    string? preview = null;
    try { preview = command.Preview?.Invoke(ArgsOf(text)); } catch { }
    return string.IsNullOrWhiteSpace(preview) ? command.Description : preview;
  }

  // ---- Keys and sending -------------------------------------------------------

  /// <summary>Keys for the open list. Returns true when the list used the key.</summary>
  private bool OnKey(Keys key)
  {
    if (_palette == null || _popup is not { Visible: true } || _popup.Selected is not { } selected) return false;

    switch (key)
    {
      case Keys.Down:
        _popup.Move(+1);
        _popup.SetDetail(DetailFor(_popup.Selected, _palette.InputText));
        return true;
      case Keys.Up:
        _popup.Move(-1);
        _popup.SetDetail(DetailFor(_popup.Selected, _palette.InputText));
        return true;
      case Keys.Tab:
        Complete(selected);
        return true;
      case Keys.Escape:
        _dismissedFor = _palette.InputText;
        Hide();
        return true;
      case Keys.Enter:
        Run(selected, SlashMatcher.IsListing(_palette.InputText) ? "" : ArgsOf(_palette.InputText));
        return true;
    }
    return false;
  }

  /// <summary>Put the command's name in the box, ready for arguments. A command without arguments runs on Enter.</summary>
  private void Complete(SlashCommand command)
  {
    if (_palette == null) return;
    _palette.InputText = "/" + command.Name + " ";
    _palette.FocusInput();
  }

  /// <summary>Enter or Send with a typed "/name args" that is a command: run it instead of sending the text.</summary>
  private bool OnSubmit(string text)
  {
    if (_palette == null || !text.StartsWith('/')) return false;
    if (!SlashMatcher.TryParse(AllCommands(), text, out var command, out var args)) return false;   // a path or typo: ordinary text
    Run(command, args);
    return true;
  }

  private void Run(SlashCommand command, string args)
  {
    if (_palette == null) return;
    if (command.NeedsIdle && _palette.IsBusy)
    {
      // Keep the text so it can be run once Claude is done
      _palette.AppendInfo($"Claude is still working. Wait for it to finish or click Stop, then run /{command.Name}.");
      return;
    }

    _palette.InputText = "";
    Hide();
    try
    {
      command.Run(args);
    }
    catch (Exception ex)
    {
      _palette.AppendError($"/{command.Name}: {ex.Message}");
    }
  }
}

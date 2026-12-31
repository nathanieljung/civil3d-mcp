using System.Diagnostics;
using System.Text;
using System.Windows.Forms;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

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
  private SlashCompletion? _completion;   // the argument values the list shows, when it shows values

  public int Order => 1;

  public void Attach(ClaudePaletteControl palette)
  {
    _palette = palette;
    _popup = new SlashPopup { Font = palette.Font };
    _popup.Chosen += row => Complete(row);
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
    all.AddRange(SkillItems());
    all.AddRange(PromptItems());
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
    new SlashCommand("status", "Show the conversation, model and connection", _ => ShowStatus())
    {
      Preview = _ => "Conversation id, state, model, effort, auto-compact window, skills, drawing and versions.",
      NeedsIdle = false,
    },
    new SlashCommand("doctor", "Check that Claude Code and the MCP server are found", _ => Doctor())
    {
      Preview = _ => "Look for the Claude Code CLI, Node.js and the MCP server, and show where the log file is.",
      NeedsIdle = false,
    },
    new SlashCommand("skills", "List skills, or turn them on or off", Skills)
    {
      ArgumentHint = "[on|off|refresh] [name]",
      Preview = args => SkillsPreview(args),
      Choices = SkillChoices,
      NeedsIdle = false,
    },
    new SlashCommand("steps", "Open the step viewer for the last task", _ => OpenSteps())
    {
      Preview = _ => "Open the window that shows each step of the last task: the code, its result and its timing.",
      NeedsIdle = false,
    },
    new SlashCommand("log", "Open the plugin's log file", _ => OpenLog())
    {
      Preview = _ => "Open the plugin log in your text editor: errors and what the palette did, for troubleshooting.",
      NeedsIdle = false,
    },
    new SlashCommand("settings", "Open the palette's settings", args =>
    {
      // After the key press is handled: a dialog opened from inside it can misbehave in the AutoCAD host
      _palette?.BeginInvoke(new Action(() => SettingsFeature.Open(args.Length > 0 ? args : null)));
    })
    {
      ArgumentHint = "[section]",
      Preview = args => args.Length > 0 ? $"Open Settings at the \"{args}\" section." : "Open Settings: plan, model, appearance, approvals, lessons and more.",
      NeedsIdle = false,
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

  // ---- Status, doctor, steps, log ---------------------------------------------

  private void ShowStatus()
  {
    if (_palette == null) return;
    var s = new StringBuilder("Status:");
    s.Append("\n  Conversation  ").Append(ClaudeSession.CurrentSessionId ?? "none yet (it starts with your next message)");
    s.Append("\n  State         ").Append(_palette.IsBusy ? "Claude is working" : "idle");
    if (PaletteFeatures.All.OfType<ModelPickerFeature>().FirstOrDefault() is { } model) s.Append("\n  Model         ").Append(model.Describe());
    int skills = 0;
    try { skills = SkillCatalog.Enabled.Count; } catch { }
    s.Append("\n  Skills on     ").Append(skills);
    string drawing = "none open";
    try { if (App.DocumentManager.MdiActiveDocument is { } doc) drawing = doc.Name; } catch { }
    s.Append("\n  Drawing       ").Append(drawing);
    string civil = "?";
    try { civil = App.Version.ToString(); } catch { }
    s.Append("\n  Civil 3D      ").Append(civil);
    s.Append("\n  Plugin        ").Append(typeof(SlashCommandsFeature).Assembly.GetName().Version);
    _palette.AppendInfo(s.ToString());
  }

  private void Doctor()
  {
    if (_palette == null) return;
    _palette.AppendInfo("Checking…");
    var layout = _palette.LayoutReport();
    PluginLog.Write("Doctor: palette layout\n" + layout);
    Task.Run(() =>
    {
      var lines = new List<string>();
      void Line(bool ok, string what, string detail) => lines.Add($"  {(ok ? "OK     " : "MISSING")}  {what}: {detail}");

      var claude = ClaudePaths.FindClaude();
      Line(claude != null, "Claude Code CLI", claude ?? "not found. Install Claude Code, or set CIVIL3D_CLAUDE_PATH.");
      if (claude != null) lines.Add("           version " + ClaudeVersion(claude));
      var node = ClaudePaths.FindNode();
      Line(node != null, "Node.js", node ?? "not found. Install Node.js, or set CIVIL3D_NODE_PATH.");
      var server = ClaudePaths.FindMcpServer();
      Line(server != null, "MCP server", server ?? "not found. Run 'npm run build' in the repo, or set CIVIL3D_MCP_SERVER.");
      var skillsFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "skills");
      Line(Directory.Exists(skillsFolder), "Skills folder", skillsFolder);
      lines.Add("  Log file: " + PluginLog.FilePath);
      lines.Add("  Palette layout (message row):");
      lines.Add(layout);
      ClaudePalette.Post(c => c.AppendInfo("Doctor:\n" + string.Join("\n", lines)));
    });
  }

  private static string ClaudeVersion(string claude)
  {
    try
    {
      using var process = Process.Start(new ProcessStartInfo(claude, "--version")
      {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
      });
      if (process == null) return "(could not start)";
      if (!process.WaitForExit(8000)) { try { process.Kill(); } catch { } return "(no answer in 8 seconds)"; }
      return process.StandardOutput.ReadToEnd().Trim();
    }
    catch (Exception ex)
    {
      return $"(could not run it: {ex.Message})";
    }
  }

  private void OpenSteps()
  {
    if (_palette == null) return;
    var log = _palette.Conversation;
    var turn = log.Turns.LastOrDefault(t => t.ToolSteps.Any());
    if (turn == null) { _palette.AppendInfo("No task has run any steps yet."); return; }
    StepViewer.ShowStep(log, turn, null);
  }

  private void OpenLog()
  {
    if (!File.Exists(PluginLog.FilePath)) { _palette?.AppendInfo($"No log file yet ({PluginLog.FilePath})."); return; }
    Process.Start(new ProcessStartInfo(PluginLog.FilePath) { UseShellExecute = true });
  }

  // ---- Skills and saved prompts --------------------------------------------------

  /// <summary>One command per skill that is turned on: asks Claude to use it, with the text after the name.</summary>
  private static IEnumerable<SlashCommand> SkillItems()
  {
    IReadOnlyList<SkillInfo> enabled;
    try { enabled = SkillCatalog.Enabled; }
    catch { yield break; }

    foreach (var skill in enabled)
    {
      var s = skill;
      yield return new SlashCommand(s.BareName, string.IsNullOrWhiteSpace(s.Description) ? "Skill" : ConversationLog.FirstLine(s.Description, 90), args => RunSkill(s, args))
      {
        ArgumentHint = "[what to do]",
        Preview = args => $"Ask Claude to use the {s.BareName} skill" + (args.Length > 0 ? $": {args}" : ". Add what you want after the name.")
                          + (string.IsNullOrWhiteSpace(s.Description) ? "" : "  " + ConversationLog.FirstLine(s.Description, 110)),
      };
    }
  }

  private static void RunSkill(SkillInfo skill, string args)
  {
    var prompt = $"Use the {skill.Name} skill." + (args.Length > 0 ? " " + args : "");
    var shown = "/" + skill.BareName + (args.Length > 0 ? " " + args : "");
    ClaudePalette.Post(c => c.Send(prompt, shown));
  }

  /// <summary>One command per saved prompt (named from its title): sends the prompt.</summary>
  private static IEnumerable<SlashCommand> PromptItems()
  {
    IReadOnlyList<SavedPrompt> prompts;
    try { prompts = PromptLibrary.All; }
    catch { yield break; }

    foreach (var prompt in prompts)
    {
      var p = prompt;
      var name = SlashArgs.Slug(p.Title);
      if (name.Length == 0) continue;
      yield return new SlashCommand(name, "Saved prompt: " + p.Title, _ => ClaudePalette.Post(c => c.Send(p.Text)))
      {
        Preview = _ => "Send your saved prompt: " + ConversationLog.FirstLine(p.Text, 160),
      };
    }
  }

  private static string SkillsPreview(string args)
  {
    var words = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
    var verb = words.Length == 0 ? "" : words[0].ToLowerInvariant();
    var name = words.Length > 1 ? words[1] : "";
    switch (verb)
    {
      case "on":
      case "off":
        if (verb == "off" && name.Length == 0) return "Turn every skill off.";
        if (name.Length == 0) return "Say which skill: /skills on <name>.";
        return FindSkill(name) is { } skill
          ? $"Turn the {skill.BareName} skill {verb}."
          : $"No single skill matches \"{name}\": type more of its name.";
      case "refresh":
        return "Look in %USERPROFILE%\\.claude\\skills again for new skills.";
      default:
        return $"List the skills ({SkillCatalog.Enabled.Count} on). Add on or off with a name, or refresh.";
    }
  }

  /// <summary>/skills values: on, off or refresh, then the skills that are off (after "on") or on (after "off").</summary>
  private static IEnumerable<SlashChoice> SkillChoices(string before)
  {
    SlashChoice Item(SkillInfo s) => new(s.BareName, string.IsNullOrWhiteSpace(s.Description) ? "" : ConversationLog.FirstLine(s.Description, 90));
    switch (before.ToLowerInvariant())
    {
      case "":
        return new[]
        {
          new SlashChoice("on", "Turn a skill on"),
          new SlashChoice("off", "Turn a skill off (alone: every skill)"),
          new SlashChoice("refresh", "Look for new skills"),
        };
      case "on":
        return SkillCatalog.Known
          .Where(s => s.Source != SkillInfo.BuiltIn && !SkillCatalog.IsEnabled(s.Name))
          .OrderBy(s => s.BareName, StringComparer.OrdinalIgnoreCase)
          .Select(Item).ToList();
      case "off":
        return SkillCatalog.Enabled.OrderBy(s => s.BareName, StringComparer.OrdinalIgnoreCase).Select(Item).ToList();
      default:
        return Array.Empty<SlashChoice>();
    }
  }

  private static SkillInfo? FindSkill(string text)
  {
    var known = SkillCatalog.Known;
    return SlashArgs.PickByText(known, text, s => s.BareName) ?? SlashArgs.PickByText(known, text, s => s.Name);
  }

  private void Skills(string args)
  {
    if (_palette == null) return;
    var words = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
    var verb = words.Length == 0 ? "" : words[0].ToLowerInvariant();
    var name = words.Length > 1 ? words[1] : "";

    switch (verb)
    {
      case "on":
      case "off":
        if (verb == "off" && name.Length == 0)
        {
          SkillCatalog.DisableAll();
          _palette.AppendInfo("All skills are off.");
          return;
        }
        if (FindSkill(name) is not { } skill) { _palette.AppendError(SkillsPreview(args)); return; }
        SkillCatalog.SetEnabled(skill.Name, verb == "on");
        _palette.AppendInfo($"The {skill.BareName} skill is {verb}." + (verb == "on" ? $" Run it with /{skill.BareName}." : ""));
        return;
      case "refresh":
        SkillCatalog.Refresh();
        _palette.AppendInfo($"Found {SkillCatalog.Known.Count} skills.");
        return;
    }

    var known = SkillCatalog.Known.Where(s => s.Source != SkillInfo.BuiltIn).ToList();
    var text = new StringBuilder();
    if (known.Count == 0)
    {
      text.Append("No skills found in %USERPROFILE%\\.claude\\skills.");
    }
    else
    {
      text.Append("Skills (on first):");
      foreach (var s in known.OrderByDescending(s => SkillCatalog.IsEnabled(s.Name)).ThenBy(s => s.BareName, StringComparer.OrdinalIgnoreCase).Take(40))
        text.Append("\n  ").Append(SkillCatalog.IsEnabled(s.Name) ? "on   " : "off  ").Append(s.BareName)
            .Append(SkillCatalog.IsEnabled(s.Name) ? "  (run it with /" + s.BareName + ")" : "");
      text.Append("\n/skills on <name> and /skills off <name> turn one on or off.");
    }
    _palette.AppendInfo(text.ToString());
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

  /// <summary>
  /// Show, update or hide the list for the text in the box: the matching commands while the name is typed,
  /// then the command's values for the argument being typed (nothing highlighted until part of one is typed or
  /// Up or Down is pressed, so Enter still runs what was typed), else the command alone with its preview.
  /// </summary>
  private void Refresh()
  {
    if (_palette == null || _popup == null) return;
    var text = _palette.InputText;
    if (_dismissedFor != null && text != _dismissedFor) _dismissedFor = null;
    _completion = null;
    if (!text.StartsWith('/') || text == _dismissedFor) { Hide(); return; }

    var all = AllCommands();
    List<SlashRow> rows;
    bool highlight = true;
    if (SlashMatcher.IsListing(text))
    {
      rows = SlashMatcher.Filter(all, text).Select(SlashRow.For).ToList();
    }
    else if (SlashMatcher.TryParse(all, text, out var typed, out _))
    {
      var completion = SlashMatcher.CompleteArgs(typed, SlashMatcher.RawArgs(text));
      if (completion is { Items.Count: > 0 })
      {
        _completion = completion;
        rows = completion.Items.Select(c => SlashRow.For(typed, c)).ToList();
        highlight = completion.Partial.Trim().Length > 0;
      }
      else
      {
        rows = new List<SlashRow> { SlashRow.For(typed) };   // free text or a finished command: just its preview
      }
    }
    else
    {
      rows = new List<SlashRow>();
    }

    if (rows.Count == 0) { Hide(); return; }
    // Values: the highlight follows what is typed (the best match, or none). Commands: it stays where Up or Down put it
    var keep = _popup.Visible && _completion == null ? _popup.Selected?.Key : null;
    _popup.SetItems(rows, keep, "", highlight);
    _popup.SetDetail(DetailFor(_popup.Selected, rows[0].Command, text));
    _popup.Visible = true;
  }

  private void Hide()
  {
    if (_popup is { Visible: true }) _popup.Visible = false;
  }

  private static string ArgsOf(string text) => SlashMatcher.RawArgs(text).Trim();

  /// <summary>The arguments Enter would run <paramref name="row"/> with: the typed ones, or with its value filled in.</summary>
  private string ArgsFor(SlashRow? row, string text)
  {
    if (row?.Choice != null && _completion != null) return _completion.ArgsWith(SlashMatcher.RawArgs(text), row.Choice).Trim();
    return SlashMatcher.IsListing(text) ? "" : ArgsOf(text);
  }

  /// <summary>The preview line: what Enter does now (the highlighted row, else the typed command as typed).</summary>
  private string DetailFor(SlashRow? row, SlashCommand typed, string text)
  {
    var command = row?.Command ?? (_completion != null ? typed : null);
    if (command == null) return "";
    string? preview = null;
    try { preview = command.Preview?.Invoke(ArgsFor(row, text)); } catch { }
    return string.IsNullOrWhiteSpace(preview) ? command.Description : preview;
  }

  // ---- Keys and sending -------------------------------------------------------

  /// <summary>Keys for the open list. Returns true when the list used the key.</summary>
  private bool OnKey(Keys key)
  {
    if (_palette == null || _popup is not { Visible: true } || _popup.Items.Count == 0) return false;
    var text = _palette.InputText;
    var typed = _popup.Items[0].Command;

    switch (key)
    {
      case Keys.Down:
      case Keys.Up:
        _popup.MoveSelection(key == Keys.Down ? +1 : -1);
        _popup.SetDetail(DetailFor(_popup.Selected, typed, text));
        return true;
      case Keys.Tab:
        Complete(_popup.Selected ?? _popup.Items[0]);
        return true;
      case Keys.Escape:
        _dismissedFor = text;
        Hide();
        return true;
      case Keys.Enter:
        if (_popup.Selected is not { } row) return false;   // values listed, none chosen: Send runs what was typed
        Run(row.Command, ArgsFor(row, text));
        return true;
    }
    return false;
  }

  /// <summary>
  /// Tab or a click: put the command's name, or the value, in the box, ready for the next argument.
  /// A finished command runs on Enter.
  /// </summary>
  private void Complete(SlashRow row)
  {
    if (_palette == null) return;
    var text = _palette.InputText;
    _palette.InputText = row.Choice != null && _completion != null
      ? "/" + row.Command.Name + " " + _completion.ArgsWith(SlashMatcher.RawArgs(text), row.Choice) + " "
      : "/" + row.Command.Name + " ";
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
    // After the key press is fully handled: commands open dialogs and menus, which can misbehave from inside it
    var palette = _palette;
    palette.BeginInvoke(new Action(() =>
    {
      try
      {
        command.Run(args);
      }
      catch (Exception ex)
      {
        palette.AppendError($"/{command.Name}: {ex.Message}");
      }
    }));
  }
}

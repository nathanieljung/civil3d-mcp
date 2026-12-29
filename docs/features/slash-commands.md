# Slash commands

**Status:** done. Phase 0 (spike) done; phases 1 to 3 built and tried in a running Civil 3D (2026-12-29, all passed); phase 4 built and tried in Civil 3D (2026-12-29, passed). Merged to main. **Goal:** typing `/` in the palette's message box opens a filtered command list, like
Claude Code in the CLI and desktop app, so common actions are one keystroke away and don't each need a toolbar button.

## What the palette has today

- The message box (`PromptBox` in `PaletteControls.cs`, no length limit) sends on Enter. `ClaudePalette.Submit` hands the text to
  `ClaudeSession.Start`. Nothing looks at a leading `/`.
- Actions live on toolbar buttons added by features (`IPaletteFeature`, one per file): Skills, Connectors, Commands
  (saved C# commands), Prompts (saved prompts), model and effort, plan first, history, notes, cost, settings, attach view,
  and the New and Stop buttons.
- The `CLAUDE`, `CLAUDENEW`, `CLAUDESTOP` and `CLAUDEPALETTE` commands are Civil 3D command-line entry points, a separate
  thing from this feature. `CLAUDE` and `CLAUDENEW` only open the palette with the cursor in the message box (`CLAUDENEW`
  starts a new conversation first): they no longer read a prompt from the command line, because a multi-line paste there
  sent its first line to Claude and AutoCAD ran every other line as commands.

## Findings (tested 2026-12-14 against Claude Code 2.1.333)

Palette sessions run `claude -p`. In that mode Claude Code handles some of its own slash commands **without a model turn**
(0 turns, no cost):

| Command | In `-p` mode |
|---|---|
| `/context` | Works: a table of tokens by category and per MCP tool, including the **autocompact buffer** (33k of a 1M window on this setup) |
| `/cost` | Works: plan usage for the session and week, and what contributes to it |
| `/compact` | Works on a resumed session from the command line (spike, 2026-12-14): compacts, no assistant message, a `user` event carrying `<local-command-stdout>Compacted </local-command-stdout>`, empty `result`. **Typed into the palette it reached the model as plain text** (a full-context turn at about 724k tokens): the palette sent more than the bare command (lessons, selection, plan wrapper or an attached view are added to the prompt). Slash commands now go out unmodified, see "Built" |

Two traps found along the way:

- Sending `/context` from **Git Bash** gets rewritten into a file path (`C:/Program Files/Git/context`) unless
  `MSYS_NO_PATHCONV=1` is set. The palette launches Claude Code from C#, so it isn't affected, but any test script is.
- Anything that isn't a command goes to the model as ordinary text, which costs a turn. The palette must only forward
  commands it knows are handled by Claude Code.

Spike results (same day): through the palette's two input paths, plain stdin text and `--input-format stream-json`, `/cost`
arrives as one synthetic `assistant` event (`model` is `<synthetic>`) with the text, then a `result` with `num_turns` 0. The
parser already shows that as an assistant message, so `/context` and `/cost` needed no parser change. `/compact` needed the
`<local-command-stdout>` handling described above.

Not yet tested: `/skill-name` invocation of an enabled skill, `/model`, `/clear`, `/help` and the rest of Claude Code's
built-in list in `-p` mode. Treat those as unknown until the spike.

## Built (phases 1 and 2)

- `SlashCommands.cs`: `SlashCommand` (name, description, run, optional argument hint, preview and "needs idle") and
  `SlashMatcher` (filter: exact name, then prefix, then contains; parse "/name args"). Unit tested.
- `SlashPopup.cs`: the in-layout list above the input row, with a preview line under it for the highlighted command.
- `SlashCommandsFeature.cs`: opens the list when the box starts with `/` and has no space, Up/Down/Tab/Enter/Esc, runs commands on
  Enter (or Send) and sends non-commands as ordinary text. Adds `/new`, `/clear` (empties the log, then starts a new conversation), `/stop`, `/context`, `/cost`, `/compact`, `/help`, plus one
  command per saved command (runs it on the open drawing, without Claude).
- Other features list their own commands through `IPaletteFeature.SlashCommands`: `/plan [on|off]`, `/model [name]`,
  `/effort [level]`.
- Pass-through: `ClaudePaletteControl.SendCommand` starts a turn with `passThrough`. Only features that set
  `AppliesToSlashCommands` (model, history) run for it, so nothing else is added to the prompt and one-time state (an attached
  view, undo notes) is not used up.

## Built (phase 3)

Commands run after the key press is handled (`BeginInvoke`), because many open dialogs or menus.

| Command | What it does | Lives in |
|---|---|---|
| `/skills [on\|off\|refresh] [name]` | List skills, turn one on or off | `SlashCommandsFeature` |
| `/<skill-name> [what to do]` | One per enabled skill: a normal turn that asks Claude to use the skill (so lessons and the other features still apply) | `SlashCommandsFeature` |
| `/<prompt-title>` | One per saved prompt, named from its title (`QC the alignments` is `/qc-the-alignments`) | `SlashCommandsFeature` |
| `/autocompact [200k\|1m\|default]` | Sets the window in `modelSettings.<model id>.autoCompactWindow` through `--settings` for every model the palette offers. Checked with `/context`. Remembered in `palette-model.json` | `ModelPickerFeature` |
| `/history`, `/resume [title]`, `/export`, `/copy [all]` | Open the History menu, continue the most recent (or the named) conversation, save as Markdown, copy the last reply or everything | `ConversationHistoryFeature` |
| `/undo` | Same as the Undo task link on the newest task that changed the drawing (asks first) | `UndoTurnFeature` |
| `/attach [clear]` | Attach (or retake, or remove) a picture of the current view | `ViewImageFeature` |
| `/lessons [open\|compact]` | Counts, open the file, or start the compaction | `LessonsFeature` |
| `/font [bigger\|smaller\|reset]` | Text size, one step at a time (the Settings range) | `AppearanceFeature` |
| `/commands [save\|folder\|delete name]` | List, save the last task as a command, open the folder, delete | `SavedCommandsFeature` |
| `/steps`, `/log`, `/settings [section]` | Open the step viewer on the last task, the plugin log, or Settings | `SlashCommandsFeature` |
| `/status`, `/doctor` | Session id, state, model, skills, drawing and versions; whether the CLI, Node and the MCP server are found | `SlashCommandsFeature` |

`SlashArgs` (unit tested) reads sizes such as `200k`, picks the one item a typed name refers to (exact, then prefix, then
contains, and nothing when it is ambiguous) and turns a title into a command name.

Tried in a running Civil 3D (2026-12-29), all passed: the popup's look and keys (filtering, Up/Down/Tab/Esc, Enter runs the
highlighted command, an unknown `/text` goes out as a message, themes, a narrow palette), the palette commands,
`/context`, `/cost` and `/compact` with no model turn, the commands that open menus or dialogs (`/history`, `/resume`,
`/export`, `/copy`, `/commands save`, `/undo`, `/attach`, `/lessons`), and a skill, a saved prompt and a saved command.

## Built (phase 4: argument values)

- `SlashCommand.Choices(before)`: the values offered for the next argument, given the arguments before it. `SlashChoice`
  is a value and a description; `SlashChoice.FirstArg(...)` covers commands with one argument.
- `SlashMatcher.CompleteArgs` (unit tested) finds the argument being typed: the end of the text after a space, else each
  word start from the last one back; the first place where the command offers values wins. So `/skills on hand`
  matches skill names against "hand", while a conversation title with spaces in `/resume` is matched as a whole. Values
  are filtered like names (exact, prefix, contains), in the command's order when nothing is typed.
- The popup lists the values (`SlashRow`: a command or a value). Nothing is highlighted until part of a value is typed
  or Up or Down is pressed, so `/model` + Enter still does what it did (shows the current model). Tab or a click puts
  the value in the box with a space after it; Enter runs the highlighted value; the preview line shows what that value
  would do (the command's own `Preview`).
- Values: `/model`, `/effort`, `/autocompact`, `/plan`, `/font`, `/lessons`, `/copy`, `/attach`, `/skills` (on, off,
  refresh, then the skills that are off or on), `/commands` (save, folder, delete, then the saved commands), `/resume`
  (the 30 most recent titles; a repeated title resumes the most recent conversation with it).
- Not done: `/settings` sections (their titles exist only once each section's controls are built).

To try in Civil 3D: `/model ` lists the models with no highlight and Enter shows the current model; `/model so` + Enter
switches to Sonnet; `/skills on ` lists the skills that are off; Tab on a value fills it in; `/resume ` lists recent
titles and picks the right one.

## Design

### Three kinds of command

1. **Palette commands**: handled by the plugin, no Claude call. Candidates: `/new` (same as `/clear`), `/stop`,
   `/model`, `/effort`, `/plan` (turn plan first on or off), `/connectors`, `/skills`, `/history`, `/notes`, `/undo`,
   `/settings`, `/help`.
2. **Claude Code pass-through**: `/context`, `/cost` (`/compact` is not handled this way, see Findings). The palette sends the text and shows Claude Code's
   reply as an info block instead of an assistant message.
3. **Things the user saved**: saved commands (run without Claude), saved prompts (put text in the box), and enabled skills
   (`/skill-name`). Palette commands win name clashes.

### Registry

Add an optional member to `IPaletteFeature`, for example `IEnumerable<SlashCommand> SlashCommands => []`, where a
`SlashCommand` has a name, a one-line description, optional argument hints, and a handler. Each feature registers its own
commands, the same way features add toolbar items today, so a new feature brings its commands without touching the
palette. A `SlashCommandsFeature` collects them, owns the popup and routes the choice.

### The popup

- Opens when the box's text starts with `/` and has no space yet; filters as the user types (prefix first, then contains).
- Up and Down move, Tab or Enter accepts, Esc closes and leaves the text to be sent as ordinary text.
- **It must be a control inside the palette, not a popup window.** `ImageTip.cs` records that a separate popup window did
  not show inside the AutoCAD palette, while tooltips and in-layout controls do. So the list is a panel in the palette's
  bottom area above the input, next to the accessories row, and it takes space only while open.
- Enter while the popup is open accepts the highlighted command rather than sending. This changes
  `PromptBox`'s Enter handling, which today sends immediately.
- A leading `/` that matches no command is sent as normal text (a path or a typo shouldn't be swallowed).

### Pass-through output

Claude Code answers a built-in command in the final `result` event with zero turns and no assistant message. The stream
parser needs a path that shows that text as an info block. How it arrives with `--include-partial-messages` and
`--input-format stream-json` (used when an image is attached) is untested.

## Phases

| Phase | Scope | Why this order |
|---|---|---|
| 0. Spike (done) | Run `/context`, `/cost`, `/compact` (on a resumed session) and `/skill-name` through the palette's real launch path; record the events and where the text appears | The whole pass-through design depends on this |
| 1. Popup and palette commands | Registry, popup panel, filtering, keyboard handling; `/new`, `/stop`, `/plan`, `/model`, `/settings`, `/help` | Needs no Claude Code behaviour, and is useful alone |
| 2. Pass-through | `/context`, `/cost`, `/compact` with their output shown in the log | Builds on the spike; `/context` also supports the autocompact slider |
| 3. User items (built) | Saved commands, saved prompts, enabled skills in the list, plus the rest of the palette's actions | Needs the registry from phase 1 |
| 4. Arguments | Argument hints and completion, for example `/model` listing the models | Polish, after the basics are in use |

## Open questions

- Should `/` also work mid-message, or only as the first character? (Recommendation: first character only, as in Claude
  Code.)
- Which toolbar buttons stay once commands exist? Keep them: the toolbar shows state (such as the model name), and the
  commands are a keyboard route to the same actions.
- Should the user's own Claude Code commands and skills (from `%USERPROFILE%\.claude`) appear? Palette sessions run with hooks off and
  only the skills turned on in the palette, so by default no.
- Does `/compact` in the palette reset the footer's context figure, and does it interact with the planned autocompact
  slider? See the roadmap row for that feature.
- Name for saved commands: list them directly (`/RENUMBERSIGNS`) or under a prefix (`/run RENUMBERSIGNS`)? Direct is
  faster; a prefix avoids clashes.

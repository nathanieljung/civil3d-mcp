# Interactive questions

**Status:** done. Phases 1 to 4 built and checked in Civil 3D 2027 (2026-12-30); see "Built" and "Phase 4: typed fields". Phase 0 (the command-line spike) was skipped: its edge cases are tried in the palette instead. **Goal:** when Claude needs missing information (which alignment, which surface, a station range, a
choice between two approaches), the palette shows a small form with the choices instead of a chat reply that ends the turn.
The user answers and the same turn carries on.

## What the palette has today

- Each turn is one `claude -p` process (`ClaudeSession.Start`). The prompt is written to stdin and stdin is closed at
  once; the next message is a new process with `--resume`. So nothing can be sent to Claude Code during a turn.
- `ClaudeLaunch.BuildArgs` passes `--tools ""` (or `--tools Skill` when skills are on): no built-in tools at all, so
  Claude Code's `AskUserQuestion` tool is not offered. When Claude needs something it writes a question and the turn ends.
- Approvals: `--permission-prompt-tool mcp__civil3d__civil3d_approve`. Claude Code calls `civil3d_approve`
  (`src/tools/approvalTool.ts`, only registered when `CIVIL3D_APPROVAL_TOOL=1`) for any tool call that no allow rule
  covers. The tool sends a `requestApproval` RPC to the plugin (`CommandDispatcher` → `ApprovalService.RequestApproval`)
  and waits up to `CIVIL3D_APPROVAL_TIMEOUT` (15 min). The plugin runs `ApprovalPolicy.Decide`, then shows the modal
  `ApprovalForm` through `App.ShowModalDialog` on the UI thread, and returns `{ approved, reason }`. The tool turns that
  into `{ behavior: "allow", updatedInput: <input unchanged> }` or `{ behavior: "deny", message }`.
- Plan first (`PlanFirstFeature.cs`, `src/tools/proposePlanTool.ts`): `civil3d_propose_plan` is a marker tool that changes
  nothing. While Plan first is on it is pre-approved; `civil3d_execute` is in `--disallowedTools` for the planning turn.
  `OnTurnEnded` adds Go and Adjust plan buttons (`ConversationLog.AddAction`) to a turn that called it. Go starts a new
  turn with "Approved: go ahead with the plan". Any question Claude has about the plan today comes back as chat text.
- The log is a `RichTextBox` (`ConversationLog`), drawn as text and links. It can't host input controls. In-layout panels
  do work in the palette (`SlashPopup` above the input row); a separate popup window doesn't show (`ImageTip.cs`).

## Findings (tested 2026-12-22 against Claude Code 2.1.333, `--model haiku`)

- **Without a permission prompt tool, `-p` mode drops `AskUserQuestion`.** With `--tools AskUserQuestion` and no
  `--permission-prompt-tool`, the init event's `tools` list was empty and the call failed ("not a tool available in this
  session").
- **With a permission prompt tool, it works in the same turn.** With `--tools AskUserQuestion` and a test MCP server as
  `--permission-prompt-tool`, the tool was listed, and Claude Code called the prompt tool with
  `tool_name: "AskUserQuestion"` and `input: { questions: [{ question, header, options: [{ label, description }],
  multiSelect }] }`. Returning `{ behavior: "allow", updatedInput: { questions, answers: { "<question text>": "FG" } } }`
  gave Claude the tool result `Your questions have been answered: "Which surface do you want to use?"="FG"` and it went on
  ("You picked FG as the surface."). One process, 2 turns, no stdin needed.
- In `stream-json` the question shows up first as an ordinary `assistant` `tool_use` block named `AskUserQuestion`, then
  as a `user` `tool_result` with the answer text (and a `tool_use_result` object holding `questions` and `answers`).
- From the Agent SDK docs ("Handle approvals and user input"): 1 to 4 questions per call, 2 to 4 options each, `header` at
  most 12 characters; multi-select answers are an array or a `", "`-joined string; free text ("Other") goes in as the
  answer value; an optional `response` field carries a general reply instead of answers. Not available in subagents (the
  palette has none).

Still unknown:

- Whether `response` and a `deny` (user dismissed the form) work the same through `--permission-prompt-tool` as through
  the SDK's `canUseTool`. Not tested.
- How a real palette model (Opus/Sonnet, with the palette's long system prompt) decides between asking and guessing, and
  whether it asks during plan turns when told to.
- Whether Claude Code's own timeout for the prompt tool is `MCP_TOOL_TIMEOUT` (the palette sets 1 h) or something shorter.

## Built (2026-12-30)

- Launch (`ClaudeLaunch`): `AskUserQuestion` is always in `--tools`, never in `--allowedTools`, and in `permissions.ask`,
  so every call reaches `civil3d_approve` (a user allow rule can't run it with no one to answer). The system prompt says
  when to ask (a choice a query can't settle; one call, up to 4 questions, likely choices as options) and when not to
  (what a query can find; confirming a change). Plan first asks for questions before the plan, so it comes back complete.
- MCP server (`approvalTool.ts`): `pickUpdatedInput` passes the plugin's `updatedInput` through only for
  `AskUserQuestion`, and only when it has an `answers` object; every other tool runs with the input that was approved
  (tested). Questions wait `CIVIL3D_QUESTION_TIMEOUT` (55 min) instead of the approval's 15.
- Plugin (`ApprovalService.Ask`): approval settings don't apply. Under the dialog lock, the questions go to the palette and
  the RPC thread waits for the answers (50 min, then the panel closes and Claude is told nobody answered). Skipped,
  stopped or turn over: a deny whose message tells Claude to carry on and say what it assumed. No palette open: a deny.
- `AskQuestions` (unit tested): parses the questions, builds `{ questions, answers }`, joins multi-select choices with
  ", ", and turns Claude Code's tool result into the step's line.
- `QuestionPanel`, above the message box (an input panel like the slash popup): "Claude asks (1 of 3)", the question in
  bold, a button per option with its description beside it (and as the tooltip). One choice: a click answers and moves
  on. Several: clicks toggle (picked buttons fill), then Submit. Back (from the second question on) returns to the previous one with its earlier answer shown picked; choosing
  again replaces it. Skip skips only the question on screen (it goes back as "(skipped: use your best judgment and say what
  you assumed)"); Skip all, shown when more questions follow, skips the rest; skipping every question is a deny. A hint that an answer of your own goes in the
  message box: Enter there answers the open question instead of sending a message. The status line says "Waiting for
  your answer". Stop, and the end of the turn, close it unanswered.
- Design (2026-12-30): the panel sits on the conversation's background under a thin accent strip. No label above the
  question; the question in bold, with step dots on the right when there are several (answered, current in the accent
  color, to come). Each choice is a full-width rounded row (label semibold, description under it in a quieter color,
  an accent edge on hover and keyboard focus; picked rows in a multi-select get an accent tint and a check mark).
  Submit, then the hint "or type your own answer below"; Skip and Skip all on the right in a muted color, so they
  don't compete with the choices. `PaletteBench --question panel.png [--light] [--multi]` draws it outside Civil 3D.
- Conversation: an "Asked you" work line; its step shows the question, then `"question" → "answer"` once answered
  (from Claude Code's tool result, so resumed conversations show it too).

To try in Civil 3D (restart first):

1. Ask something ambiguous, e.g. "Make a volume surface" in a drawing with several surfaces. The panel should show the
   choices; click one; the turn carries on with it, and the "Asked you" line shows the answer.
2. A question with several questions: answer each in turn ("1 of 2", "2 of 2").
3. Type your own answer in the message box and press Enter.
4. Skip: Claude carries on and says what it assumed. With several questions, Skip moves to the next one and Skip all
   ends the set (first try: Skip ended the whole set; fixed).
5. Stop while the panel is open: it closes, nothing hangs.
6. Plan first on: an unclear request gets questions before the plan.
7. Multi-select, if Claude asks one ("which layers"): pick two, Submit.
8. Leave a question open for a few minutes, then answer (it waits up to 50 min).

Results (2026-12-30, Civil 3D 2027): every check passed. The user asked for a way back to an earlier question:
Back added and tried in Civil 3D: it works. Merged to main.

## Phase 4: typed fields (2026-12-30)

The user asked for typed fields right after phase 3 (rather than waiting to see whether options were too narrow).

- `civil3d_ask` (`src/tools/askTool.ts`, palette sessions only, pre-approved in `--allowedTools`: it changes nothing):
  up to 4 questions, each with a `type`: `number` (with `unit`, `min`, `max`), `text`, `station_range`, `pick` (with an
  optional `objectType`: Alignment, Profile, Surface, FeatureLine, Corridor, CogoPoint, Parcel, Pipe, Structure,
  Polyline, Line, BlockReference, Text) or `choice`. It sends an `askUser` RPC; the plugin
  (`ApprovalService.AskTyped`) shares the wait with AskUserQuestion (`WaitForAnswers`) and returns
  `AskQuestions.TypedResult`: the same `"question"="answer"` line Claude Code writes for AskUserQuestion (so the
  "Asked you" line shows it the same way), then the answers as JSON.
- The prompt: AskUserQuestion for a choice between options, `civil3d_ask` for a value or an object to pick.
- Panel fields (`QuestionPanel.BuildField`), with Next (Submit on the last question), Enter in a box, and a red line
  for a problem:
  - number: a box with the unit beside it and the limits after the button; `CheckNumber` accepts "12.5", "12.5 ft",
    "1,250" and checks min and max.
  - text: a box the width of the panel.
  - station range: From and To boxes (`TryParseStation`: "12+34.56", "12+00" or "1234.56"; the end after the start),
    then Pick in drawing and Next. **Pick in drawing** (asked for by the user while this was built;
    `DrawingPicker.PickStationRange`) is three clicks: the alignment in plan, or the profile view (a profile line
    inside a view selects that view); then the start point and the end point (a rubber band from the start). On an
    alignment a point may be off the line: its station is square to the alignment (`Alignment.StationOffset`). In a
    profile view it's the station under the point (`ProfileView.FindStationAndElevationAtXY`). A point beyond the
    alignment's ends or the view's range is refused. The stations fill the boxes (in order), to check or change
    before Next, and the answer ends with `on alignment "<name>"`. Typing in a box afterwards drops the alignment.
    (First version: each station was a click on the alignment line itself, so offset points couldn't be picked;
    changed at the user's request.)
  - pick: Pick in drawing (`DrawingPicker.Pick`: `Editor.GetEntity`, limited to the object type's classes, the focus
    moved to the drawing first); the answer is `<type> "<name>" (handle <h>, layer <l>)`, and picking answers.
  - Typed answers in the message box are checked the same way (a station range as "10+00 to 25+00"); one that isn't
    valid stays in the box with the problem shown. Back fills an earlier answer back in.
- Tests: `AskQuestionsTypedTests` (parsing, numbers, stations, the result), `ClaudeLaunchTests`, and the server's
  `civil3d_ask` tests. `PaletteBench --question p.png --typed number|station|pick|text` draws the fields.

To try in Civil 3D (restart first):

1. "Make the pond deeper" (or similar): a number with ft; try a value outside the limits, then a good one.
2. "Label the corridor between two stations": type a range; then Pick in drawing: the alignment, then a start
   point off the alignment and an end point.
3. The same with a profile view (and once by clicking the profile line inside the view).
4. A point beyond the alignment's ends, or outside the view: the panel says so.
5. "Which alignment is the centerline?" style: Pick in drawing with the object type; Esc to cancel a pick.
6. A typed answer in the message box (a number with a unit, a station range "10+00 to 25+00").
7. Back after a typed answer: the value is filled back in.

Results (2026-12-30, Civil 3D 2027, two test prompts sent to the palette, answers checked against the drawing with
civil3d_query): every check passed. Numbers with limits (refused out of range, accepted with and without the unit),
text in the panel and in the message box, object picks with and without a type (Esc cancels), multi-select, Skip on one
of two questions, and Back keeping typed and picked answers. Station ranges: typed (a reversed range refused, text kept),
and picked in three clicks on an alignment with offset points, in a profile view and from a profile line, with the
stations inside the alignment's and the view's ranges; a point beyond them refused.

## Design

### Use `AskUserQuestion` through `civil3d_approve`, not a new tool

The plumbing exists: the approval tool already sits on the right call. Needed:

1. `ClaudeLaunch.BuildArgs`: add `AskUserQuestion` to `--tools` (next to `Skill`).
2. `approvalTool.ts`: pass `updatedInput` through when the plugin returns one, instead of always echoing `args.input`.
3. `ApprovalService.RequestApproval`: when `toolName == "AskUserQuestion"`, skip `ApprovalPolicy.Decide` (approval
   settings don't apply to questions) and show the question form; return `{ approved: true, updatedInput: { questions,
   answers } }`, or `{ approved: false, reason: "The user closed the question without answering." }`.

Recommendation: do this first. A palette MCP tool (`civil3d_ask`) is only worth it if phase 2 shows that the four-option,
choice-only format is too narrow (see below).

### Object pickers and station ranges

`AskUserQuestion` has no field types: only options and free text. Two ways to get a picker:

- **The form adds it.** Each question gets an "Other" text box and a "Pick in drawing" button that fills the text box
  with the picked object's name and handle. The form can't know the object type, so it picks any entity.
- **`civil3d_ask` MCP tool** with typed fields (`choice`, `text`, `number`, `station range`, `pick` with an object type
  such as `Alignment`). Claude would call it like any tool; the palette pre-approves it and shows the same form.

Recommendation: the first, in phase 2. Claude usually already knows the candidates from a `civil3d_query`, so it can list
them as options (the "which alignment" case is a choice, not a pick). Revisit `civil3d_ask` only if users keep typing
station ranges or picking by hand.

### Where the form appears

- **Modal dialog** (like `ApprovalForm`): simplest, matches approvals, but blocks the drawing and the palette (no scrolling
  back to read the plan, no picking).
- **Panel in the palette** above the input row (like `SlashPopup`): one question per row, option buttons, an "Other" box,
  Submit and Skip. The drawing stays usable.

Recommendation: the panel. The RPC thread waits on a `TaskCompletionSource`; the panel completes it. After the answer, the
log shows the questions and answers as an info block under the turn's steps, so history and `/export` keep them.

### While the turn waits

- The spinner's activity line says "Waiting for your answer"; the input box is disabled while the panel is open (typing a
  new message can't start a turn anyway, `ClaudeSession.IsRunning`).
- Stop kills the process: the panel must close too. Close it when `SetBusy(false)` arrives with the request still open,
  and when the RPC times out (`CIVIL3D_APPROVAL_TIMEOUT`).
- One question form at a time, behind the same `DialogGate` lock as approvals.

### Plan first

Add to the Plan first system prompt: "If a choice the plan depends on is unclear (object, surface, station range, design
value), ask with AskUserQuestion before proposing the plan." The plan then comes back complete and Go needs no further
questions. During the turn Go starts, questions are allowed the same way (for example "Layer XYZ doesn't exist: create
it or use C-ROAD?").

## Phases

| Phase | Scope | Why this order |
|---|---|---|
| 0. Spike | From the command line, with the palette's real arguments plus `AskUserQuestion` in `--tools`, and the civil3d server's `civil3d_approve` patched to return answers: check `deny`, `response`, multi-select, and a wait of 20 min (timeouts). Try the plan-first prompt on Sonnet to see if it asks | The basic path is proven (Findings); these decide the edge cases and the prompt |
| 1. Answers through the approval tool | `--tools`, `approvalTool.ts` pass-through, `ApprovalService` branch; a plain modal form with options and "Other" | Smallest end-to-end version; usable on its own |
| 2. Palette panel | Move the form into an in-layout panel; Skip, Stop and timeout handling; answers in the log; "Pick in drawing" fills "Other" | The better experience, once phase 1 shows how often Claude asks |
| 3. Prompting | System prompt lines for when to ask (and when not to: no questions for things a query can find) for Plan first and normal turns | Tune after watching real use |
| 4. `civil3d_ask` (only if needed) | Typed fields: station range, number, pick by object type | Only if options plus free text prove too narrow |

## Open questions

- Should questions be allowed with Plan first off? (Recommendation: yes; the user asked for help, and a question is cheaper
  than a wrong change and an undo.)
- How many questions per turn before it gets annoying? Claude Code allows several calls; the prompt could ask for one call
  with up to 4 questions.
- Should a saved command (`SavedCommands`) remember answers, so a rerun asks nothing? Probably not for now.
- Does the step list show `AskUserQuestion` as a step ("Asked: Surface") or only the info block? Recommendation: only the
  info block, so the work lines stay about the drawing.

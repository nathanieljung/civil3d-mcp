using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// One JSON-RPC request's link back to the MCP server: progress notifications sent before the
/// response, and a token that is cancelled when the server hangs up.
/// </summary>
internal sealed class RpcRequest
{
  private readonly Func<string, Task> _send;

  public RpcRequest(JsonNode? id, Func<string, Task> send, CancellationToken cancelled)
  {
    Id = id;
    _send = send;
    Cancelled = cancelled;
  }

  public JsonNode? Id { get; }

  /// <summary>A request from inside the plugin (the step viewer's Re-run): no server to report to.</summary>
  public static RpcRequest Local { get; } = new(null, _ => Task.CompletedTask, CancellationToken.None);

  /// <summary>Cancelled when the MCP server closes the connection (it gave up on the request).</summary>
  public CancellationToken Cancelled { get; }

  /// <summary>
  /// Send {"method":"progress","params":{"id":…,"stage":…,…}}. Never throws: a lost
  /// notification only means the server falls back to its own timeout.
  /// </summary>
  public void Progress(string stage, long elapsedMs, string? detail = null)
  {
    var message = new JsonObject
    {
      ["jsonrpc"] = "2.0",
      ["method"] = "progress",
      ["params"] = new JsonObject
      {
        ["id"] = Id?.DeepClone(),
        ["stage"] = stage,
        ["elapsedMs"] = elapsedMs,
        ["detail"] = detail,
      },
    };
    try { _ = _send(message.ToJsonString()).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); }
    catch { /* connection already gone */ }
  }

  /// <summary>
  /// The last report: how long the script's code ran and how long Civil 3D then spent finishing the
  /// command. Awaited, so it is sent before the response.
  /// </summary>
  public async Task DoneAsync(long scriptMs, long updatingMs)
  {
    var message = new JsonObject
    {
      ["jsonrpc"] = "2.0",
      ["method"] = "progress",
      ["params"] = new JsonObject
      {
        ["id"] = Id?.DeepClone(),
        ["stage"] = "done",
        ["elapsedMs"] = scriptMs + updatingMs,
        ["scriptMs"] = scriptMs,
        ["updatingMs"] = updatingMs,
      },
    };
    try { await _send(message.ToJsonString()); }
    catch { /* connection already gone */ }
  }
}

/// <summary>
/// Why Civil 3D hasn't started a queued script: AutoCAD only runs it at an idle command line,
/// so a running command, typed text, an open prompt or dialog, or another script holds it back.
/// Commands are tracked from document events (main thread); the reason is read from any thread.
/// </summary>
internal static class CommandWatch
{
  private static readonly object Gate = new();
  private static readonly Dictionary<Document, List<string>> Active = new();
  private static string? _runningScript;
  private static bool _updating;
  private static string? _observed;   // what the last idle check found in the way

  /// <summary>Start tracking commands (main thread, once).</summary>
  public static void Start()
  {
    var docs = App.DocumentManager;
    foreach (Document doc in docs) Track(doc);
    docs.DocumentCreated += (_, e) => { if (e.Document != null) Track(e.Document); };
    docs.DocumentToBeDestroyed += (_, e) => { if (e.Document != null) lock (Gate) Active.Remove(e.Document); };
  }

  private static void Track(Document doc)
  {
    doc.CommandWillStart += (_, e) => Change(doc, e.GlobalCommandName, add: true);
    doc.CommandEnded += (_, e) => Change(doc, e.GlobalCommandName, add: false);
    doc.CommandCancelled += (_, e) => Change(doc, e.GlobalCommandName, add: false);
    doc.CommandFailed += (_, e) => Change(doc, e.GlobalCommandName, add: false);
  }

  private static void Change(Document doc, string name, bool add)
  {
    lock (Gate)
    {
      if (!Active.TryGetValue(doc, out var list)) Active[doc] = list = new List<string>();
      if (add) list.Add(name);
      else list.Remove(name);
    }
  }

  /// <summary>A Claude script is running on the main thread (null when none).</summary>
  public static string? RunningScript
  {
    get { lock (Gate) return _runningScript; }
    set { lock (Gate) { _runningScript = value; _updating = false; } }
  }

  /// <summary>The running script's code is done; AutoCAD is finishing the command (regenerating, rebuilding).</summary>
  public static void ScriptCodeDone()
  {
    lock (Gate) _updating = _runningScript != null;
  }

  /// <summary>
  /// Whether the user is in the middle of something: a command (CMDACTIVE, CommandInProgress), a
  /// dialog or a script. Read on the main thread; when it doesn't answer within a second it's busy.
  /// AutoCAD cancels the active command to run a queued command-context callback, so scripts are
  /// only queued once this says idle: what the user is doing comes first.
  /// </summary>
  public static async Task<bool> IsIdleAsync()
  {
    var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
    UiThread.Post(() =>
    {
      try
      {
        int active = Convert.ToInt32(App.GetSystemVariable("CMDACTIVE"));
        var command = App.DocumentManager.MdiActiveDocument?.CommandInProgress;
        answer.TrySetResult(
          !string.IsNullOrEmpty(command) ? $"the {command} command is active in Civil 3D"
          : (active & 8) != 0 ? "a dialog is open in Civil 3D"
          : (active & (4 | 32)) != 0 ? "a script or AutoLISP routine is running in Civil 3D"
          : active != 0 ? "a command is active in Civil 3D"
          : null);
      }
      catch (Exception ex)
      {
        answer.TrySetResult($"Civil 3D's state couldn't be read ({ex.Message})");
      }
    });
    var first = await Task.WhenAny(answer.Task, Task.Delay(1000));
    var reason = first == answer.Task ? answer.Task.Result : "Civil 3D is busy";
    lock (Gate) _observed = reason;
    return reason == null;
  }

  /// <summary>"the OFFSET command is active", or the general reason when nothing is tracked.</summary>
  public static string BusyReason()
  {
    lock (Gate)
    {
      if (_runningScript != null)
        return _updating
          ? $"Civil 3D is still updating the drawing after the Claude script \"{_runningScript}\" (e.g. rebuilding or redrawing objects)"
          : $"another Claude script is still running (\"{_runningScript}\")";
      if (_observed != null) return _observed;
      var names = Active.Values.SelectMany(l => l).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
      if (names.Count > 0) return $"the {string.Join(", ", names)} command is active in Civil 3D";
    }
    return "the Civil 3D command line is busy (text typed at the command line, a prompt or a dialog open)";
  }
}

/// <summary>
/// Watches one script from the moment it is queued until it finishes:
/// <list type="bullet">
/// <item>While it waits for the command line, it reports "waiting" with the reason, shows the reason
/// in the palette, and gives up after the start timeout (or when the server hangs up). A script
/// that was given up never runs later, so nothing changes behind Claude's back.</item>
/// <item>Once it runs, it reports "running" every few seconds, from a background thread (the main
/// thread is busy with the script), so the server knows Civil 3D is working, not stuck. It keeps
/// reporting after the script's code returns, until the response is sent: AutoCAD finishes the
/// command first (regenerating and rebuilding what the script changed), which can take minutes,
/// e.g. redrawing a large corridor.</item>
/// </list>
/// </summary>
internal sealed class ScriptWatch
{
  private const int Waiting = 0, Running = 1, GivenUp = 2, Updating = 3, Done = 4;
  private static readonly TimeSpan Beat = TimeSpan.FromSeconds(5);

  private readonly RpcRequest _request;
  private readonly string _description;
  private readonly TimeSpan _startTimeout;
  private readonly bool _report;
  private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
  private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private int _state = Waiting;
  private long _startedAtMs;
  private long _codeDoneAtMs;
  private bool _showedWait;
  private long _deadlineMs;         // when a script still waiting is given up (the prompt can extend it)
  private volatile bool _dropped;   // the user dropped it from the prompt
  private volatile bool _forced;    // the user chose to cancel their command so it runs

  public ScriptWatch(RpcRequest request, string description, TimeSpan startTimeout, bool report)
  {
    _request = request;
    _description = description;
    _startTimeout = startTimeout;
    _report = report;
    _deadlineMs = (long)startTimeout.TotalMilliseconds;
  }

  // ---- What the wait prompt (ScriptWaitFeature) reads and does -------------------

  public string Description => _description;
  public string Reason => CommandWatch.BusyReason();
  public bool Dropped => _dropped;
  public bool Forced => _forced;

  /// <summary>The user's own command can be cancelled; another Claude script can't.</summary>
  public bool CanForce => CommandWatch.RunningScript == null;

  public TimeSpan Remaining =>
    TimeSpan.FromMilliseconds(Math.Max(0, Interlocked.Read(ref _deadlineMs) - _clock.ElapsedMilliseconds));

  public void Extend(TimeSpan by)
  {
    // From now, so "1 more minute" means a minute from the click even after the deadline passed
    long now = _clock.ElapsedMilliseconds, current = Interlocked.Read(ref _deadlineMs);
    Interlocked.Exchange(ref _deadlineMs, Math.Max(current, now) + (long)by.TotalMilliseconds);
    PluginLog.Write($"User gave \"{_description}\" {by.TotalMinutes:0} more min to start");
  }

  public void Drop() => _dropped = true;

  /// <summary>Queue the script now: AutoCAD cancels the active command to run it.</summary>
  public void Force()
  {
    _forced = true;
    PluginLog.Write($"User cancelled their command so \"{_description}\" can run");
  }

  private bool OutOfTime =>
    _dropped || _request.Cancelled.IsCancellationRequested || _clock.ElapsedMilliseconds >= Interlocked.Read(ref _deadlineMs);

  /// <summary>In the command context, before the script runs: false when it was given up.</summary>
  public bool TryStart()
  {
    if (Interlocked.CompareExchange(ref _state, Running, Waiting) != Waiting) return false;
    _startedAtMs = _clock.ElapsedMilliseconds;
    CommandWatch.RunningScript = _description;
    if (_showedWait) ClaudePalette.Post(c => c.SetActivity(null));
    ScriptWaitFeature.Hide(this);
    if (_report) _request.Progress("running", 0);
    _started.TrySetResult();
    return true;
  }

  /// <summary>In the command context, after the script's code ran: AutoCAD still has to finish the command.</summary>
  public void Finish()
  {
    _codeDoneAtMs = _clock.ElapsedMilliseconds;
    Volatile.Write(ref _state, Updating);
    CommandWatch.ScriptCodeDone();
    _codeDone.TrySetResult();
  }

  /// <summary>Set when the script's code has run (its result and any error are captured by then).</summary>
  private readonly TaskCompletionSource _codeDone = new(TaskCreationOptions.RunContinuationsAsynchronously);

  /// <summary>
  /// Queue the script once the user isn't in a command, then wait for it, reporting progress.
  /// Throws CIVIL3D.BUSY when it never started.
  /// </summary>
  public async Task RunAsync(Func<Task> queue)
  {
    using var beat = new Timer(_ => Tick(), null, TimeSpan.Zero, Beat);

    // The user's command comes first: AutoCAD would cancel it to run the script. The wait
    // prompt can extend the wait, drop the script, or cancel the command (Force).
    while (!_forced && !await CommandWatch.IsIdleAsync())
    {
      if (OutOfTime) GiveUp();
      try { await Task.Delay(500, _request.Cancelled); }
      catch (OperationCanceledException) { }
    }
    if (_dropped || _request.Cancelled.IsCancellationRequested) GiveUp();
    var queued = queue();

    // Queued: AutoCAD runs it as soon as it can (a dialog still has to close first)
    while (true)
    {
      var tick = Task.Delay(500);
      if (await Task.WhenAny(_started.Task, queued, tick) != tick) break;
      if (OutOfTime && !_forced) GiveUp();
    }
    // Started (or failed before starting): wait for the script's code, however long it takes.
    // AutoCAD then finishes the command, but only when its message loop runs: with nobody using
    // Civil 3D that waited minutes (a 1 s edit took up to 16 min to report back) until the user
    // clicked or pressed Esc. So answer as soon as the code has run (the change is committed by
    // then), and nudge the message loop until AutoCAD has finished the command.
    try
    {
      await Task.WhenAny(queued, _codeDone.Task);
      if (!_codeDone.Task.IsCompleted) await queued;   // failed before the code ran: throws its error
    }
    catch
    {
      ScriptWaitFeature.Hide(this);
      Interlocked.Exchange(ref _state, Done);
      throw;
    }
    ScriptWaitFeature.Hide(this);
    long code = _codeDoneAtMs - _startedAtMs;
    if (_report) await _request.DoneAsync(code, 0);
    _ = FinishCommandAsync(queued, code);
  }

  /// <summary>
  /// Keep AutoCAD's message loop turning (an empty message to the main thread four times a second,
  /// like the mouse moving) until it has finished the script's command, then clear the busy state.
  /// </summary>
  private async Task FinishCommandAsync(Task queued, long codeMs)
  {
    try
    {
      while (!queued.IsCompleted)
      {
        UiThread.Post(static () => { });
        await Task.WhenAny(queued, Task.Delay(250));
      }
    }
    catch { /* the command's own errors were already reported */ }
    finally
    {
      Interlocked.Exchange(ref _state, Done);
      CommandWatch.RunningScript = null;
      long updating = _clock.ElapsedMilliseconds - _startedAtMs - codeMs;
      PluginLog.Write($"\"{_description}\": script {codeMs / 1000.0:0.0}s, Civil 3D finished the command {updating / 1000.0:0.0}s later");
    }
  }

  /// <summary>Give the script up, unless it already started (then the caller keeps waiting for it).</summary>
  private void GiveUp()
  {
    if (Interlocked.CompareExchange(ref _state, GivenUp, Waiting) != Waiting) return;
    var reason = CommandWatch.BusyReason();
    if (_showedWait) ClaudePalette.Post(c => c.SetActivity(null));
    ScriptWaitFeature.Hide(this);
    PluginLog.Write($"Gave up waiting to start \"{_description}\" after {_clock.Elapsed.TotalSeconds:0}s" +
                    (_dropped ? " (dropped by the user)" : "") + $": {reason}");
    throw new JsonRpcDispatchException("CIVIL3D.BUSY",
      _dropped
        ? $"The user dropped this script while it waited because {reason}. Nothing was changed. " +
          "Don't run it again on your own: ask the user how they want to continue."
      : _request.Cancelled.IsCancellationRequested
        ? $"The request was cancelled before Civil 3D started the script ({reason}). Nothing was changed."
        : $"Civil 3D did not start the script within {Math.Round(Interlocked.Read(ref _deadlineMs) / 1000.0):0}s because {reason}. " +
          "Nothing was changed. The user's work comes first, so the script waited rather than interrupting it: ask the " +
          "user to tell you when they're done, then try again.");
  }

  private void Tick()
  {
    var now = _clock.ElapsedMilliseconds;
    switch (Volatile.Read(ref _state))
    {
      case Waiting:
        var reason = CommandWatch.BusyReason();
        if (_report) _request.Progress("waiting", now, reason);
        // After a moment, tell the user what is holding Claude up
        if (now >= 2000 && !_showedWait)
        {
          _showedWait = true;
          ClaudePalette.Post(c => c.SetActivity("Waiting for you to finish in Civil 3D"));
          ScriptWaitFeature.Show(this);
        }
        break;
      case Running:
        if (_report) _request.Progress("running", now - _startedAtMs);
        break;
      case Updating:
        if (_report) _request.Progress("running", now - _startedAtMs, "the script is done; Civil 3D is updating the drawing");
        break;
    }
  }
}

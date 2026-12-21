using System.Runtime.InteropServices;
using Autodesk.AutoCAD.Interop;

// Its own namespace so scripts import just these types (RoslynExecutor)
namespace Civil3DMcpPlugin.SheetSetModel;

/// <summary>One thing the watcher saw.</summary>
/// <param name="Source">"db" (the watched set's events), "mgr" (the Sheet Set Manager's), "state" or "diff" (found by the watcher).</param>
public sealed record SheetSetEvent(DateTime Time, string Source, string Event, string? Type, string? Id, string? Name, string? Detail);

/// <summary>
/// Experiment: records the Sheet Set Manager's events for one sheet set, to learn how cloud-connected
/// (Connected SSM) sets sync edits between users. On each event it also notes changes in lock, fingerprint,
/// read-only, file time and revision, and on database-level events compares every sheet's number and title
/// with the last snapshot (no event names the sheet that changed). The state is also polled every few
/// seconds, because on cloud sets taking the lock (the fingerprint changes) and saving (the lock is
/// released) raise no event. Kept for the
/// Civil 3D session, also appended to ssm-events.log in the palette's work folder.
/// </summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class SheetSetWatcher : IAcSmEvents
{
  private const int MaxEvents = 5000;
  private const int PollMs = 3000;
  private static readonly TimeSpan DiffEvery = TimeSpan.FromMilliseconds(300);

  /// <summary>Events after which the whole set is compared with the last snapshot.</summary>
  private static readonly HashSet<AcSmEvent> DiffEvents = new()
  {
    AcSmEvent.SHEETS_RENUMBERED, AcSmEvent.ACSM_DATABASE_CHANGED, AcSmEvent.ACSM_DATABASE_LOAD_COMPLETE,
    AcSmEvent.ACSM_DATABASE_UNLOCKED,
    // RELOAD_COMPLETE and MODIFIED_BY_USER, 2027 and later (by value: older interops don't name them)
    (AcSmEvent)28, (AcSmEvent)29,
  };

  private readonly object _gate = new();
  private readonly List<SheetSetEvent> _pending = new();
  private readonly IAcSmSheetSetMgr _mgr;
  private readonly AcSmDatabase _db;
  private readonly string _logPath;
  private int _dbCookie = -1, _mgrCookie = -1;
  private List<SheetRow> _snapshot;
  private string _state;
  private DateTime _lastDiff = DateTime.MinValue;
  private bool _inHandler;
  // A UI timer, so the poll runs on AutoCAD's main thread like the events (AcSm objects belong to it).
  // Watch() runs in a script on the main thread, so the timer is created there.
  private readonly System.Windows.Forms.Timer _poll = new() { Interval = PollMs };

  public string File { get; }
  public DateTime Started { get; } = DateTime.Now;
  public int Total { get; private set; }

  internal SheetSetWatcher(IAcSmSheetSetMgr mgr, AcSmDatabase db, string logPath)
  {
    _mgr = mgr;
    _db = db;
    _logPath = logPath;
    File = db.GetFileName();
    _snapshot = SheetSetTools.Rows(db);
    _state = SheetSetTools.StateLine(db);
    Add("state", "watching", null, null, null, $"{_snapshot.Count} sheets; {_state}");
    _dbCookie = db.Register(this);
    try { _mgrCookie = mgr.Register(this); } catch (Exception ex) { Add("state", "manager events unavailable", null, null, null, ex.Message); }
    _poll.Tick += (_, _) => Poll();
    _poll.Start();
  }

  /// <summary>Events since the last call (and clears them unless <paramref name="clear"/> is false).</summary>
  public List<SheetSetEvent> Take(bool clear = true)
  {
    lock (_gate)
    {
      var list = _pending.ToList();
      if (clear) _pending.Clear();
      return list;
    }
  }

  internal void Stop()
  {
    try { _poll.Stop(); _poll.Dispose(); } catch { }
    try { if (_dbCookie >= 0) _db.Unregister(_dbCookie); } catch { }
    try { if (_mgrCookie >= 0) _mgr.Unregister(_mgrCookie); } catch { }
    _dbCookie = _mgrCookie = -1;
    Add("state", "stopped", null, null, null, null);
  }

  // Called by AcSm. Never throw back into it.
  public void OnChanged(AcSmEvent eventcode, IAcSmPersist comp)
  {
    if (_inHandler) return; // reading the set below can raise events of its own
    _inHandler = true;
    try
    {
      string? type = null, id = null, name = null;
      try { type = comp?.GetTypeName(); } catch { }
      try { id = comp?.GetObjectId()?.GetHandle(); } catch { }
      try
      {
        name = comp switch
        {
          IAcSmSheet s => $"{s.GetNumber()} {s.GetTitle()}",
          AcSmDatabase d => d.GetFileName(),
          IAcSmComponent c => c.GetName(),
          _ => null,
        };
      }
      catch { }

      // The manager reports every open set; keep the ones about this set (or about no set in particular)
      var source = "db";
      if (comp is AcSmDatabase other && !SameFile(other))
      {
        Add("mgr", eventcode.ToString(), type, id, name, "another sheet set");
        return;
      }
      Add(source, eventcode.ToString(), type, id, name, null);
      CheckState("state changed");
      if (DiffEvents.Contains(eventcode) && DateTime.Now - _lastDiff > DiffEvery) Diff();
    }
    catch (Exception ex)
    {
      Add("state", "watcher error", null, null, null, ex.Message);
    }
    finally
    {
      _inHandler = false;
    }
  }

  // Timer: catches what raises no event (on cloud sets, taking the lock and saving)
  private void Poll()
  {
    if (_inHandler) return;
    _inHandler = true;
    try
    {
      if (CheckState("state changed, no event")) Diff();
    }
    catch (Exception ex)
    {
      Add("state", "watcher poll error", null, null, null, ex.Message);
    }
    finally
    {
      _inHandler = false;
    }
  }

  /// <summary>Logs a change in the state line; true when it changed.</summary>
  private bool CheckState(string label)
  {
    var state = SheetSetTools.StateLine(_db);
    if (state == _state) return false;
    Add("state", label, null, null, null, $"{_state}  =>  {state}");
    _state = state;
    return true;
  }

  /// <summary>Compares every sheet with the last snapshot and logs the differences.</summary>
  private void Diff()
  {
    _lastDiff = DateTime.Now;
    var rows = SheetSetTools.Rows(_db);
    var diff = SheetDiff.Compare(_snapshot, rows);
    if (diff.Count == 0) return;
    Add("diff", $"{diff.Count} sheet change(s)", null, null, null,
      string.Join("\n", diff.Take(50)) + (diff.Count > 50 ? $"\n... {diff.Count - 50} more" : ""));
    _snapshot = rows;
  }

  private bool SameFile(AcSmDatabase other)
  {
    try { return string.Equals(other.GetFileName(), File, StringComparison.OrdinalIgnoreCase); }
    catch { return true; }
  }

  private void Add(string source, string ev, string? type, string? id, string? name, string? detail)
  {
    var e = new SheetSetEvent(DateTime.Now, source, ev, type, id, name, detail);
    lock (_gate)
    {
      _pending.Add(e);
      if (_pending.Count > MaxEvents) _pending.RemoveRange(0, _pending.Count - MaxEvents);
      Total++;
    }
    try
    {
      System.IO.File.AppendAllText(_logPath,
        $"{e.Time:yyyy-MM-dd HH:mm:ss.fff}\t{source}\t{ev}\t{type}\t{id}\t{name}\t{detail?.Replace("\n", " | ")}{Environment.NewLine}");
    }
    catch { }
  }
}

using Autodesk.AutoCAD.Interop;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

// Its own namespace so scripts import just these types (RoslynExecutor)
namespace Civil3DMcpPlugin.SheetSetModel;

/// <summary>An open sheet set, as listed by <see cref="SheetSetTools.List"/>.</summary>
public sealed record SheetSetSummary(string Name, string File, int Sheets, bool ReadOnly, bool? CloudBased, string Lock);

/// <summary>A sheet and where it lives.</summary>
public sealed record SheetInfo(
  string Id, string Subset, string Number, string Title, string Description, bool DoNotPlot,
  string? Layout, string? Drawing, IReadOnlyDictionary<string, string> Properties);

/// <summary>A sheet set read by <see cref="SheetSetTools.Read"/>: its properties, subsets in order, and every sheet in order.</summary>
/// <param name="FileWritten">When the .dst was last written (UTC): shows whether a renumber reached the disk (not on cloud sets).</param>
/// <param name="Duplicates">Sheet numbers on more than one sheet, each as "number: sheet; sheet" (with "same title" when the titles match too).</param>
public sealed record SheetSetInfo(
  string Name, string File, string Description, bool ReadOnly, bool? CloudBased, string Lock, DateTime? FileWritten,
  IReadOnlyDictionary<string, string> Properties, IReadOnlyList<string> Subsets, IReadOnlyList<SheetInfo> Sheets,
  IReadOnlyList<string> Duplicates);

/// <summary>A sheet set's save and sync state (<see cref="SheetSetTools.State"/>).</summary>
public sealed record SheetSetState(
  string File, bool ReadOnly, bool? CloudBased, string? CloudFileId, string Lock, string? LockOwner, bool? Dirty,
  int? Revision, string? Fingerprint, bool? Loaded, DateTime? FileWritten, long FileSize);

/// <summary>A watch started by <see cref="SheetSetTools.Watch"/>.</summary>
public sealed record WatchStart(string Watching, string Log, SheetSetState State);

/// <summary>What <see cref="SheetSetTools.WatchEvents"/> returns.</summary>
/// <param name="Watching">The watched .dst; null when no watch is running.</param>
/// <param name="RecordedSinceStart">Every event since the watch started (read or not).</param>
/// <param name="Unread">How many are in <paramref name="Events"/>: the ones not read before.</param>
public sealed record WatchReport(string? Watching, DateTime? Since, int RecordedSinceStart, int Unread, IReadOnlyList<SheetSetEvent> Events);

/// <summary>What <see cref="SheetSetTools.ApplyRenumber"/> did.</summary>
/// <param name="Saved">The .dst file was rewritten (its time or size changed). False means the edits may only be in memory (always false on shared cloud sets, which save to the cloud).</param>
public sealed record RenumberResult(int Changed, bool Saved, string File, IReadOnlyList<string> Notes);

/// <summary>
/// Sheet Set Manager access for scripts (the <c>SheetSets</c> global), through the AcSm COM API.
/// Works on the sheet sets the Sheet Set Manager has open, or a .dst by path. Reading is allowed in
/// civil3d_query; ApplyRenumber needs civil3d_execute (ScriptGuard blocks it in queries).
/// </summary>
public sealed class SheetSetTools
{
  private readonly Func<string, string> _allowed;
  private readonly string _drawing;
  private readonly string? _layout;

  internal SheetSetTools(Func<string, string> allowed, string drawing, string? layout)
  {
    _allowed = allowed;
    _drawing = drawing;
    _layout = layout;
  }

  /// <summary>The sheet sets the Sheet Set Manager has open.</summary>
  public List<SheetSetSummary> List()
  {
    var list = new List<SheetSetSummary>();
    var e = Manager().GetDatabaseEnumerator();
    for (var db = e.Next(); db != null; db = e.Next())
    {
      var file = db.GetFileName();
      list.Add(new SheetSetSummary(db.GetSheetSet().GetName(), file, Rows(db).Count, IsReadOnly(file), CloudBased(db), LockName(db)));
    }
    return list;
  }

  /// <summary>
  /// A sheet set's subsets and sheets, and its duplicate sheet numbers. <paramref name="dstPath"/>: a .dst
  /// path, or null for the set this drawing belongs to (or the only set the Sheet Set Manager has open).
  /// <paramref name="details"/> false leaves out each sheet's drawing path, description and custom
  /// properties (keeps the layout name), for large sets whose full result is too big to return.
  /// </summary>
  public SheetSetInfo Read(string? dstPath = null, bool details = true)
  {
    using var open = Open(dstPath);
    var db = open.Db;
    var set = db.GetSheetSet();
    var subsets = new List<string>();
    var sheets = new List<SheetInfo>();
    Walk(set, "", subsets, (sheet, subset) =>
    {
      string? layout = null, drawing = null;
      try
      {
        var r = sheet.GetLayout();
        if (r != null) { layout = r.GetName(); if (details) drawing = Resolve(r); }
      }
      catch { /* a sheet with a broken layout reference still lists */ }
      sheets.Add(new SheetInfo(
        Id(sheet), subset, sheet.GetNumber() ?? "", sheet.GetTitle() ?? "", details ? sheet.GetDesc() ?? "" : "", sheet.GetDoNotPlot(),
        layout, drawing, details ? Properties(sheet.GetCustomPropertyBag()) : new Dictionary<string, string>()));
    });
    var byId = sheets.ToDictionary(s => s.Id);
    var duplicates = SheetNumbering.Duplicates(sheets.Select(s => new SheetRow(s.Id, s.Subset, s.Number, s.Title, s.DoNotPlot)))
      .Select(d => $"{d.Number}{(d.SameTitle ? " (same title)" : "")}: " +
                   string.Join("; ", d.Ids.Select(id => $"{id} \"{byId[id].Title}\" layout {byId[id].Layout ?? "?"} in \"{byId[id].Subset}\"")))
      .ToList();
    var file = db.GetFileName();
    var written = Stamp(file).Item1;
    return new SheetSetInfo(set.GetName(), file, set.GetDesc() ?? "", IsReadOnly(file), CloudBased(db), LockName(db),
      written == default ? null : written, Properties(set.GetCustomPropertyBag()), subsets, sheets, duplicates);
  }

  /// <summary>
  /// What <paramref name="rule"/> would change, without changing anything: every sheet in scope
  /// with old and new values, warnings, a Markdown <c>Table</c> to show the user, and the <c>Token</c>
  /// ApplyRenumber needs.
  /// </summary>
  public RenumberPlan PreviewRenumber(RenumberRule rule, string? dstPath = null) =>
    Preview(rows => SheetNumbering.Plan(rows, rule), dstPath, nameof(ApplyRenumber));

  /// <summary>
  /// What setting these values on these sheets would change (see <see cref="SheetEdit"/>: a sheet by id,
  /// layout or current number), with warnings, a <c>Table</c> and the <c>Token</c> ApplySheetEdits needs.
  /// </summary>
  public RenumberPlan PreviewSheetEdits(IEnumerable<SheetEdit> edits, string? dstPath = null) =>
    Preview(rows => SheetNumbering.PlanEdits(rows, edits.ToList()), dstPath, nameof(ApplySheetEdits));

  /// <summary>Sets the values the preview with this <paramref name="token"/> showed; otherwise as ApplyRenumber.</summary>
  public RenumberResult ApplySheetEdits(IEnumerable<SheetEdit> edits, string token, string? dstPath = null, bool allowUntestedVersion = false)
  {
    var list = edits.ToList();
    return Apply(rows => SheetNumbering.PlanEdits(rows, list), token, dstPath, allowUntestedVersion, nameof(ApplySheetEdits));
  }

  /// <param name="apply">The apply method's name, for the messages.</param>
  private RenumberPlan Preview(Func<List<SheetRow>, RenumberPlan> planner, string? dstPath, string apply)
  {
    using var open = Open(dstPath);
    var plan = planner(Rows(open.Db));
    var extra = SaveWarnings(open, apply);
    // Warnings aren't part of the token, so adding them here doesn't change what the apply checks
    return extra.Count == 0 ? plan : plan with { Warnings = plan.Warnings.Concat(extra).ToList() };
  }

  /// <summary>What the preview should say about saving this set (read-only, cloud).</summary>
  private static List<string> SaveWarnings(OpenDb open, string apply)
  {
    var file = open.Db.GetFileName();
    var extra = new List<string>();
    var cloud = CloudBased(open.Db) == true;
    if (cloud && !open.OpenedHere) extra.Add(CloudSharedWarning(apply));
    else if (IsReadOnly(file)) extra.Add($"The sheet set file is read-only, so {apply} will refuse. " + ReadOnlyHint(open.Db));
    else if (cloud) extra.Add(CloudSaveWarning(apply));
    return extra;
  }

  private static string CloudSaveWarning(string apply) =>
    "Cloud-connected set: the Sheet Set Manager saves it to the cloud some time after the change, and the local .dst " +
    $"doesn't change, so {apply} can't confirm the save (Saved = false). Keep Civil 3D open and check the new values " +
    "in the Sheet Set Manager.";

  private static string CloudSharedWarning(string apply)
  {
    var major = App.Version.Major;
    if (major < CloudTestedMajor) return $"Shared cloud set: {apply} needs Civil 3D 2027 to save it, so it will refuse.";
    return $"Shared cloud set (EXPERIMENTAL): {apply} makes the changes in the Sheet Set Manager's copy and leaves the cloud " +
           "save to it; the API can't confirm the save. Start SheetSets.Watch before applying, and have the user check the result. " +
           (major > CloudTestedMajor
             ? $"Tested on Civil 3D 2027 only; this is AutoCAD {App.Version}, so {apply} refuses unless the user agrees to " +
               "try it (allowUntestedVersion: true)."
             : "Tested on Civil 3D 2027.") +
           " If the Sheet Set Manager shows \"Session Timed Out\", have the user reload the sheet set first.";
  }

  /// <summary>
  /// What these custom property edits would change (see <see cref="PropertyEdit"/>: Scope "set", a subset path,
  /// or a sheet by id, layout or number), with warnings, a <c>Table</c> and the <c>Token</c> ApplyPropertyEdits needs.
  /// </summary>
  public PropertyPlan PreviewPropertyEdits(IEnumerable<PropertyEdit> edits, string? dstPath = null)
  {
    using var open = Open(dstPath);
    var plan = SheetProperties.Plan(Owners(open.Db), Rows(open.Db), edits.ToList());
    var extra = SaveWarnings(open, nameof(ApplyPropertyEdits));
    return extra.Count == 0 ? plan : plan with { Warnings = plan.Warnings.Concat(extra).ToList() };
  }

  /// <summary>
  /// Sets the custom property values the preview with this <paramref name="token"/> showed (keeping each
  /// property's flags), with the same checks, cloud path and version limit as ApplyRenumber.
  /// </summary>
  public RenumberResult ApplyPropertyEdits(IEnumerable<PropertyEdit> edits, string token, string? dstPath = null, bool allowUntestedVersion = false)
  {
    using var open = Open(dstPath);
    var plan = SheetProperties.Plan(Owners(open.Db), Rows(open.Db), edits.ToList());
    var todo = plan.Changes.Where(c => c.Changed).ToList();
    var job = new Job(plan.Token, plan.Changed, db => EditProperties(db, todo), db =>
    {
      var now = Owners(db).ToDictionary(o => o.Kind + "\n" + o.Key);
      return todo.Where(c => !now.TryGetValue(c.Kind + "\n" + c.Key, out var o) ||
                             !o.Properties.TryGetValue(c.Name, out var p) || p.Value != c.NewValue)
        .Select(c => $"{c.Label}: {c.Name}").ToList();
    }, null);
    return Run(open, job, token, allowUntestedVersion, nameof(ApplyPropertyEdits));
  }

  private static int EditProperties(AcSmDatabase db, List<PropertyChange> changes)
  {
    var components = Components(db);
    var changed = 0;
    db.LockDb(db);
    var commit = false;
    try
    {
      foreach (var c in changes)
      {
        if (!components.TryGetValue(c.Kind + "\n" + c.Key, out var comp))
          throw new InvalidOperationException($"{c.Label} wasn't found while applying; nothing was changed.");
        var bag = comp.GetCustomPropertyBag();
        if (c.Create)
        {
          var value = NewPropertyValue();
          value.InitNew(comp);
          value.SetFlags((PropertyFlags)(int)c.Flags);
          value.SetValue(c.NewValue);
          bag.SetProperty(c.Name, value);
        }
        else
        {
          bag.GetProperty(c.Name).SetValue(c.NewValue);   // the value object keeps its flags
        }
        changed++;
      }
      commit = true;
    }
    finally
    {
      db.UnlockDb(db, commit);
    }
    return changed;
  }

  private static AcSmCustomPropertyValue NewPropertyValue()
  {
    var progId = $"AcSmComponents.AcSmCustomPropertyValue.{App.Version.Major}";
    var type = Type.GetTypeFromProgID(progId) ?? throw new InvalidOperationException($"{progId} isn't registered.");
    return (AcSmCustomPropertyValue)Activator.CreateInstance(type)!;
  }

  /// <summary>The set, every subset (by path) and every sheet (by id), keyed "kind\nkey".</summary>
  private static Dictionary<string, IAcSmComponent> Components(AcSmDatabase db)
  {
    var map = new Dictionary<string, IAcSmComponent>(StringComparer.OrdinalIgnoreCase);
    var set = db.GetSheetSet();
    map["set\nset"] = set;
    void Visit(IAcSmSubset subset, string path)
    {
      var e = subset.GetSheetEnumerator();
      for (var c = e.Next(); c != null; c = e.Next())
      {
        if (c is IAcSmSheet sheet) map["sheet\n" + Id(sheet)] = sheet;
        else if (c is IAcSmSubset child)
        {
          var childPath = path.Length == 0 ? child.GetName() : path + "/" + child.GetName();
          map["subset\n" + childPath] = child;
          Visit(child, childPath);
        }
      }
    }
    Visit(set, "");
    return map;
  }

  /// <summary>Everything with custom properties: the set, its subsets and its sheets.</summary>
  private static List<PropertyOwner> Owners(AcSmDatabase db)
  {
    var list = new List<PropertyOwner>();
    foreach (var (key, comp) in Components(db))
    {
      var parts = key.Split('\n');
      var label = parts[0] switch
      {
        "set" => "the sheet set",
        "subset" => $"subset \"{parts[1]}\"",
        _ => comp is IAcSmSheet s ? $"sheet {s.GetNumber()} \"{s.GetTitle()}\" ({parts[1]})" : parts[1],
      };
      AcSmCustomPropertyBag? bag = null;
      try { bag = comp.GetCustomPropertyBag(); } catch { }
      list.Add(new PropertyOwner(parts[0], parts[1], label, ReadBag(bag)));
    }
    return list;
  }

  /// <summary>
  /// A public method list of SheetSets, for scripts (reflection is blocked in queries): signatures of the
  /// methods and the members of the types they take and return.
  /// </summary>
  public List<string> Help()
  {
    string Name(Type t) => t.IsGenericType
      ? $"{t.Name[..t.Name.IndexOf('`')]}<{string.Join(", ", t.GetGenericArguments().Select(Name))}>"
      : Nullable.GetUnderlyingType(t) is { } u ? Name(u) + "?" : t.Name;
    var lines = typeof(SheetSetTools).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
      .Select(m => $"{Name(m.ReturnType)} SheetSets.{m.Name}(" +
                   string.Join(", ", m.GetParameters().Select(p => $"{Name(p.ParameterType)} {p.Name}{(p.HasDefaultValue ? " = " + (p.DefaultValue ?? "null") : "")}")) + ")")
      .ToList();
    foreach (var t in new[] { typeof(RenumberRule), typeof(SheetEdit), typeof(PropertyEdit), typeof(RenumberPlan), typeof(PropertyPlan),
                              typeof(RenumberResult), typeof(SheetSetInfo), typeof(SheetInfo), typeof(WatchReport), typeof(SheetSetEvent), typeof(SheetSetState) })
      lines.Add($"{t.Name}: " + string.Join(", ", t.GetProperties().Where(p => p.Name != "EqualityContract").Select(p => $"{Name(p.PropertyType)} {p.Name}")));
    lines.Add("Members are PascalCase in scripts (e.Time, not e.time). Apply* methods need civil3d_execute.");
    return lines;
  }

  /// <summary>Civil 3D 2027 (AutoCAD major version 26): the only version the cloud path was tested on.</summary>
  private const int CloudTestedMajor = 26;

  /// <summary>
  /// Renumbers the sheets as the preview with this <paramref name="token"/> showed, and saves the .dst.
  /// Refuses, changing nothing, when the sheet set changed since the preview, the .dst is read-only, or
  /// someone else has it locked. Exception, experimental: a shared cloud-connected set that the Sheet Set
  /// Manager has open (read-only or not) is edited in the Sheet Set Manager's copy, which
  /// saves to the cloud itself, as after an edit in its Rename and Renumber dialog. Tested on Civil 3D 2027
  /// only; on later versions it refuses unless <paramref name="allowUntestedVersion"/> is true (the user agreed).
  /// </summary>
  public RenumberResult ApplyRenumber(RenumberRule rule, string token, string? dstPath = null, bool allowUntestedVersion = false) =>
    Apply(rows => SheetNumbering.Plan(rows, rule), token, dstPath, allowUntestedVersion, nameof(ApplyRenumber));

  private RenumberResult Apply(Func<List<SheetRow>, RenumberPlan> planner, string token, string? dstPath, bool allowUntestedVersion, string apply)
  {
    using var open = Open(dstPath);
    var plan = planner(Rows(open.Db));
    var job = new Job(plan.Token, plan.Changed, db => Edit(db, plan), db =>
    {
      var now = Rows(db).ToDictionary(r => r.Id);
      return plan.Sheets.Where(c => c.Changed && (!now.TryGetValue(c.Id, out var r) || r.Number != c.NewNumber || r.Title != c.NewTitle))
        .Select(c => $"{c.Id} ({c.OldNumber})").ToList();
    }, FieldsNote);
    return Run(open, job, token, allowUntestedVersion, apply);
  }

  /// <summary>A previewed change to apply: its token, how many items it changes, the edit (inside LockDb) and a check afterwards.</summary>
  /// <param name="Missed">After the edit: the items that don't show their new values.</param>
  /// <param name="FinalNote">Added to the result's notes, if any.</param>
  private sealed record Job(string Token, int Changed, Func<AcSmDatabase, int> Edit, Func<AcSmDatabase, List<string>> Missed, string? FinalNote);

  /// <summary>Checks the token and the set's state, runs the edit, and reports the save (file sets) or the cloud handoff.</summary>
  private RenumberResult Run(OpenDb open, Job job, string token, bool allowUntestedVersion, string apply)
  {
    var db = open.Db;
    var file = db.GetFileName();
    if (!string.Equals(job.Token, token?.Trim(), StringComparison.OrdinalIgnoreCase))
      throw new InvalidOperationException(
        "The sheet set, the rule or the edits changed since the preview (token mismatch). Nothing was changed. Preview again and show the user the new table.");
    if (job.Changed == 0) return new RenumberResult(0, false, file, new[] { "Nothing to change." });

    // A shared cloud set open in the SSM always goes through the SSM's copy. Its local .dst is read-only only
    // sometimes (seen writable when no one else had the set open), so the file attribute doesn't decide it.
    if (CloudBased(db) == true && !open.OpenedHere) return ApplyCloud(db, file, job, allowUntestedVersion, apply);
    if (IsReadOnly(file))
    {
      // A read-only .dst takes the edits in memory and drops them on save with no error, so stop here
      throw new InvalidOperationException(
        $"The sheet set file is read-only, so the Sheet Set Manager can't save it. Nothing was changed. {ReadOnlyHint(db)}");
    }
    var status = db.GetLockStatus();
    if (status != AcSmLockStatus.AcSmLockStatus_UnLocked && status != AcSmLockStatus.AcSmLockStatus_Locked_Local)
    {
      string user = "", machine = "";
      try { db.GetLockOwnerInfo(out user, out machine); } catch { }
      throw new InvalidOperationException(
        $"The sheet set is locked ({LockName(db)}{(user.Length > 0 ? $" by {user} on {machine}" : "")}). Nothing was changed.");
    }

    var before = Stamp(file);
    var notes = new List<string>();
    var changed = job.Edit(db);

    // The save happens on unlock; give the file a moment, then check it was rewritten.
    // Not the fingerprint: on cloud sets it changes when the lock is taken, not on save.
    var saved = false;
    for (var i = 0; i < 20 && !(saved = Stamp(file) != before); i++) Thread.Sleep(100);
    if (!saved)
      notes.Add("NOT SAVED YET: the .dst file hasn't changed, so the new values may only be in the Sheet Set Manager's memory. " +
                (CloudBased(db) == true
                  ? "On cloud-connected sets the Sheet Set Manager saves to the cloud later by itself (after minutes, or when the user " +
                    "clicks off the set, opens a sheet or the set's properties), and the local .dst may never change, so the API " +
                    "can't confirm it. Ask the user to check the numbers in the Sheet Set Manager. "
                  : $"Check with SheetSets.Read() that FileWritten is later than {before.Item1:u}. ") +
                "Tell the user not to close Civil 3D until it's saved.");
    if (job.FinalNote != null) notes.Add(job.FinalNote);
    return new RenumberResult(changed, saved, file, notes);
  }

  private const string FieldsNote =
    "Sheet number and title fields update by themselves when each drawing is opened, regenerated, saved or plotted (FIELDEVAL); " +
    "until then a closed drawing's file (e.g. in the ACC viewer) shows the old values. Nothing else to do.";

  /// <summary>Sets the plan's new values inside one LockDb/UnlockDb; returns the sheets changed.</summary>
  private static int Edit(AcSmDatabase db, RenumberPlan plan)
  {
    var byId = plan.Sheets.Where(s => s.Changed).ToDictionary(s => s.Id);
    var changed = 0;
    db.LockDb(db);
    var commit = false;
    try
    {
      Walk(db.GetSheetSet(), "", null, (sheet, _) =>
      {
        if (!byId.TryGetValue(Id(sheet), out var c)) return;
        if (c.NewNumber != c.OldNumber) sheet.SetNumber(c.NewNumber);
        if (c.NewTitle != c.OldTitle) sheet.SetTitle(c.NewTitle);
        changed++;
      });
      commit = true;
    }
    finally
    {
      db.UnlockDb(db, commit);
    }
    return changed;
  }

  /// <summary>
  /// Experimental: edits a shared cloud set in the Sheet Set Manager's open copy and leaves the save to it.
  /// Doesn't wait afterwards: this runs on AutoCAD's main thread, where the Sheet Set Manager saves.
  /// </summary>
  private RenumberResult ApplyCloud(AcSmDatabase db, string file, Job job, bool allowUntestedVersion, string apply)
  {
    var major = App.Version.Major;
    if (major < CloudTestedMajor)
      throw new InvalidOperationException("Saving to cloud-connected sheet sets needs Civil 3D 2027. Nothing was changed.");
    if (major > CloudTestedMajor && !allowUntestedVersion)
      throw new InvalidOperationException(
        $"Saving to cloud-connected sheet sets was tested on Civil 3D 2027 only, and this is a later version (AutoCAD {App.Version}). " +
        "Nothing was changed. Tell the user; if they want to try anyway, run it again with allowUntestedVersion: true, and check the " +
        "result in the Sheet Set Manager.");

    // Only from rest: not while the user has an edit open here, someone else's changes are arriving, or the set is reloading
    var status = db.GetLockStatus();
    if (status != AcSmLockStatus.AcSmLockStatus_UnLocked)
    {
      var why = status == AcSmLockStatus.AcSmLockStatus_Locked_Local
        ? "an edit in the Sheet Set Manager on this machine hasn't been saved yet (ask the user to close its dialogs and click off the set, then wait a few seconds)"
        : $"its state is {LockName(db)}";
      throw new InvalidOperationException($"The sheet set isn't ready for changes: {why}. Nothing was changed. Try again shortly.");
    }

    var stateBefore = StateLine(db);
    var changed = job.Edit(db);

    // Check the values took in the Sheet Set Manager's copy
    var missed = job.Missed(db);

    var notes = new List<string>
    {
      $"Cloud save ({apply}): the changes were made in the Sheet Set Manager's copy of this shared cloud set, which saves to " +
      "the cloud by itself, as after an edit in its Rename and Renumber dialog (on Civil 3D 2027 it saved within about 2 s and " +
      "other users saw it). The local .dst never changes, so Saved is false and the API can't confirm the save." +
      (major > CloudTestedMajor ? $" Untested version (AutoCAD {App.Version}): the user agreed to try." : ""),
      "To confirm: with SheetSets.Watch running, the lock comes back to unlocked (\"state changed, no event\") when it's saved. " +
      "If it doesn't within a minute, or another user doesn't see the changes, tell the user the cloud save didn't work.",
      $"State before: {stateBefore}",
      $"State after:  {StateLine(db)}",
    };

    // The local palette doesn't redraw after an API edit; ACSM_DATABASE_CHANGED makes it (tested on 2027, changes no data)
    try
    {
      db.NotifyRegisteredEventHandlers(AcSmEvent.ACSM_DATABASE_CHANGED, db);
      notes.Add("Sheet Set Manager palette refreshed.");
    }
    catch (Exception ex)
    {
      notes.Add($"The Sheet Set Manager palette may show the old values ({ex.Message}); SheetSets.RefreshPalette() redraws it.");
    }
    if (missed.Count > 0)
      notes.Add($"WARNING: {missed.Count} item(s) don't show the new values in the Sheet Set Manager's copy: " +
                string.Join("; ", missed.Take(10)) + ".");
    if (job.FinalNote != null) notes.Add(job.FinalNote);
    return new RenumberResult(changed, false, file, notes);
  }

  // ---- Diagnostics (experiments with cloud-connected sets) ------------------------

  /// <summary>
  /// A sheet set's save and sync state: file attributes and time, lock and owner, dirty flag, and on
  /// 2027 the cloud id, revision and fingerprint (from undocumented interfaces; null when unavailable).
  /// </summary>
  public SheetSetState State(string? dstPath = null)
  {
    using var open = Open(dstPath);
    return StateOf(open.Db);
  }

  private static readonly object WatchGate = new();
  private static SheetSetWatcher? _watcher;
  private static OpenDb? _watchedDb;

  /// <summary>
  /// Starts recording the Sheet Set Manager's events for a sheet set (replacing any earlier watch).
  /// Read them with WatchEvents(); they're also appended to ssm-events.log in the palette's work folder.
  /// </summary>
  public WatchStart Watch(string? dstPath = null)
  {
    lock (WatchGate)
    {
      StopWatchingLocked();
      var open = Open(dstPath);
      _watchedDb = open;
      var log = Path.Combine(ClaudePaths.WorkDir, "ssm-events.log");
      _watcher = new SheetSetWatcher(open.Mgr, open.Db, log);
      return new WatchStart(_watcher.File, log, StateOf(open.Db));
    }
  }

  /// <summary>Events recorded since the last call (cleared unless <paramref name="clear"/> is false).</summary>
  public WatchReport WatchEvents(bool clear = true)
  {
    lock (WatchGate)
    {
      if (_watcher == null) return new WatchReport(null, null, 0, 0, new List<SheetSetEvent>());
      var events = _watcher.Take(clear);
      return new WatchReport(_watcher.File, _watcher.Started, _watcher.Total, events.Count, events);
    }
  }

  /// <summary>
  /// Redraws the Sheet Set Manager palette by raising an AcSm event on the set (after an API edit the local
  /// palette keeps showing old values). <paramref name="eventCode"/>: 21 ACSM_DATABASE_CHANGED (default, on
  /// the database: redraws it on 2027, and the cloud applies raise it themselves), 14 SHEETS_RENUMBERED (on
  /// the sheet set: didn't redraw it) or 28 RELOAD_COMPLETE (untested). Changes no data.
  /// </summary>
  public List<string> RefreshPalette(int eventCode = 21, string? dstPath = null)
  {
    if (eventCode is not (14 or 21 or 28))
      throw new ArgumentException("eventCode must be 21 (ACSM_DATABASE_CHANGED), 14 (SHEETS_RENUMBERED) or 28 (RELOAD_COMPLETE).");
    using var open = Open(dstPath);
    var db = open.Db;
    if (open.OpenedHere) throw new InvalidOperationException("The Sheet Set Manager doesn't have this set open, so there's no palette to refresh.");
    var before = StateLine(db);
    IAcSmPersist target = eventCode == 14 ? db.GetSheetSet() : db;
    db.NotifyRegisteredEventHandlers((AcSmEvent)eventCode, target);
    return new List<string> { $"Raised {(AcSmEvent)eventCode} on the {(eventCode == 14 ? "sheet set" : "database")}.", $"State before: {before}", $"State after:  {StateLine(db)}",
      "Ask the user whether the Sheet Set Manager palette now shows the new values." };
  }

  /// <summary>Stops the watch; returns the events not read yet.</summary>
  public List<SheetSetEvent> StopWatching()
  {
    lock (WatchGate)
    {
      var rest = _watcher?.Take() ?? new List<SheetSetEvent>();
      StopWatchingLocked();
      return rest;
    }
  }

  private static void StopWatchingLocked()
  {
    _watcher?.Stop();
    _watcher = null;
    _watchedDb?.Dispose();   // closes the set only if the watch opened it by path
    _watchedDb = null;
  }

  internal static SheetSetState StateOf(AcSmDatabase db)
  {
    var file = db.GetFileName();
    var (written, size) = Stamp(file);
    string? owner = null;
    try
    {
      db.GetLockOwnerInfo(out var user, out var machine);
      if (!string.IsNullOrEmpty(user)) owner = $"{user} on {machine}";
    }
    catch { }
    bool? dirty = null;
    try { dirty = db.GetIsDirty(); } catch { }

    string? cloudId = null, fingerprint = null;
    int? revision = null;
    bool? loaded = null;
#if ACSM_CLOUD
    if (db is IAcSmDatabase_Internal3 i)
    {
      try { cloudId = i.GetCloudFileId(); } catch { }
      try { i.GetFileRevision(out var rev); revision = rev; } catch { }
      try { i.GetDbFingerPrint(out var fp); fingerprint = fp; } catch { }
      try { loaded = i.IsLoaded(); } catch { }
    }
#endif
    return new SheetSetState(file, IsReadOnly(file), CloudBased(db), cloudId, LockName(db), owner, dirty, revision, fingerprint, loaded,
      written == default ? null : written, size);
  }

  /// <summary>Short state summary the watcher compares between events.</summary>
  internal static string StateLine(AcSmDatabase db)
  {
    var s = StateOf(db);
    // On cloud sets only the lock and the fingerprint change: taking the lock changes the fingerprint, a save releases the lock
    return $"lock={s.Lock}{(s.LockOwner != null ? $" ({s.LockOwner})" : "")}, fingerprint={s.Fingerprint}, readOnly={s.ReadOnly}, " +
           $"dirty={s.Dirty}, rev={s.Revision}, written={s.FileWritten:HH:mm:ss}, size={s.FileSize}";
  }

  // ---- AcSm access ---------------------------------------------------------------

  private static IAcSmSheetSetMgr Manager()
  {
    // ProgID by AutoCAD's major version: 25 for 2025/2026, 26 for 2027
    var progId = $"AcSmComponents.AcSmSheetSetMgr.{App.Version.Major}";
    var type = Type.GetTypeFromProgID(progId)
      ?? throw new InvalidOperationException($"The Sheet Set Manager isn't registered ({progId}).");
    return (IAcSmSheetSetMgr)Activator.CreateInstance(type)!;
  }

  /// <summary>An open sheet set database; closed again on dispose if this call opened it.</summary>
  internal sealed class OpenDb : IDisposable
  {
    public required IAcSmSheetSetMgr Mgr { get; init; }
    public required AcSmDatabase Db { get; init; }
    public bool OpenedHere { get; init; }
    public void Dispose()
    {
      if (OpenedHere) try { Mgr.Close(Db); } catch { }
    }
  }

  private OpenDb Open(string? dstPath)
  {
    var mgr = Manager();
    if (!string.IsNullOrWhiteSpace(dstPath))
    {
      var full = _allowed(dstPath);
      AcSmDatabase? found = null;
      try { found = mgr.FindOpenDatabase(full); } catch { }
      if (found != null) return new OpenDb { Mgr = mgr, Db = found };
      if (!File.Exists(full)) throw new FileNotFoundException($"No sheet set file at {full}.");
      return new OpenDb { Mgr = mgr, Db = mgr.OpenDatabase(full, false), OpenedHere = true };
    }

    // The set this drawing's current layout belongs to
    try
    {
      if (_layout != null && mgr.GetParentSheetSet(_drawing, _layout, out _) is { } parent) return new OpenDb { Mgr = mgr, Db = parent };
    }
    catch { }

    var open = new List<AcSmDatabase>();
    var e = mgr.GetDatabaseEnumerator();
    for (var db = e.Next(); db != null; db = e.Next()) open.Add(db);
    return open.Count switch
    {
      1 => new OpenDb { Mgr = mgr, Db = open[0] },
      0 => throw new InvalidOperationException("The Sheet Set Manager has no sheet set open. Pass the .dst path, or ask the user to open the set in the Sheet Set Manager."),
      _ => throw new InvalidOperationException(
        "The Sheet Set Manager has several sheet sets open and this layout isn't in one of them. Pass the .dst path; open sets: " +
        string.Join("; ", open.Select(d => d.GetFileName()))),
    };
  }

  /// <summary>Visits every sheet in set order, with its subset path ("A/B"); collects subset paths when asked.</summary>
  private static void Walk(IAcSmSubset subset, string path, List<string>? subsets, Action<IAcSmSheet, string> visit)
  {
    var e = subset.GetSheetEnumerator();
    for (var c = e.Next(); c != null; c = e.Next())
    {
      switch (c)
      {
        case IAcSmSheet sheet:
          visit(sheet, path);
          break;
        case IAcSmSubset child:
          var childPath = path.Length == 0 ? child.GetName() : path + "/" + child.GetName();
          subsets?.Add(childPath);
          Walk(child, childPath, subsets, visit);
          break;
      }
    }
  }

  internal static List<SheetRow> Rows(AcSmDatabase db)
  {
    var rows = new List<SheetRow>();
    Walk(db.GetSheetSet(), "", null, (s, subset) =>
    {
      string? layout = null;
      try { layout = s.GetLayout()?.GetName(); } catch { }
      rows.Add(new SheetRow(Id(s), subset, s.GetNumber() ?? "", s.GetTitle() ?? "", s.GetDoNotPlot(), layout));
    });
    return rows;
  }

  private static string Id(IAcSmSheet sheet) => sheet.GetObjectId().GetHandle();

  /// <summary>Text properties only (values like TransmittalSetups, a COM object, are left out).</summary>
  private static Dictionary<string, string> Properties(AcSmCustomPropertyBag? bag) =>
    ReadBag(bag).Where(kv => kv.Value.Editable).ToDictionary(kv => kv.Key, kv => kv.Value.Value!, StringComparer.OrdinalIgnoreCase);

  private static Dictionary<string, SheetProperty> ReadBag(AcSmCustomPropertyBag? bag)
  {
    var props = new Dictionary<string, SheetProperty>(StringComparer.OrdinalIgnoreCase);
    if (bag == null) return props;
    try
    {
      var e = bag.GetPropertyEnumerator();
      while (true)
      {
        e.Next(out var name, out var value);
        if (string.IsNullOrEmpty(name)) break;
        object? v = null;
        var flags = SheetPropertyFlags.None;
        try { v = value?.GetValue(); } catch { }
        try { if (value != null) flags = (SheetPropertyFlags)(int)value.GetFlags(); } catch { }
        // Text or a number is editable; anything else (a COM object) isn't
        var text = v switch
        {
          null => "",
          string s => s,
          IConvertible c when !System.Runtime.InteropServices.Marshal.IsComObject(v) => c.ToString(System.Globalization.CultureInfo.InvariantCulture),
          _ => null,
        };
        props[name] = new SheetProperty(text, flags);
      }
    }
    catch { /* an enumerator past its end throws on some versions */ }
    return props;
  }

  private static string? Resolve(AcSmAcDbLayoutReference r)
  {
    try { return r.ResolveFileName(); } catch { }
    try { return r.GetFileName(); } catch { return null; }
  }

  private static bool IsReadOnly(string file)
  {
    try { return File.Exists(file) && File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly); }
    catch { return false; }
  }

  /// <summary>Whether a cloud (Desktop Connector) set; null when the version can't tell.</summary>
  private static bool? CloudBased(AcSmDatabase db)
  {
#if ACSM_CLOUD
    try { return db is IAcSmDatabase_Internal3 i ? i.IsCloudBased() : null; }
    catch { return null; }
#else
    return null;
#endif
  }

  private static string LockName(AcSmDatabase db)
  {
    try
    {
      return db.GetLockStatus() switch
      {
        AcSmLockStatus.AcSmLockStatus_UnLocked => "unlocked",
        AcSmLockStatus.AcSmLockStatus_Locked_Local => "locked here",
        AcSmLockStatus.AcSmLockStatus_Locked_Remote => "locked by another user",
        AcSmLockStatus.AcSmLockStatus_Locked_ReadOnly => "read-only",
        AcSmLockStatus.AcSmLockStatus_Locked_NotConnected => "not connected",
        AcSmLockStatus.AcSmLockStatus_Locked_AccessDenied => "access denied",
        // Cloud states, 2027 and later (by value: older interops don't name them)
        (AcSmLockStatus)33 => "syncing remote changes",
        (AcSmLockStatus)65 => "opening from the cloud",
        var s => s.ToString(),
      };
    }
    catch { return "unknown"; }
  }

  private static string ReadOnlyHint(AcSmDatabase db) =>
    CloudBased(db) == true
      ? "It's a cloud-connected set that the Sheet Set Manager doesn't have open, so its local .dst is only a read-only cache. " +
        "Ask the user to open the set in the Sheet Set Manager, then preview and apply again."
      : "Check that the file isn't marked read-only and that no one else has it open.";

  private static (DateTime, long) Stamp(string file)
  {
    try { var f = new FileInfo(file); return (f.LastWriteTimeUtc, f.Length); }
    catch { return default; }
  }
}

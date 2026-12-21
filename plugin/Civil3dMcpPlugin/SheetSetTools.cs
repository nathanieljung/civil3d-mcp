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
/// <param name="FileWritten">When the .dst was last written (UTC): shows whether a renumber reached the disk.</param>
public sealed record SheetSetInfo(
  string Name, string File, string Description, bool ReadOnly, bool? CloudBased, string Lock, DateTime? FileWritten,
  IReadOnlyDictionary<string, string> Properties, IReadOnlyList<string> Subsets, IReadOnlyList<SheetInfo> Sheets);

/// <summary>What <see cref="SheetSetTools.ApplyRenumber"/> did.</summary>
/// <param name="Saved">The .dst file was rewritten (its time or size changed). False means the edits may only be in memory.</param>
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
  /// A sheet set's subsets and sheets. <paramref name="dstPath"/>: a .dst path, or null for the set
  /// this drawing belongs to (or the only set the Sheet Set Manager has open).
  /// </summary>
  public SheetSetInfo Read(string? dstPath = null)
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
        if (r != null) { layout = r.GetName(); drawing = Resolve(r); }
      }
      catch { /* a sheet with a broken layout reference still lists */ }
      sheets.Add(new SheetInfo(
        Id(sheet), subset, sheet.GetNumber() ?? "", sheet.GetTitle() ?? "", sheet.GetDesc() ?? "", sheet.GetDoNotPlot(),
        layout, drawing, Properties(sheet.GetCustomPropertyBag())));
    });
    var file = db.GetFileName();
    var written = Stamp(file).Item1;
    return new SheetSetInfo(set.GetName(), file, set.GetDesc() ?? "", IsReadOnly(file), CloudBased(db), LockName(db),
      written == default ? null : written, Properties(set.GetCustomPropertyBag()), subsets, sheets);
  }

  /// <summary>
  /// What <paramref name="rule"/> would change, without changing anything: every sheet in scope
  /// with old and new values, warnings, a Markdown <c>Table</c> to show the user, and the <c>Token</c>
  /// ApplyRenumber needs.
  /// </summary>
  public RenumberPlan PreviewRenumber(RenumberRule rule, string? dstPath = null)
  {
    using var open = Open(dstPath);
    var plan = SheetNumbering.Plan(Rows(open.Db), rule);
    var file = open.Db.GetFileName();
    var extra = new List<string>();
    if (IsReadOnly(file)) extra.Add("The sheet set file is read-only, so ApplyRenumber will refuse. " + ReadOnlyHint(open.Db));
    else if (CloudBased(open.Db) == true) extra.Add(CloudSaveWarning);
    // Warnings aren't part of the token, so adding them here doesn't change what ApplyRenumber checks
    return extra.Count == 0 ? plan : plan with { Warnings = plan.Warnings.Concat(extra).ToList() };
  }

  private const string CloudSaveWarning =
    "Cloud-connected set: the Sheet Set Manager writes the .dst some time after the change (Saved = false at first), " +
    "so keep Civil 3D open until SheetSets.Read() shows a newer FileWritten.";

  /// <summary>
  /// Renumbers the sheets as the preview with this <paramref name="token"/> showed, and saves the .dst.
  /// Refuses, changing nothing, when the sheet set changed since the preview, the .dst is read-only
  /// (e.g. a cloud set Desktop Connector hasn't given this machine yet), or someone else has it locked.
  /// </summary>
  public RenumberResult ApplyRenumber(RenumberRule rule, string token, string? dstPath = null)
  {
    using var open = Open(dstPath);
    var db = open.Db;
    var file = db.GetFileName();

    var plan = SheetNumbering.Plan(Rows(db), rule);
    if (!string.Equals(plan.Token, token?.Trim(), StringComparison.OrdinalIgnoreCase))
      throw new InvalidOperationException(
        "The sheet set or the rule changed since the preview (token mismatch). Nothing was changed. Run PreviewRenumber again and show the user the new table.");
    if (plan.Changed == 0) return new RenumberResult(0, false, file, new[] { "Nothing to change." });

    // A read-only .dst takes the edits in memory and drops them on save with no error, so stop here
    if (IsReadOnly(file))
      throw new InvalidOperationException(
        $"The sheet set file is read-only, so the Sheet Set Manager can't save it. Nothing was changed. {ReadOnlyHint(db)}");
    var status = db.GetLockStatus();
    if (status != AcSmLockStatus.AcSmLockStatus_UnLocked && status != AcSmLockStatus.AcSmLockStatus_Locked_Local)
    {
      string user = "", machine = "";
      try { db.GetLockOwnerInfo(out user, out machine); } catch { }
      throw new InvalidOperationException(
        $"The sheet set is locked ({LockName(db)}{(user.Length > 0 ? $" by {user} on {machine}" : "")}). Nothing was changed.");
    }

    var before = Stamp(file);
    var byId = plan.Sheets.Where(s => s.Changed).ToDictionary(s => s.Id);
    var notes = new List<string>();
    int changed = 0;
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

    // The save happens on unlock; give the file a moment, then check it was rewritten
    var saved = false;
    for (var i = 0; i < 20 && !(saved = Stamp(file) != before); i++) Thread.Sleep(100);
    if (!saved)
      notes.Add("NOT SAVED YET: the .dst file on disk hasn't changed, so the new numbers are only in the Sheet Set Manager's memory " +
                "until it is written. " +
                (CloudBased(db) == true
                  ? "On cloud-connected sets the Sheet Set Manager has written it later by itself (after minutes, or after the user " +
                    "opened a sheet or the set's properties); Desktop Connector uploads it after that. "
                  : "") +
                "Tell the user not to close Civil 3D until it's saved, and check with SheetSets.Read() that FileWritten is later than " +
                before.Item1.ToString("u") + ".");
    notes.Add("Sheet number and title fields in the drawings show the new values after the drawings are opened and their fields updated (UPDATEFIELD or REGEN).");
    return new RenumberResult(changed, saved, file, notes);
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
  private sealed class OpenDb : IDisposable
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

  private static List<SheetRow> Rows(AcSmDatabase db)
  {
    var rows = new List<SheetRow>();
    Walk(db.GetSheetSet(), "", null, (s, subset) => rows.Add(new SheetRow(Id(s), subset, s.GetNumber() ?? "", s.GetTitle() ?? "", s.GetDoNotPlot())));
    return rows;
  }

  private static string Id(IAcSmSheet sheet) => sheet.GetObjectId().GetHandle();

  private static Dictionary<string, string> Properties(AcSmCustomPropertyBag? bag)
  {
    var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    if (bag == null) return props;
    try
    {
      var e = bag.GetPropertyEnumerator();
      while (true)
      {
        e.Next(out var name, out var value);
        if (string.IsNullOrEmpty(name)) break;
        object? v = null;
        try { v = value?.GetValue(); } catch { }
        props[name] = v?.ToString() ?? "";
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
      ? "It's a cloud-connected set: the file becomes writable when Desktop Connector gives this machine the set (for example when no one else has it open)."
      : "Check that the file isn't marked read-only and that no one else has it open.";

  private static (DateTime, long) Stamp(string file)
  {
    try { var f = new FileInfo(file); return (f.LastWriteTimeUtc, f.Length); }
    catch { return default; }
  }
}

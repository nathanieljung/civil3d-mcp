---
name: watch_sheet_set
category: sheetsets
description: Experiment - record the Sheet Set Manager's events and save/sync state for a sheet set (lock, read-only, revision, sheet changes), to learn how cloud-connected sets sync edits between users
requires_write: false
parameters:
  - name: dstPath
    type: string
    required: false
    description: Path to the .dst; leave out for the set this drawing belongs to (or the only open set)
---

## Start (civil3d_query)

```csharp
return SheetSets.Watch(null);   // replaces any earlier watch; returns the starting state
```

## Read what happened since the last read (civil3d_query)

```csharp
var r = SheetSets.WatchEvents();      // WatchEvents(false) keeps them for the next read
return new { r.Unread, r.RecordedSinceStart,
    events = r.Events.Select(e => new { e.Time, e.Source, e.Event, e.Name, e.Detail }) };
```

## State only, any time (civil3d_query)

```csharp
return SheetSets.State(null);  // read-only, cloud, cloud file id, lock + owner, dirty, revision, fingerprint, file time/size
```

## Stop (civil3d_query)

```csharp
return SheetSets.StopWatching();   // returns the events not read yet
```

## Usage Notes
- An experiment for cloud-connected (Connected SSM) sets; it changes nothing. Start it, then ask the user to do one
  action at a time (renumber a sheet in the Sheet Set Manager, open the set's properties, open a sheet, or have a
  second user edit), and read the events after each, so every event can be tied to an action.
- Each event has `Source`: `db` (the set's own events), `mgr` (the Sheet Set Manager's), `state` (lock, fingerprint,
  read-only, dirty, revision or file time changed) and `diff` (sheet numbers, titles or subsets that changed since the
  last snapshot). No AcSm event names the edited sheet (local or remote edits only raise
  `ACSM_DATABASE_MODIFIED_BY_USER`), so `diff` is how to tell which sheets changed.
- The state is also polled every 3 s, because on cloud sets two steps raise no event and show only as
  `state changed, no event`. In order, for an edit in the Sheet Set Manager:
  1. The user opens the Rename and Renumber dialog: the lock goes to "locked here" and the **fingerprint changes**.
  2. The user closes the dialog: `ACSM_DATABASE_MODIFIED_BY_USER`, and `diff` lists the changed sheets.
  3. The save, seconds later (for example when the user clicks off the set): the lock goes back to unlocked; the
     fingerprint stays the same.
  A cloud refresh shows as `LOAD_BEGIN`/`LOAD_COMPLETE` with the lock "opening from the cloud" for about 2 s, with or
  without changes. On cloud sets revision, read-only, dirty and the file time/size never change.
- `WatchEvents()` returns a `WatchReport`: `Events` (the unread ones; each a `SheetSetEvent` with `Time`, `Source`,
  `Event`, `Type`, `Id`, `Name`, `Detail`: **PascalCase in scripts**, `e.Time` not `e.time`, which fails with
  CS1061; the lowercase names are only how the result prints as JSON), `Unread` (their count), `RecordedSinceStart` (every event since the watch started),
  `Watching` (null when no watch runs) and `Since`.
- The watch lasts for the Civil 3D session, and every event is also appended to `ssm-events.log` in the palette's work
  folder (`%LOCALAPPDATA%\Civil3dMcp\claude`). The log names sheets, so don't copy it into lessons.
- Summarize for the user: which events each action caused, whether the lock, revision or file time changed, and how
  long a remote change took to arrive.

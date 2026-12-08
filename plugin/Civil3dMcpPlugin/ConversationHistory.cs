using System.Text.Json;

namespace Civil3DMcpPlugin;

/// <summary>One palette conversation in the history menu.</summary>
internal sealed class HistoryEntry
{
  public string SessionId { get; set; } = "";
  public string Title { get; set; } = "";
  public string Drawing { get; set; } = "";
  public DateTime Started { get; set; }
  public DateTime LastUsed { get; set; }
  public int Turns { get; set; }
}

/// <summary>
/// The palette's own index of its conversations (palette-history.json). Claude Code keeps
/// the transcripts; this only remembers which sessions came from the palette, with a title
/// and drawing to recognize them by. Clearing it never touches Claude Code's files.
/// </summary>
internal static class ConversationHistory
{
  private const string SettingsFile = "palette-history.json";
  private const int MaxEntries = 100;

  private static readonly object Gate = new();
  private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
  private static List<HistoryEntry>? _entries;

  /// <summary>Most recently used first.</summary>
  public static IReadOnlyList<HistoryEntry> Recent(int count)
  {
    lock (Gate) return Entries.OrderByDescending(e => e.LastUsed).Take(count).Select(Copy).ToList();
  }

  public static bool IsEmpty { get { lock (Gate) return Entries.Count == 0; } }

  /// <summary>
  /// Record a turn of <paramref name="sessionId"/>. When a resumed session came back with a
  /// new id (<paramref name="previousId"/> differs), its entry moves to the new id.
  /// </summary>
  public static void RecordTurn(string sessionId, string? previousId, string title, string drawing)
  {
    lock (Gate)
    {
      var entries = Entries;
      var entry = entries.FirstOrDefault(e => e.SessionId == sessionId);
      if (entry == null && previousId != null && previousId != sessionId)
      {
        entry = entries.FirstOrDefault(e => e.SessionId == previousId);
        if (entry != null) entry.SessionId = sessionId;
      }

      var now = DateTime.Now;
      if (entry == null)
      {
        entry = new HistoryEntry { SessionId = sessionId, Title = title, Started = now };
        entries.Add(entry);
      }
      if (string.IsNullOrWhiteSpace(entry.Title)) entry.Title = title;
      if (!string.IsNullOrEmpty(drawing)) entry.Drawing = drawing;
      entry.LastUsed = now;
      entry.Turns++;

      if (entries.Count > MaxEntries)
      {
        foreach (var old in entries.OrderBy(e => e.LastUsed).Take(entries.Count - MaxEntries).ToList()) entries.Remove(old);
      }
      Save();
    }
  }

  public static void Clear()
  {
    lock (Gate) { Entries.Clear(); Save(); }
  }

  private static HistoryEntry Copy(HistoryEntry e) => new()
  {
    SessionId = e.SessionId, Title = e.Title, Drawing = e.Drawing, Started = e.Started, LastUsed = e.LastUsed, Turns = e.Turns,
  };

  private static string SettingsPath => Path.Combine(ClaudePaths.WorkDir, SettingsFile);

  private static List<HistoryEntry> Entries
  {
    get
    {
      if (_entries != null) return _entries;
      try
      {
        _entries = File.Exists(SettingsPath)
          ? JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(SettingsPath), Json)
          : null;
      }
      catch
      {
        // A damaged file just means starting with an empty history
      }
      _entries ??= new List<HistoryEntry>();
      _entries.RemoveAll(e => string.IsNullOrWhiteSpace(e.SessionId));
      return _entries;
    }
  }

  private static void Save()
  {
    try
    {
      File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Entries, Json));
    }
    catch
    {
      // Not fatal: the history still works for this Civil 3D session
    }
  }
}

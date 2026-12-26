using System.IO;
using System.Text.Json;

namespace Jester;

/// <summary>
/// Where the session lives on disk: one file per running window under
/// <c>%AppData%\Jester\sessions</c>, beside settings.json, so two windows never write
/// over each other. Each window holds a lock file for as long as it runs. On start a
/// window takes over every session whose lock is free (a window that was closed or
/// crashed), and deletes those files once its own session, which now holds their tabs,
/// is safely written. A tab whose unsaved text cannot be written is left out, and its last
/// stored version stays in a session file of its own until a newer one is stored or the
/// owner has answered for it.
/// </summary>
internal sealed class SessionStore : IDisposable
{
    private readonly string _directory;
    private readonly string _path;
    private readonly FileOps _files;
    private readonly string _id;
    private FileStream? _lock;
    private readonly object _writeGate = new();
    private readonly List<(string Path, FileStream Claim)> _adopted = new();
    private long _sequence;
    private long _written;
    private readonly Func<SessionSnapshot, string> _serialize;
    // The last stored version of each tab with unsaved text, and when it was written, by the key the window gives the tab.
    private readonly Dictionary<object, (SessionTab Tab, DateTime SavedUtc)> _stored = new();
    // The session files of their own that hold the last stored version of a tab left out, by its key.
    private readonly Dictionary<object, (string Path, FileStream Claim)> _kept = new();
    private readonly HashSet<object> _answered = new();

    public static string DefaultDirectory => System.IO.Path.Combine(AppPaths.DataDirectory, "sessions");

    public SessionStore(string directory) : this(directory, FileOps.Real)
    {
    }

    internal SessionStore(string directory, FileOps files, Func<SessionSnapshot, string>? serialize = null)
    {
        _directory = directory;
        _files = files;
        _serialize = serialize ?? (snapshot => JsonSerializer.Serialize(snapshot));
        HadSessions = HeldASession(directory);

        _id = Guid.NewGuid().ToString("N");
        _path = System.IO.Path.Combine(directory, _id + ".json");
        try
        {
            Directory.CreateDirectory(directory);
            _lock = TryLock(_id);
        }
        catch
        {
            // The folder is not there yet; Write makes it when the session is first written.
        }
    }

    /// <summary>Whether a session was ever stored here. Before that, the file list in
    /// settings.json is the only session there is.</summary>
    public bool HadSessions { get; }

    // A folder holding no session file is no session: the file list in settings.json is still the only one there is.
    private static bool HeldASession(string directory)
    {
        try { return Directory.EnumerateFiles(directory, "*.json").Any(); }
        catch { return false; }
    }

    /// <summary>This window's session file.</summary>
    public string Path => _path;

    /// <summary>
    /// Takes over the sessions of windows that are no longer running. Their files stay on
    /// disk until this window's session is written, so a crash in between loses nothing.
    /// A session that cannot be read is left where it is rather than deleted.
    /// </summary>
    public List<SessionSnapshot> ClaimOrphans()
    {
        var snapshots = new List<SessionSnapshot>();
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(_directory, "*.json").ToList(); }
        catch { return snapshots; }

        foreach (string file in files)
        {
            if (string.Equals(file, _path, StringComparison.OrdinalIgnoreCase))
                continue;

            var claim = TryLock(System.IO.Path.GetFileNameWithoutExtension(file));
            if (claim is null)
                continue; // That window is still running.

            try
            {
                var snapshot = JsonSerializer.Deserialize<SessionSnapshot>(File.ReadAllText(file));
                if (snapshot is not null)
                {
                    snapshots.Add(snapshot);
                    _adopted.Add((file, claim));
                    continue;
                }
            }
            catch
            {
                // Gone already, or unreadable: leave it alone.
            }
            claim.Dispose();
        }
        return snapshots;
    }

    /// <summary>A number for a snapshot taken now. A write only replaces the file with a
    /// later snapshot, whichever order the writes finish in.</summary>
    public long NextSequence() => Interlocked.Increment(ref _sequence);

    /// <summary>
    /// Writes the snapshot through a temp file that then replaces the session, so a crash
    /// mid-write leaves the previous session whole. Safe to call from any thread. Returns
    /// false when it could not be written.
    /// </summary>
    public bool Write(SessionSnapshot snapshot, long sequence) => Write(snapshot, sequence, null).Written;

    /// <summary>
    /// As <see cref="Write(SessionSnapshot, long)"/>, and tells which tabs were left out, by the
    /// <paramref name="keys"/> given for the tabs of the snapshot. Turning the session into JSON comes
    /// apart from writing it: when that throws, whatever it throws, or the file written cannot be read
    /// back, the largest unsaved text is left out and the rest written, again if needed. A disk that
    /// refuses leaves nothing out; the write fails. Without keys nothing is left out either, as
    /// the last stored version of a text left out could not be kept.
    /// </summary>
    public SessionWrite Write(SessionSnapshot snapshot, long sequence, IReadOnlyList<object?>? keys)
    {
        lock (_writeGate)
        {
            if (sequence <= _written)
                return SessionWrite.Done;

            // A carried tab whose own file holds it as it is stays out, so it is not turned into JSON again and again.
            var left = new HashSet<int>(Enumerable.Range(0, snapshot.Tabs.Count).Where(i =>
                keys?[i] is { } key && _kept.ContainsKey(key) && _stored.TryGetValue(key, out var last) && ReferenceEquals(last.Tab, snapshot.Tabs[i])));
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // The folder may have been missing at start, or gone since: make it and take the lock then.
                Directory.CreateDirectory(_directory);
                _lock ??= TryLock(_id);
                while (true)
                {
                    string? json = Text(Without(snapshot, left));
                    if (json is not null)
                    {
                        // The last stored version of a tab left out is on the disk before the session without it.
                        KeepLeftOut(keys, left, snapshot.SavedUtc);
                        _files.WriteText(temp, json);
                        if (ReadsBack(temp))
                            break;
                        File.Delete(temp);
                    }
                    if (keys is null || !LeaveOutLargest(snapshot.Tabs, left))
                        return SessionWrite.Failed;
                }
                _files.Move(temp, _path, overwrite: true);
                _written = sequence;
            }
            catch
            {
                try { File.Delete(temp); }
                catch { /* best-effort cleanup of the temp file */ }
                return SessionWrite.Failed;
            }

            TakeStored(snapshot.Tabs, keys, left, snapshot.SavedUtc);
            // The adopted tabs are in this session now. A file that cannot be deleted yet stays
            // claimed, so no other window takes its tabs as well, and is tried again next time.
            DeleteAdopted();
            return new SessionWrite(true, left.Order().Select(i => keys?[i]).OfType<object>().ToList());
        }
    }

    /// <summary>The stored version a tab came back with, written at <paramref name="savedUtc"/>, for the window to name
    /// by <paramref name="key"/> until it writes the tab itself.</summary>
    public void Stored(object key, SessionTab tab, DateTime savedUtc)
    {
        lock (_writeGate)
        {
            if (tab.Text is not null)
                _stored[key] = (tab, savedUtc);
        }
    }

    /// <summary>A tab's unsaved text moved to another tab, as a reload moves it: its stored version and its own file go with it.</summary>
    public void Moved(object from, object to)
    {
        lock (_writeGate)
        {
            if (_stored.Remove(from, out var stored))
                _stored[to] = stored;
            if (_kept.Remove(from, out var kept))
                _kept[to] = kept;
        }
    }

    /// <summary>The tabs the owner has answered for: their own session files go when the window closes.</summary>
    public void Answered(IEnumerable<object> keys)
    {
        lock (_writeGate)
            _answered.UnionWith(keys);
    }

    // Whatever turning the session into JSON throws, OutOfMemoryException included, counts as too large.
    private string? Text(SessionSnapshot snapshot)
    {
        try { return _serialize(snapshot); }
        catch { return null; }
    }

    // A file written that cannot be read back keeps nothing; a disk that refuses throws.
    private static bool ReadsBack(string path)
    {
        try { return JsonSerializer.Deserialize<SessionSnapshot>(File.ReadAllText(path)) is not null; }
        catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException)) { return false; }
    }

    // The largest unsaved text not yet left out; false when there is none.
    private static bool LeaveOutLargest(List<SessionTab> tabs, HashSet<int> left)
    {
        int largest = -1;
        for (int i = 0; i < tabs.Count; i++)
            if (!left.Contains(i) && tabs[i].Text is { } text && (largest < 0 || text.Length > tabs[largest].Text!.Length))
                largest = i;
        return largest >= 0 && left.Add(largest);
    }

    /// <summary>The snapshot without the tabs left out, which are not stored at all, so none is stored as a saved one;
    /// the active tab moves back past each one, as in a session read with tabs dropped.</summary>
    internal static SessionSnapshot Without(SessionSnapshot snapshot, IReadOnlySet<int> left)
    {
        if (left.Count == 0)
            return snapshot;
        var tabs = snapshot.Tabs.Where((_, i) => !left.Contains(i)).ToList();
        int active = snapshot.ActiveTab - left.Count(i => i < snapshot.ActiveTab);
        return new SessionSnapshot
        {
            SavedUtc = snapshot.SavedUtc,
            ActiveTab = Math.Clamp(active, 0, Math.Max(0, tabs.Count - 1)),
            Tabs = tabs,
        };
    }

    // Each tab left out with a stored version gets a session file of its own, under an id whose lock this window holds.
    private void KeepLeftOut(IReadOnlyList<object?>? keys, HashSet<int> left, DateTime sessionUtc)
    {
        foreach (int i in left)
        {
            if (keys?[i] is not { } key || _kept.ContainsKey(key) || !_stored.TryGetValue(key, out var last))
                continue;
            string id = Guid.NewGuid().ToString("N");
            var claim = TryLock(id) ?? throw new IOException("The lock of a kept tab could not be taken.");
            string path = System.IO.Path.Combine(_directory, id + ".json");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // Dated when that version was written, and older than the session written now, which keeps the active tab.
                var savedUtc = last.SavedUtc < sessionUtc ? last.SavedUtc : sessionUtc.AddTicks(-1);
                string json = _serialize(new SessionSnapshot { SavedUtc = savedUtc, Tabs = { last.Tab } });
                _files.WriteText(temp, json);
                if (!ReadsBack(temp))
                    throw new IOException("A kept tab cannot be read back.");
                _files.Move(temp, path, overwrite: false);
            }
            catch
            {
                try { File.Delete(temp); }
                catch { /* best-effort cleanup of the temp file */ }
                claim.Dispose();
                throw;
            }
            _kept[key] = (path, claim);
        }
    }

    // The tabs just written are stored in this version now; a file of their own that held an older one goes.
    private void TakeStored(List<SessionTab> tabs, IReadOnlyList<object?>? keys, HashSet<int> left, DateTime savedUtc)
    {
        if (keys is null)
            return;
        var present = new HashSet<object>();
        for (int i = 0; i < tabs.Count; i++)
        {
            if (keys[i] is not { } key)
                continue;
            present.Add(key);
            if (left.Contains(i))
                continue;
            if (tabs[i].Text is not null)
                _stored[key] = (tabs[i], savedUtc);
            else
                _stored.Remove(key);
            if (_kept.Remove(key, out var kept))
            {
                try { File.Delete(kept.Path); }
                catch { /* it holds an older version of a tab that is stored now */ }
                kept.Claim.Dispose();
            }
        }
        foreach (var gone in _stored.Keys.Where(k => !present.Contains(k)).ToList())
            _stored.Remove(gone);
    }

    public void Dispose()
    {
        lock (_writeGate)
        {
            if (_written > 0)
                DeleteAdopted();
            // A kept tab the owner answered for goes; one not answered for comes back in the next window that starts.
            foreach (var (key, (path, claim)) in _kept)
            {
                if (_answered.Contains(key))
                {
                    try { File.Delete(path); }
                    catch { /* left for the next window, which takes it over */ }
                }
                claim.Dispose();
            }
            _kept.Clear();
            foreach (var (_, claim) in _adopted)
                claim.Dispose();
            _adopted.Clear();
            _lock?.Dispose();
        }
    }

    private void DeleteAdopted() => _adopted.RemoveAll(adopted =>
    {
        try { File.Delete(adopted.Path); }
        catch { return false; }
        adopted.Claim.Dispose();
        return true;
    });

    // Held open with no sharing for as long as a window runs. Windows deletes it when the
    // handle closes, even when the process is killed.
    private FileStream? TryLock(string id)
    {
        try
        {
            return new FileStream(System.IO.Path.Combine(_directory, id + ".lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>The answer of a session write: whether it is on the disk, and the keys of the tabs left out of it.</summary>
internal sealed record SessionWrite(bool Written, IReadOnlyList<object> LeftOut)
{
    public static readonly SessionWrite Done = new(true, []);
    public static readonly SessionWrite Failed = new(false, []);
}

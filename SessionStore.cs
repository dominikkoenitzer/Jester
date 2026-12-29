using System.Globalization;
using System.IO;
using System.Text;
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
/// owner has answered for it. A file named order holds the count that puts the sessions of
/// all windows in the order they were written.
/// </summary>
internal sealed class SessionStore : IDisposable
{
    private readonly string _directory;
    private readonly string _path;
    private readonly FileOps _files;
    private readonly string _id;
    private FileStream? _lock;
    private readonly object _writeGate = new();
    // The ids taken over, each with its lock, its files still on the disk and the whole sessions among them.
    private readonly List<Adopted> _adopted = new();
    private long _sequence;
    private long _written;
    // The highest place among all writes this window knows of.
    private long _order;
    // A write numbered this or lower was captured before the answers at closing and is not run.
    private long _floor;
    private bool _disposed;
    // The keys whose text this window's session file holds, or null when that is not known.
    private HashSet<object>? _ownTexts = new();
    private readonly Func<SessionSnapshot, string> _serialize;
    // The last stored version of each tab with unsaved text, and the place of its write among all, by the key the window gives the tab.
    private readonly Dictionary<object, (SessionTab Tab, long Order)> _stored = new();
    // The session files of their own that hold the last stored version of a tab left out, by its key.
    private readonly Dictionary<object, (string Path, FileStream Claim)> _kept = new();
    private readonly HashSet<object> _answered = new();
    // The moves of unsaved text to another tab, in their order, each with a number taken at the move: a write captured before it has a lower one.
    private readonly List<(object From, object To, long Sequence)> _moves = new();
    // Ids a session read whole at the start named that this window did not take over: named on while a file of theirs is there.
    private readonly HashSet<string> _named = new(StringComparer.OrdinalIgnoreCase);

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
        OwnFiles.HideTimes(directory);
    }

    /// <summary>Whether a session was ever stored here. Before that, the file list in
    /// settings.json is the only session there is.</summary>
    public bool HadSessions { get; }

    /// <summary>The session files the start found and could not take over, each with where it is now.</summary>
    public List<UnreadSession> Unread { get; } = new();

    /// <summary>How many sessions the start found that windows still running hold.</summary>
    public int Running { get; private set; }

    // A folder holding no session file is no session: the file list in settings.json is still the only one there is.
    // A temp file left by a write that was cut off may be the only copy of one.
    private static bool HeldASession(string directory)
    {
        try { return SessionFiles(directory).Any(); }
        catch { return false; }
    }

    // The session files and the temp files of the writes that made them.
    private static IEnumerable<string> SessionFiles(string directory) =>
        Directory.EnumerateFiles(directory, "*.json").Concat(Directory.EnumerateFiles(directory, "*.json.*.tmp"));

    // The id a session file or one of its temp files belongs to: its name up to ".json".
    private static string IdOf(string file)
    {
        string name = System.IO.Path.GetFileName(file);
        int end = name.IndexOf(".json", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? name : name[..end];
    }

    /// <summary>This window's session file.</summary>
    public string Path => _path;

    /// <summary>
    /// Takes over the sessions of windows that are no longer running. Their files stay on
    /// disk until this window's session is written, so a crash in between loses nothing.
    /// Of a session and the temp files of writes that were cut off, the whole one with the higher
    /// write number is taken over, with the texts it left out from the others, and the files of
    /// the id go after this window's first good write; a file busy or of a newer form holds back the whole id. A session that cannot be read is never
    /// deleted: a damaged one is renamed to &lt;id&gt;.json.unreadable with its bytes as they are where it can be,
    /// one of a newer form or one that cannot be opened just now stays as it is. Each is in <see cref="Unread"/>.
    /// </summary>
    public List<SessionSnapshot> ClaimOrphans()
    {
        var snapshots = new List<SessionSnapshot>();
        List<string> files;
        try { files = SessionFiles(_directory).ToList(); }
        catch { return snapshots; }

        var won = new Dictionary<string, SessionSnapshot>(StringComparer.OrdinalIgnoreCase);
        var older = new Dictionary<string, List<SessionSnapshot>>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in files.GroupBy(IdOf, StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(group.Key, _id, StringComparison.OrdinalIgnoreCase))
                continue;
            var claim = TryLock(group.Key);
            if (claim is null)
            {
                Running++; // That window is still running.
                continue;
            }

            var whole = new List<(string File, SessionSnapshot Snapshot)>();
            var cut = new List<string>();
            bool leave = false;
            foreach (string file in group)
            {
                byte[] bytes;
                try { bytes = File.ReadAllBytes(file); }
                catch (Exception ex)
                {
                    // Gone already, or held by another program just now: left as it is.
                    if (ex is not (FileNotFoundException or DirectoryNotFoundException))
                    {
                        Unread.Add(new UnreadSession(file, UnreadKind.Busy));
                        leave = true;
                    }
                    continue;
                }
                SessionSnapshot? snapshot;
                int? format;
                try { snapshot = Read(bytes, out format); }
                catch (OutOfMemoryException)
                {
                    // Too large to read just now, which is no damage.
                    Unread.Add(new UnreadSession(file, UnreadKind.Busy));
                    leave = true;
                    continue;
                }
                if (format > SessionSnapshot.CurrentFormat)
                {
                    Unread.Add(new UnreadSession(file, UnreadKind.Newer));
                    leave = true;
                }
                else if (snapshot is not null)
                    whole.Add((file, snapshot));
                else
                    cut.Add(file);
            }
            // Which file of the id is the newest is not known then, so none of them is touched.
            if (leave)
            {
                claim.Dispose();
                continue;
            }

            // A damaged session, or a cut temp file with nothing whole beside it, may be the only copy: out of the way, and named once.
            foreach (string file in cut.Where(file => whole.Count == 0 || !file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                Unread.Add(new UnreadSession(KeepUnreadable(file), UnreadKind.Damaged));
                cut.Remove(file);
            }
            if (whole.Count == 0)
            {
                claim.Dispose();
                continue;
            }

            // The clock of the PC can be set back, so the time a file was written counts only when a file of the id has no write number.
            var winner = whole.All(w => w.Snapshot.Sequence > 0) ? whole.MaxBy(w => w.Snapshot.Sequence) : whole.MaxBy(w => (w.Snapshot.Order, w.Snapshot.SavedUtc));
            _order = Math.Max(_order, whole.Max(w => Place(w.Snapshot.Order)));
            won[group.Key] = winner.Snapshot;
            var others = whole.Where(w => w.File != winner.File).ToList();
            older[group.Key] = others.Select(o => o.Snapshot).ToList();
            // The newest file goes last, so that an older one that cannot be deleted is never all that is left.
            _adopted.Add(new Adopted(group.Key, claim, [.. cut, .. others.Select(o => o.File), winner.File], whole.Select(w => w.Snapshot).ToList()));
        }

        // An id a session read whole names may go: its tabs are not taken again, and its files go after this window's first write.
        var superseded = Superseded(won.Values, won);
        _named.UnionWith(superseded.Where(id => !won.ContainsKey(id)));
        foreach (var (id, winner) in won)
        {
            if (superseded.Contains(id))
                continue;
            snapshots.Add(winner);
            var taken = Taken(winner, older[id], won);
            if (taken.Count > 0)
            {
                // Older than the one that left them out, whatever the clock said.
                var savedUtc = older[id].Min(o => o.SavedUtc) is var oldest && oldest < winner.SavedUtc ? oldest
                    : winner.SavedUtc > DateTime.MinValue ? winner.SavedUtc.AddTicks(-1) : winner.SavedUtc;
                long order = Math.Max(0, Math.Min(older[id].Min(o => o.Order), winner.Order - 1));
                snapshots.Add(new SessionSnapshot { Format = SessionSnapshot.CurrentFormat, SavedUtc = savedUtc, Order = order, Tabs = taken });
            }
        }
        return snapshots;
    }

    /// <summary>The ids the given sessions, each read whole, name as ones whose files may go. A session that left a text out
    /// in a file of its own that was not read whole names none, as that text may lie only in a file it names.</summary>
    internal static HashSet<string> Superseded(IEnumerable<SessionSnapshot> sessions, IReadOnlyDictionary<string, SessionSnapshot> readWhole) =>
        sessions.Where(s => s.LeftOut is null || s.LeftOut.All(l => l.Own is null || readWhole.ContainsKey(l.Own)))
            .SelectMany(s => s.Superseded ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The texts the newest file of an id may have left out, taken from its older whole files, unless they lie whole in an
    /// own file it names. The path of a tab left out does not tell which text is meant, as a reload moves a text to another tab and
    /// a write captured before it may be stored after: a text closed since may come back once, so that none is lost.</summary>
    internal static List<SessionTab> Taken(SessionSnapshot winner, IEnumerable<SessionSnapshot> others, IReadOnlyDictionary<string, SessionSnapshot> won)
    {
        var taken = new List<SessionTab>();
        if (winner.LeftOut is { Count: 0 })
            return taken;
        var present = winner.Tabs.Select(t => t.Text).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var left in winner.LeftOut ?? [])
            if (left.Own is { } own && won.TryGetValue(own, out var kept))
                present.UnionWith(kept.Tabs.Select(t => t.Text).OfType<string>());
        foreach (var tab in others.SelectMany(o => o.Tabs))
            if (tab.Text is not null && present.Add(tab.Text))
                taken.Add(tab);
        return taken;
    }

    // A damaged file is renamed with its bytes as they are; where that fails it stays. Where it is now.
    private string KeepUnreadable(string file)
    {
        string kept = System.IO.Path.Combine(_directory, IdOf(file) + ".json.unreadable");
        if (File.Exists(kept))
            kept = file + ".unreadable";
        try
        {
            _files.Move(file, kept, overwrite: false);
            OwnFiles.HideTimes(kept);
            return kept;
        }
        catch
        {
            return file;
        }
    }

    /// <summary>A session read from its bytes, or null when it is damaged or of a form this Jester does not know.
    /// <paramref name="format"/> is its number, read before the rest; null when not even that can be read.</summary>
    internal static SessionSnapshot? Read(byte[] bytes, out int? format)
    {
        byte[] json = Utf8(bytes);
        format = FormatOf(json);
        if (format is not SessionSnapshot.CurrentFormat)
            return null;
        try
        {
            // A tab with neither a file nor a text is none Jester writes: a form it does not know.
            var snapshot = JsonSerializer.Deserialize<SessionSnapshot>(json);
            return snapshot is null || snapshot.Tabs.Any(t => t.Path is null && t.Text is null) ? null : snapshot;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    // The bytes as UTF-8 without a byte-order mark; one of UTF-16 or UTF-32, as a hand-edited file may have, is read as before.
    private static byte[] Utf8(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        reader.Peek();
        if (reader.CurrentEncoding is UTF8Encoding)
            return bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? bytes[3..] : bytes;
        return Encoding.UTF8.GetBytes(reader.ReadToEnd());
    }

    // The number of the form, from the properties before it only, so that a newer form is not taken for damage; 1 when there is
    // none. Any value but the number 1 is a form this Jester does not know.
    private static int? FormatOf(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                bool format = reader.ValueTextEquals("Format");
                if (!reader.Read())
                    return null;
                if (format)
                    return reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int number) && number == SessionSnapshot.CurrentFormat
                        ? number : int.MaxValue;
                reader.Skip();
            }
            return reader.TokenType == JsonTokenType.EndObject ? SessionSnapshot.CurrentFormat : null;
        }
        catch
        {
            return null;
        }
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
            // A write that waited past the answers at closing, or past the window, would bring an old text back.
            if (sequence <= _floor || _disposed)
                return SessionWrite.Failed;
            keys = Follow(keys, sequence);

            // A carried tab whose own file holds it as it is stays out, so it is not turned into JSON again and again.
            var left = new HashSet<int>(Enumerable.Range(0, snapshot.Tabs.Count).Where(i =>
                keys?[i] is { } key && _kept.ContainsKey(key) && _stored.TryGetValue(key, out var last) && ReferenceEquals(last.Tab, snapshot.Tabs[i])));
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // The folder may have been missing at start, or gone since: make it and take the lock then.
                Directory.CreateDirectory(_directory);
                _lock ??= TryLock(_id);
                long order = NextOrder();
                while (true)
                {
                    // The session names the own file of each tab it leaves out, so the id is known before the file is made.
                    var own = OwnIds(keys, left);
                    var leftOut = left.Order().Select(i => new LeftOutTab { Path = snapshot.Tabs[i].Path, Own = own.GetValueOrDefault(i) }).ToList();
                    string? json = Text(Without(snapshot, left, sequence, order, leftOut, Superseded(keys, left)));
                    if (json is not null)
                    {
                        // The last stored version of a tab left out is on the disk before the session without it.
                        KeepLeftOut(keys, left, own, order, sequence);
                        _files.WriteText(temp, json);
                        if (ReadsBack(temp))
                            break;
                        _files.Delete(temp);
                    }
                    if (keys is null || !LeaveOutLargest(snapshot.Tabs, left))
                        return SessionWrite.Failed;
                }
                _files.Move(temp, _path, overwrite: true);
                _written = sequence;
                _moves.RemoveAll(move => move.Sequence <= sequence);
            }
            catch
            {
                try { _files.Delete(temp); }
                catch { /* best-effort cleanup of the temp file */ }
                OwnFiles.HideTimes(_directory);
                return SessionWrite.Failed;
            }

            var texts = Enumerable.Range(0, snapshot.Tabs.Count).Where(i => !left.Contains(i) && snapshot.Tabs[i].Text is not null).ToList();
            _ownTexts = keys is null || texts.Any(i => keys[i] is null) ? null : texts.Select(i => keys[i]!).ToHashSet();
            TakeStored(snapshot.Tabs, keys, left, _order);
            // The files taken over and the own files this write named may go. A file that cannot be deleted yet stays
            // claimed, so no other window takes its tabs as well, and is tried again next time.
            DeleteAdopted();
            // Last, as every file made, moved or deleted in it moves the time of the folder.
            OwnFiles.HideTimes(_path, _directory);
            return new SessionWrite(true, left.Order().Select(i => keys?[i]).OfType<object>().ToList());
        }
    }

    // The next place among the writes of all windows, which share one count in a file of its own. Each write takes the file for a
    // moment; when it cannot be had, the window goes on from the highest place it knows. The count says how many, never when.
    private long NextOrder()
    {
        for (int tries = 0; tries < 7; tries++)
        {
            if (tries > 0)
                Thread.Sleep(10);
            try
            {
                using var file = new FileStream(System.IO.Path.Combine(_directory, "order"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None, bufferSize: 1);
                byte[] digits = new byte[OrderDigits];
                int read = file.ReadAtLeast(digits, digits.Length, throwOnEndOfStream: false);
                bool counted = long.TryParse(Encoding.ASCII.GetString(digits, 0, read), NumberStyles.None, CultureInfo.InvariantCulture, out long shared);
                long next = Math.Max(counted ? Place(shared) : 0, _order) + 1;
                // As many digits every time, so a write cut off leaves no shorter number behind.
                file.Position = 0;
                file.Write(Encoding.ASCII.GetBytes(next.ToString("D" + OrderDigits, CultureInfo.InvariantCulture)));
                OwnFiles.HideTimes(file.SafeFileHandle);
                _order = next;
                return next;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Another window has it just now, or the folder takes no new file.
            }
        }
        return ++_order;
    }

    private const int OrderDigits = 16;

    // A place no count reaches comes from a file edited by hand, and is none.
    private static long Place(long order) => order is > 0 and < 1_000_000_000_000_000 ? order : 0;

    /// <summary>The stored version a tab came back with, written at the place <paramref name="order"/> among all writes, for the
    /// window to name by <paramref name="key"/> until it writes the tab itself.</summary>
    public void Stored(object key, SessionTab tab, long order)
    {
        lock (_writeGate)
        {
            if (tab.Text is not null)
                _stored[key] = (tab, order);
        }
    }

    /// <summary>A tab's unsaved text moved to another tab, as a reload moves it: its stored version and its own file go with it.
    /// A write numbered below <paramref name="sequence"/> was captured before the move, so where it names the old tab it means the new one.</summary>
    public void Moved(object from, object to, long sequence)
    {
        lock (_writeGate)
        {
            if (_stored.Remove(from, out var stored))
                _stored[to] = stored;
            if (_kept.Remove(from, out var kept))
                _kept[to] = kept;
            if (_ownTexts?.Remove(from) == true)
                _ownTexts.Add(to);
            _moves.Add((from, to, sequence));
        }
    }

    // The keys of a write as the tabs are now: each follows, in their order, the moves made after the write was captured.
    private IReadOnlyList<object?>? Follow(IReadOnlyList<object?>? keys, long sequence)
    {
        if (keys is null || !_moves.Any(move => move.Sequence > sequence))
            return keys;
        return keys.Select(key =>
        {
            foreach (var move in _moves)
                if (move.Sequence > sequence && Equals(move.From, key))
                    key = move.To;
            return key;
        }).ToList();
    }

    /// <summary>The tabs the owner has answered for: their own session files go when the window closes.</summary>
    public void Answered(IEnumerable<object> keys)
    {
        lock (_writeGate)
            _answered.UnionWith(keys);
    }

    /// <summary>A tab changed after its answer, which no longer holds for it.</summary>
    public void Unanswered(object key)
    {
        lock (_writeGate)
            _answered.Remove(key);
    }

    /// <summary>
    /// The write after the answers at closing, numbered <paramref name="sequence"/>, failed. A session file, this window's or one
    /// taken over, that holds an older text of a tab answered for goes, unless it also holds a text nobody has answered for: then
    /// it stays whole, and a text turned down may come back once. No write captured before the answers runs after this.
    /// </summary>
    public void Abandon(long sequence)
    {
        lock (_writeGate)
        {
            _floor = Math.Max(_floor, sequence);
            if (_ownTexts is { Count: > 0 } own && own.All(_answered.Contains))
            {
                try
                {
                    _files.Delete(_path);
                    _ownTexts = new();
                }
                catch
                {
                    // It stays, and its texts may come back once.
                }
            }
            _adopted.RemoveAll(adopted =>
            {
                var texts = adopted.Snapshots.SelectMany(s => s.Tabs).Select(t => t.Text).OfType<string>().ToList();
                return texts.Count > 0 && texts.All(AnsweredFor) && Delete(adopted);
            });
        }
    }

    // A text taken over is answered for when the tabs whose stored version it is were all answered for, and there is one.
    private bool AnsweredFor(string text)
    {
        var holders = _stored.Where(s => string.Equals(s.Value.Tab.Text, text, StringComparison.Ordinal)).Select(s => s.Key).ToList();
        return holders.Count > 0 && holders.All(_answered.Contains);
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
        try { return Read(File.ReadAllBytes(path), out _) is not null; }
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

    /// <summary>The snapshot as written by write <paramref name="sequence"/>, at the place <paramref name="order"/> among the
    /// writes of all windows: without the tabs left out, which are not stored at all, so none is stored as a saved one, and naming them in <paramref name="leftOut"/>, with the ids of the files still on the
    /// disk that may go in <paramref name="superseded"/>; the active tab moves back past each one, as in a session read with tabs dropped.</summary>
    internal static SessionSnapshot Without(SessionSnapshot snapshot, IReadOnlySet<int> left, long sequence, long order, List<LeftOutTab> leftOut,
        List<string> superseded)
    {
        var tabs = snapshot.Tabs.Where((_, i) => !left.Contains(i)).Select(tab => tab.WithoutTime()).ToList();
        int active = snapshot.ActiveTab - left.Count(i => i < snapshot.ActiveTab);
        return new SessionSnapshot
        {
            Format = snapshot.Format,
            Order = order,
            Sequence = sequence,
            LeftOut = leftOut,
            Superseded = superseded,
            ActiveTab = Math.Clamp(active, 0, Math.Max(0, tabs.Count - 1)),
            Tabs = tabs,
        };
    }

    // The ids whose files may go: those taken over, whose texts this session holds; the own files of tabs answered for, and of tabs
    // this write stores again; and the ones named before that are still there. An answer that lapsed counts no more.
    private List<string> Superseded(IReadOnlyList<object?>? keys, HashSet<int> left)
    {
        _named.RemoveWhere(id => !HasFiles(id));
        var storedAgain = keys is null ? []
            : Enumerable.Range(0, keys.Count).Where(i => !left.Contains(i) && keys[i] is { } key && _kept.ContainsKey(key)).Select(i => IdOf(_kept[keys[i]!].Path));
        return [.. _adopted.Select(a => a.Id)
            .Concat(_kept.Where(k => _answered.Contains(k.Key)).Select(k => IdOf(k.Value.Path)))
            .Concat(storedAgain)
            .Concat(_named)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    // Whether a file of the id is on the disk; when that cannot be told, it is taken to be.
    private bool HasFiles(string id)
    {
        try { return Directory.EnumerateFiles(_directory, id + ".json*").Any(); }
        catch { return true; }
    }

    // The id of the own file of each tab left out with a stored version: the one it has, or a new one.
    private Dictionary<int, string> OwnIds(IReadOnlyList<object?>? keys, HashSet<int> left)
    {
        var own = new Dictionary<int, string>();
        foreach (int i in left)
        {
            if (keys?[i] is not { } key)
                continue;
            if (_kept.TryGetValue(key, out var kept))
                own[i] = IdOf(kept.Path);
            else if (_stored.ContainsKey(key))
                own[i] = Guid.NewGuid().ToString("N");
        }
        return own;
    }

    // Each tab left out with a stored version gets a session file of its own, under the id the session names, whose lock this window holds.
    private void KeepLeftOut(IReadOnlyList<object?>? keys, HashSet<int> left, Dictionary<int, string> own, long order, long sequence)
    {
        foreach (int i in left)
        {
            if (keys?[i] is not { } key || _kept.ContainsKey(key) || !_stored.TryGetValue(key, out var last) || !own.TryGetValue(i, out string? id))
                continue;
            var claim = TryLock(id) ?? throw new IOException("The lock of a kept tab could not be taken.");
            string path = System.IO.Path.Combine(_directory, id + ".json");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // At the place where that version was written, and before the session written now, which keeps the active tab.
                string json = _serialize(new SessionSnapshot
                {
                    Format = SessionSnapshot.CurrentFormat,
                    Order = Math.Min(last.Order, order - 1),
                    Sequence = sequence,
                    LeftOut = [],
                    Superseded = [],
                    Tabs = { last.Tab.WithoutTime() },
                });
                _files.WriteText(temp, json);
                if (!ReadsBack(temp))
                    throw new IOException("A kept tab cannot be read back.");
                _files.Move(temp, path, overwrite: false);
                OwnFiles.HideTimes(path);
            }
            catch
            {
                try { _files.Delete(temp); }
                catch { /* best-effort cleanup of the temp file */ }
                claim.Dispose();
                throw;
            }
            _kept[key] = (path, claim);
        }
    }

    // The tabs just written are stored in this version now; a file of their own that held an older one goes.
    private void TakeStored(List<SessionTab> tabs, IReadOnlyList<object?>? keys, HashSet<int> left, long order)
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
                _stored[key] = (tabs[i], order);
            else
                _stored.Remove(key);
            // It holds an older version of the tab than this write, which names it; one that cannot be deleted yet is named on until it goes.
            if (_kept.Remove(key, out var kept))
                _adopted.Add(new Adopted(IdOf(kept.Path), kept.Claim, [kept.Path], []));
        }
        foreach (var gone in _stored.Keys.Where(k => !present.Contains(k)).ToList())
            _stored.Remove(gone);
    }

    public void Dispose()
    {
        lock (_writeGate)
        {
            _disposed = true;
            if (_written > 0)
                DeleteAdopted();
            // A kept tab the owner answered for goes; one not answered for comes back in the next window that starts.
            foreach (var (key, (path, claim)) in _kept)
            {
                if (_answered.Contains(key))
                {
                    try { _files.Delete(path); }
                    catch { /* left for the next window, which takes it over */ }
                }
                claim.Dispose();
            }
            _kept.Clear();
            foreach (var adopted in _adopted)
                adopted.Claim.Dispose();
            _adopted.Clear();
            _lock?.Dispose();
            OwnFiles.HideTimes(_directory);
        }
    }

    private void DeleteAdopted() => _adopted.RemoveAll(Delete);

    // Deletes the files of an id taken over in their order, stopping at one that cannot be deleted yet; its lock goes once the last is gone.
    private bool Delete(Adopted adopted)
    {
        while (adopted.Files.Count > 0)
        {
            try { _files.Delete(adopted.Files[0]); }
            catch { return false; }
            adopted.Files.RemoveAt(0);
        }
        adopted.Claim.Dispose();
        return true;
    }

    // An id taken over: its lock, its files still on the disk, and the whole sessions among them.
    private sealed record Adopted(string Id, FileStream Claim, List<string> Files, List<SessionSnapshot> Snapshots);

    // Held open with no sharing for as long as a window runs. Windows deletes it when the
    // handle closes, even when the process is killed.
    private FileStream? TryLock(string id)
    {
        try
        {
            var held = new FileStream(System.IO.Path.Combine(_directory, id + ".lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
            OwnFiles.HideTimes(held.SafeFileHandle);
            return held;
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

/// <summary>A session file the start could not take over, by where it is now: damaged, and renamed where it could be; of a
/// newer form; or held by another program or too large just now.</summary>
internal sealed record UnreadSession(string Path, UnreadKind Kind);

internal enum UnreadKind
{
    Damaged,
    Newer,
    Busy,
}

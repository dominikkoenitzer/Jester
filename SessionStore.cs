using System.IO;
using System.Text.Json;

namespace Jester;

/// <summary>
/// Where the session lives on disk: one file per running window under
/// <c>%AppData%\Jester\sessions</c>, beside settings.json, so two windows never write
/// over each other. Each window holds a lock file for as long as it runs. On start a
/// window takes over every session whose lock is free (a window that was closed or
/// crashed), and deletes those files once its own session, which now holds their tabs,
/// is safely written.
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

    public static string DefaultDirectory => System.IO.Path.Combine(AppPaths.DataDirectory, "sessions");

    public SessionStore(string directory) : this(directory, FileOps.Real)
    {
    }

    internal SessionStore(string directory, FileOps files)
    {
        _directory = directory;
        _files = files;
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
    public bool Write(SessionSnapshot snapshot, long sequence)
    {
        lock (_writeGate)
        {
            if (sequence <= _written)
                return true;

            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // The folder may have been missing at start, or gone since: make it and take the lock then.
                Directory.CreateDirectory(_directory);
                _lock ??= TryLock(_id);
                _files.WriteText(temp, JsonSerializer.Serialize(snapshot));
                _files.Move(temp, _path, overwrite: true);
                _written = sequence;
            }
            catch
            {
                try { File.Delete(temp); }
                catch { /* best-effort cleanup of the temp file */ }
                return false;
            }

            // The adopted tabs are in this session now. A file that cannot be deleted yet stays
            // claimed, so no other window takes its tabs as well, and is tried again next time.
            DeleteAdopted();
            return true;
        }
    }

    public void Dispose()
    {
        lock (_writeGate)
        {
            if (_written > 0)
                DeleteAdopted();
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

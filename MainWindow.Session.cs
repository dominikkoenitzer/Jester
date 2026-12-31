using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Jester;

/// <summary>Keeping every tab, saved or not, across restarts and crashes.</summary>
public partial class MainWindow
{
    // Written this long after the last change, and never later than the longer wait
    // while typing goes on without a pause.
    private static readonly TimeSpan SessionSaveDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SessionSaveMaxWait = TimeSpan.FromSeconds(10);

    private readonly SessionStore _session = new(SessionStore.DefaultDirectory);
    private DispatcherTimer? _sessionTimer;
    private DateTime _sessionPendingSince;
    private bool _sessionClosed;
    // What the answers of the writes mean: the sentence in the status bar and whether the next try comes by itself.
    private readonly SessionWrites _writes = new();
    private DispatcherTimer? _sessionRetry;
    private string? _sessionSentence;
    // The place of the newest of the sessions taken over among all writes.
    private long _restoredOrder;

    /// <summary>Stops writing once the window is gone; the last write was on closing.</summary>
    private void CloseSession()
    {
        _sessionClosed = true;
        _sessionTimer?.Stop();
        _sessionRetry?.Stop();
        _session.Dispose();
    }

    // Stored tabs whose text could not be put in a tab at the start, kept as they were in every session this window writes.
    private readonly List<SessionTab> _carried = new();

    private SessionSnapshot CaptureSession(out List<object> keys)
    {
        // A file carried while its drive did not answer goes once it is open in the window.
        _unreached.RemoveAll(entry => _docs.Any(d => string.Equals(d.FilePath, entry.Path, StringComparison.OrdinalIgnoreCase)));
        return CaptureSession(_docs, Tabs.SelectedIndex, [.. _carried, .. _unreached], out keys, _answers.Declined);
    }

    // Saved files of the last session that were missing while their folder and drive did not answer, carried in every session.
    private readonly List<SessionTab> _unreached = new();
    // Those named at this start, the first one that missed them.
    private readonly List<string> _unreachedNamed = new();
    // The files the start could not open, each with why.
    private readonly List<(string Path, Exception Failure)> _startFailures = new();
    // The sentence about restored edits whose file changed on disk, shown with the other questions at the start.
    private string? _changedAtStart;

    // The answers given at closing or at the end of the Windows session; each holds until its tab is changed again.
    private readonly CloseAnswers _answers = new();

    /// <summary>The session of the given tabs, as it is written, after the <paramref name="carried"/> stored tabs.</summary>
    internal static SessionSnapshot CaptureSession(IReadOnlyList<DocumentTab> docs, int selectedIndex,
        IReadOnlyList<SessionTab>? carried = null) => CaptureSession(docs, selectedIndex, carried, out _);

    /// <summary>As the other, with a key for each stored tab: the window's tab, or the carried stored tab itself. A tab in
    /// <paramref name="declined"/>, answered No at closing, is kept without its unsaved text: as a saved file, unless the
    /// question was about a file gone from the disk, and an Untitled one not at all.</summary>
    internal static SessionSnapshot CaptureSession(IReadOnlyList<DocumentTab> docs, int selectedIndex,
        IReadOnlyList<SessionTab>? carried, out List<object> keys, IReadOnlyDictionary<DocumentTab, CloseAsk>? declined = null)
    {
        var tabs = docs.Select(d => declined is not null && declined.TryGetValue(d, out var ask)
            // Without the stamp its encoding is found afresh, as one chosen in the Format menu is an unsaved edit too.
            ? (d.FilePath is null || ask == CloseAsk.SaveAgain ? null
                : SessionState.Capture(d.FilePath, "", false, d.Editor.CaretOffset, d.Encoding, d.EncodingChosen ? d.Disk : null, d.EncodingChosen ? d.Hash : null))
            : SessionState.Capture(
                d.FilePath,
                // A saved file is kept as its path, so its text is not copied out at all. An
                // unsaved one is read once per write, never per keystroke.
                d.FilePath is not null && !d.IsDirty ? "" : d.Editor.Text,
                d.IsDirty,
                d.Editor.CaretOffset,
                d.Encoding,
                // While a yes to saving over another version waits for its save, the stamp from before it.
                d.PendingYes is { } yes ? yes.Before.Disk : d.Disk,
                d.Hash)).ToList();
        keys = [.. carried ?? [], .. docs.Where((_, i) => tabs[i] is not null)];
        return SessionState.Snapshot(tabs, selectedIndex, carried);
    }

    /// <summary>Before the last session is written: a clean tab whose file is gone becomes unsaved,
    /// so that the session keeps its text, and one unsaved only for that is saved again once it is back.</summary>
    internal static void RecheckBeforeSessionEnds(IEnumerable<DocumentTab> docs, FileOps? files = null) =>
        RecheckFiles(docs.Where(d => d.FilePath is not null && !d.ChangedOnDisk && (!d.IsDirty || d.FileGone)).ToList(), files);

    /// <summary>Writes the session now, on this thread. The answer tells whether it is written and which tabs were left out.</summary>
    private SessionWrite SaveSession()
    {
        _sessionTimer?.Stop();
        var snapshot = CaptureSession(out var keys);
        long sequence = _session.NextSequence();
        var write = _session.Write(snapshot, sequence, keys);
        TakeWrite(sequence, write);
        return write;
    }

    /// <summary>Writes the session soon: a moment after the last change, so typing is
    /// not slowed down, and off the UI thread.</summary>
    private void ScheduleSessionSave()
    {
        if (_sessionClosed)
            return;

        if (_sessionTimer is null)
        {
            _sessionTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = SessionSaveDelay };
            _sessionTimer.Tick += (_, _) => SaveSessionInBackground();
        }

        if (!_sessionTimer.IsEnabled)
            _sessionPendingSince = DateTime.UtcNow;
        else if (DateTime.UtcNow - _sessionPendingSince >= SessionSaveMaxWait)
            return; // Let the pending write happen rather than put it off again.

        _sessionTimer.Stop();
        _sessionTimer.Start();
    }

    private async void SaveSessionInBackground()
    {
        _sessionTimer?.Stop();
        _sessionRetry?.Stop();
        // The text is read here, on the UI thread; only the writing moves off it.
        var snapshot = CaptureSession(out var keys);
        long sequence = _session.NextSequence();
        var write = await Task.Run(() => _session.Write(snapshot, sequence, keys));
        TakeWrite(sequence, write);
    }

    /// <summary>Takes the answer of a write, which may come late and out of order: the sentence in the status bar, and after
    /// a failed write the next try by itself, also when nothing is typed. A write that left a text out counts as written.</summary>
    private void TakeWrite(long sequence, SessionWrite write)
    {
        if (_sessionClosed)
            return;
        _writes.Take(sequence, write);
        ShowSessionSentence(SessionSentence(_writes.Failing, NotKeptNames(_writes.LeftOut)));
        if (!_writes.Failing)
        {
            _sessionRetry?.Stop();
            return;
        }
        if (_sessionRetry is null)
        {
            _sessionRetry = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = SessionSaveMaxWait };
            _sessionRetry.Tick += (_, _) =>
            {
                _sessionRetry.Stop();
                if (!_sessionClosed)
                    SaveSessionInBackground();
            };
        }
        if (!_sessionRetry.IsEnabled)
            _sessionRetry.Start();
    }

    // The status bar shows the sentence while it stands, also when it is hidden, without changing that setting.
    private void ShowSessionSentence(string? sentence)
    {
        _sessionSentence = sentence;
        SessionInfo.Text = sentence ?? "";
        SessionInfo.Visibility = sentence is null ? Visibility.Collapsed : Visibility.Visible;
        StatusBarControl.Visibility = StatusBarMenuItem.IsChecked || sentence is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The names of the tabs left out whose text is not kept: a carried stored tab left out stays whole in a file of its own.</summary>
    internal static List<string> NotKeptNames(IEnumerable<object> leftOut) => leftOut.OfType<DocumentTab>().Select(tab => tab.Name).ToList();

    /// <summary>The one sentence the status bar shows while unsaved text is not kept for the next start, or null when it is.</summary>
    internal static string? SessionSentence(bool failing, IReadOnlyList<string> leftOut) =>
        failing ? "Unsaved tabs could not be kept for the next start, so Jester tries again."
        : leftOut.Count switch
        {
            0 => null,
            1 => $"{leftOut[0]} is too large to keep for the next start.",
            _ => $"{string.Join(", ", leftOut.Take(leftOut.Count - 1))} and {leftOut[^1]} are too large to keep for the next start.",
        };

    /// <summary>The tabs closing asks about: every tab when the session could not be written, else exactly those left out of it.</summary>
    internal static List<DocumentTab> CloseAsks(IEnumerable<DocumentTab> docs, SessionWrite write) =>
        write.Written ? docs.Where(d => write.LeftOut.Contains(d)).ToList() : docs.ToList();

    /// <summary>Asks about each tab the session does not keep, but for one whose No still holds. Once every one is answered and
    /// at least one question was asked, writes the session once more: a tab saved by a Yes is in it as a saved file, one answered
    /// No without its unsaved text. When that write fails, the session files that hold only texts answered for go. False at a
    /// Cancel, and then nothing is written or deleted because of the answers. <paramref name="again"/> is that second write.</summary>
    internal static bool ConfirmNotKept(SessionStore session, IReadOnlyList<DocumentTab> docs, int selectedIndex,
        IReadOnlyList<SessionTab>? carried, SessionWrite write, Func<DocumentTab, (CloseAnswer Answer, CloseAsk Ask)> ask,
        CloseAnswers answers, out (long Sequence, SessionWrite Write)? again)
    {
        again = null;
        var given = new List<(DocumentTab Tab, CloseAnswer Answer, CloseAsk Ask)>();
        foreach (var tab in CloseAsks(docs, write).Where(d => !answers.Declined.ContainsKey(d)))
        {
            var (answer, question) = ask(tab);
            if (answer == CloseAnswer.Cancel)
                return false;
            given.Add((tab, answer, question));
        }
        foreach (var (tab, answer, question) in given)
            answers.Take(tab, answer, question);
        session.Answered(given.Select(g => g.Tab));
        if (given.Any(g => g.Answer != CloseAnswer.Nothing))
        {
            // A failed write closes all the same: every tab it would have held was answered for, is in the first one, or stays in a file kept whole.
            var snapshot = CaptureSession(docs, selectedIndex, carried, out var keys, answers.Declined);
            long sequence = session.NextSequence();
            var second = session.Write(snapshot, sequence, keys);
            if (!second.Written)
                session.Abandon(sequence);
            again = (sequence, second);
        }
        return true;
    }

    /// <summary>Opens the tabs of every stored session that no running window owns, in
    /// their order, unsaved edits included; returns the tab to select.</summary>
    private int RestoreStoredTabs(List<SessionSnapshot> claimed)
    {
        var session = SessionState.Merge(claimed);
        _restoredOrder = session.Order;
        var opened = session.Tabs.Select(RestoreTab).ToList();

        var changed = ChangedUnderEdits(_docs);
        if (changed.Count > 0)
            _changedAtStart = "These files changed or were deleted on disk after your last unsaved edits to them:\n\n" +
                string.Join("\n", changed) +
                "\n\nYour edits are open, marked \"changed on disk\". Saving one asks first.";

        return SessionState.RestoredActive(opened, session.ActiveTab);
    }

    /// <summary>The files of the tabs marked changed on disk that hold edits; a text that still gives the bytes it was read from holds none.</summary>
    internal static List<string> ChangedUnderEdits(IEnumerable<DocumentTab> docs) =>
        docs.Where(d => d.ChangedOnDisk && !GivesHash(d.Editor.Text, d.Encoding, d.Hash)).Select(d => d.FilePath!).ToList();

    private bool RestoreTab(SessionTab stored)
    {
        if (!stored.IsDirty)
        {
            if (stored.Path is null)
                return false;
            var saved = OpenStartupFile(stored.Path, stored);
            if (saved is not null)
            {
                RestoreCaret(saved.View, stored.Caret);
                return true;
            }
            CarryIfUnreached(stored);
            return false;
        }

        var tab = CreateEmptyTab(select: false);
        if (!RestoreUnsaved(tab, stored, _carried, ref _isLoadingFile))
        {
            _docs.Remove(tab);
            _session.Stored(stored, stored, _restoredOrder);
            return false;
        }
        _session.Stored(tab, stored, _restoredOrder);
        RestoreCaret(tab.View, stored.Caret);
        return true;
    }

    /// <summary>Puts the unsaved text of a stored tab in the tab, with the stamp and hash its edits were made against.
    /// False when the text cannot be put in: the stored tab then goes on, unchanged, among the <paramref name="carried"/>.</summary>
    internal static bool RestoreUnsaved(DocumentTab tab, SessionTab stored, List<SessionTab> carried, ref bool loading)
    {
        if (Fill(tab, stored.Text!, stored.Path, SessionState.ToEncoding(stored.CodePage ?? 65001, stored.Bom), null, null, ref loading, out _) != Filled.Done)
        {
            // The taken-over session file goes after the first write, so the stored tab goes on in this window's own.
            carried.Add(stored);
            return false;
        }
        // The edits were made against this version of the file, not the one on disk now.
        tab.Disk = stored.Disk;
        tab.Hash = stored.Hash;
        tab.IsDirty = true;
        tab.ChangedOnDisk = stored.Path is not null && RestoredChanged(stored, tab);
        // A text that gives the bytes of the file as it is now holds no edits, as for a file that was gone and is back, so the tab is saved.
        if (stored.Path is not null && !tab.ChangedOnDisk && GivesHash(stored.Text!, tab.Encoding, tab.Hash))
            tab.IsDirty = false;
        return true;
    }

    // Whether the text, saved in the encoding, gives the bytes of the hash.
    private static bool GivesHash(string text, System.Text.Encoding encoding, byte[]? hash)
    {
        try { return hash is not null && HashOfText(text, encoding).AsSpan().SequenceEqual(hash); }
        catch { return false; }
    }

    /// <summary>Whether the files listed in settings.json open, as on a first start: no session was ever stored, or stored
    /// sessions were there and none could be read, while no other window runs with its own.</summary>
    internal static bool OpensSavedFiles(bool hadSessions, int read, int unread, int running) =>
        !hadSessions || (read == 0 && unread > 0 && running == 0);

    /// <summary>One sentence for each stored session that could not be taken over, with its folder, or null when there is none.</summary>
    internal static string? UnreadMessage(IReadOnlyList<UnreadSession> unread) => unread.Count == 0 ? null
        : string.Join("\n", unread.Select(file =>
        {
            string name = System.IO.Path.GetFileName(file.Path);
            string? folder = System.IO.Path.GetDirectoryName(file.Path);
            return file.Kind switch
            {
                UnreadKind.Damaged => $"A stored session could not be read, so it is kept as {name} in {folder}.",
                UnreadKind.Newer => $"A stored session, {name} in {folder}, is from a newer version of Jester, so its tabs are not opened.",
                _ => $"A stored session, {name} in {folder}, could not be opened just now, so it is left as it is.",
            };
        }));

    /// <summary>A saved file of the last session that could not be opened: carried on while it is missing and neither its folder nor
    /// its drive or share answers, and then named the first time only; else named and dropped.</summary>
    internal static (SessionTab? Carried, bool Named) NotOpened(SessionTab stored, bool missing, DiskLook look) =>
        missing && look == DiskLook.Unknown
            ? (new SessionTab { Path = stored.Path, Caret = stored.Caret, CodePage = stored.CodePage, Bom = stored.Bom, Disk = stored.Disk, Hash = stored.Hash, Unreached = true },
                !stored.Unreached)
            : (null, true);

    /// <summary>The one text the start shows once the window is up: each file it could not open, once also under two names, with
    /// the sentence <see cref="OpenFailure"/> has for it, the files carried while their drive does not answer, the sessions that
    /// could not be read and the texts carried. Null when all went well.</summary>
    internal static string? StartupMessage(IReadOnlyList<(string Path, Exception Failure)> failures, IReadOnlyList<string> unreached,
        IReadOnlyList<UnreadSession> unread, IReadOnlyList<SessionTab> carried)
    {
        // The files are looked up side by side once, so that one that does not answer is waited for once.
        var paths = failures.Select(f => f.Path).Concat(unreached).ToList();
        var ids = FileIdentity.Of(paths);
        var named = new List<int>();
        var lines = new List<string>();
        for (int i = 0; i < paths.Count; i++)
        {
            if (named.Any(n => FileIdentity.Same(paths[n], ids[n], paths[i], ids[i])))
                continue;
            named.Add(i);
            lines.Add(i < failures.Count ? OpenFailure(paths[i], failures[i].Failure)
                : $"{DisplayName(paths[i])} cannot be reached just now, so it is kept and opens again at a later start.");
        }
        if (UnreadMessage(unread) is { } sessions)
            lines.Add(sessions);
        if (CarriedMessage(carried) is { } texts)
            lines.Add(texts);
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>The one sentence that names the stored tabs whose text could not be opened, or null when there are none.</summary>
    internal static string? CarriedMessage(IReadOnlyList<SessionTab> carried)
    {
        var names = carried.Select(t => t.Path is null ? "Untitled" : DisplayName(t.Path)).ToList();
        return names.Count switch
        {
            0 => null,
            1 => $"{names[0]} could not be opened, so its text is kept for the next start.",
            _ => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]} could not be opened, so their text is kept for the next start.",
        };
    }

    /// <summary>Whether the file of restored unsaved edits changed on disk since they began. The session holds no time, so
    /// the hash of its bytes tells unless its length does, and the tab takes the new stamp.</summary>
    internal static bool RestoredChanged(SessionTab stored, DocumentTab tab)
    {
        var (look, now) = LookAt(stored.Path!, stored.Disk, null, tab.Encoding, stored.Hash);
        // Without a stamp and with no file to be seen, nothing tells what a save would go over.
        if (look != DiskLook.Same)
            return SessionState.ChangedOnDisk(stored, now) || stored.Disk is null;
        tab.Disk = now;
        // An older session told by the time and may have no hash. The next one holds no time, so the hash is taken now.
        tab.Hash ??= HashAt(stored.Path!, now);
        return false;
    }

    // The hash of the file while it still has the stamp, or null.
    private static byte[]? HashAt(string path, DiskStamp? stamp)
    {
        try
        {
            byte[] hash = HashOf(ReadAllBytes(path));
            return DiskStamp.Of(path) == stamp ? hash : null;
        }
        catch
        {
            return null;
        }
    }

    // A saved file of the last session that could not be opened is carried on while it is missing and its drive or share does not
    // answer; one that does not answer in time counts as not answering.
    private void CarryIfUnreached(SessionTab stored)
    {
        string path = stored.Path!;
        bool missing;
        try
        {
            string target = FileIdentity.Target(path);
            missing = !File.Exists(target) && !Directory.Exists(target);
        }
        catch
        {
            missing = false;
        }
        var look = missing ? WithinPatience<DiskLook>([() => MissingLook(path, FileOps.Real)])[0] ?? DiskLook.Unknown : DiskLook.Unknown;
        var (carried, named) = NotOpened(stored, missing, look);
        if (carried is null)
            return;
        _startFailures.RemoveAll(failure => string.Equals(failure.Path, path, StringComparison.OrdinalIgnoreCase));
        _unreached.Add(carried);
        if (named)
            _unreachedNamed.Add(path);
    }

    private static void RestoreCaret(EditorView view, int caret)
    {
        var editor = view.Editor;
        editor.CaretOffset = Math.Clamp(caret, 0, editor.Document.TextLength);
        if (editor.CaretOffset > 0)
            view.ScrollIntoView(editor.CaretOffset);
    }
}

/// <summary>What the answers of the session writes mean for the window. They come from other threads in any order: an older
/// write that fails after a newer one was written says nothing, and only a write at least as new as the last failed one ends
/// the failure, since an older one does not hold the newest text.</summary>
internal sealed class SessionWrites
{
    private long _failed;
    private long _written;
    private long _leftOutBy;

    /// <summary>The newest write failed: the sentence stands and the next try comes by itself.</summary>
    public bool Failing => _failed > _written;

    /// <summary>The keys of the tabs the newest written session left out.</summary>
    public IReadOnlyList<object> LeftOut { get; private set; } = [];

    public void Take(long sequence, SessionWrite write)
    {
        if (!write.Written)
        {
            if (sequence > _written)
                _failed = Math.Max(_failed, sequence);
            return;
        }
        _written = Math.Max(_written, sequence);
        if (sequence >= _leftOutBy)
        {
            _leftOutBy = sequence;
            LeftOut = write.LeftOut;
        }
    }
}

/// <summary>The answers given at closing or at the end of the Windows session. Each holds until its tab is changed again, so that
/// a window kept open after a No leaves that text out of the session and does not ask about it a second time.</summary>
internal sealed class CloseAnswers
{
    /// <summary>The tabs answered for, with a question or without one.</summary>
    public HashSet<DocumentTab> Answered { get; } = new();

    /// <summary>The tabs answered No, by the question they were asked.</summary>
    public Dictionary<DocumentTab, CloseAsk> Declined { get; } = new();

    private readonly Dictionary<DocumentTab, (PropertyChangedEventHandler Tab, EventHandler Text)> _watched = new();

    /// <summary>A tab was changed after its answer, which no longer holds for it.</summary>
    public event Action<DocumentTab>? Lapsed;

    /// <summary>Takes an answer. It holds until the tab's text changes in any way, a file read into it included, or the tab is
    /// saved, made unsaved, given another file or another encoding.</summary>
    public void Take(DocumentTab tab, CloseAnswer answer, CloseAsk ask)
    {
        if (Answered.Add(tab))
        {
            PropertyChangedEventHandler onTab = (_, _) => Changed(tab);
            EventHandler onText = (_, _) => Changed(tab);
            tab.PropertyChanged += onTab;
            tab.Editor.TextChanged += onText;
            _watched[tab] = (onTab, onText);
        }
        if (answer == CloseAnswer.No)
            Declined[tab] = ask;
    }

    /// <summary>The tab was changed: its answer no longer holds. True when it had one.</summary>
    public bool Changed(DocumentTab tab)
    {
        Declined.Remove(tab);
        if (!Answered.Remove(tab))
            return false;
        if (_watched.Remove(tab, out var watched))
        {
            tab.PropertyChanged -= watched.Tab;
            tab.Editor.TextChanged -= watched.Text;
        }
        Lapsed?.Invoke(tab);
        return true;
    }
}

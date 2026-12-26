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
    // When the newest of the sessions taken over was written.
    private DateTime _restoredUtc;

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

    private SessionSnapshot CaptureSession(out List<object> keys) => CaptureSession(_docs, Tabs.SelectedIndex, DateTime.UtcNow, _carried, out keys);

    /// <summary>The session of the given tabs, as it is written, after the <paramref name="carried"/> stored tabs.</summary>
    internal static SessionSnapshot CaptureSession(IReadOnlyList<DocumentTab> docs, int selectedIndex, DateTime savedUtc,
        IReadOnlyList<SessionTab>? carried = null) => CaptureSession(docs, selectedIndex, savedUtc, carried, out _);

    /// <summary>As the other, with a key for each stored tab: the window's tab, or the carried stored tab itself.</summary>
    internal static SessionSnapshot CaptureSession(IReadOnlyList<DocumentTab> docs, int selectedIndex, DateTime savedUtc,
        IReadOnlyList<SessionTab>? carried, out List<object> keys)
    {
        var tabs = docs.Select(d => SessionState.Capture(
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
        return SessionState.Snapshot(tabs, selectedIndex, savedUtc, carried);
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

    /// <summary>Opens the tabs of every stored session that no running window owns, in
    /// their order, unsaved edits included; returns the tab to select.</summary>
    private int RestoreStoredTabs()
    {
        var session = SessionState.Merge(_session.ClaimOrphans());
        _restoredUtc = session.SavedUtc;
        var opened = session.Tabs.Select(RestoreTab).ToList();

        var changed = _docs.Where(d => d.ChangedOnDisk).Select(d => d.FilePath!).ToList();
        if (changed.Count > 0)
            Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => MessageBox.Show(this,
                "These files changed or were deleted on disk after your last unsaved edits to them:\n\n" +
                string.Join("\n", changed) +
                "\n\nYour edits are open, marked \"changed on disk\". Saving one asks first.",
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning));
        if (CarriedMessage(_carried) is { } carried)
            Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => MessageBox.Show(this,
                carried, AppName, MessageBoxButton.OK, MessageBoxImage.Warning));

        return SessionState.RestoredActive(opened, session.ActiveTab);
    }

    private bool RestoreTab(SessionTab stored)
    {
        if (!stored.IsDirty)
        {
            var saved = stored.Path is null ? null
                : OpenStartupFile(stored.Path, SessionState.KeptEncoding(stored, DiskStamp.Of(stored.Path)));
            if (saved is not null)
                RestoreCaret(saved.View, stored.Caret);
            return saved is not null;
        }

        var tab = CreateEmptyTab(select: false);
        if (!RestoreUnsaved(tab, stored, _carried, ref _isLoadingFile))
        {
            _docs.Remove(tab);
            _session.Stored(stored, stored, _restoredUtc);
            return false;
        }
        _session.Stored(tab, stored, _restoredUtc);
        RestoreCaret(tab.View, stored.Caret);
        return true;
    }

    /// <summary>Puts the unsaved text of a stored tab in the tab, with the stamp and hash its edits were made against.
    /// False when the text cannot be put in: the stored tab then goes on, unchanged, among the <paramref name="carried"/>.</summary>
    internal static bool RestoreUnsaved(DocumentTab tab, SessionTab stored, List<SessionTab> carried, ref bool loading)
    {
        if (Fill(tab, stored.Text!, stored.Path, SessionState.ToEncoding(stored.CodePage, stored.Bom), null, null, ref loading, out _) != Filled.Done)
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
        return true;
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

    /// <summary>Whether the file of restored unsaved edits changed on disk since they began. When only its
    /// time changed, the hash of its bytes tells, and the tab takes the new stamp.</summary>
    internal static bool RestoredChanged(SessionTab stored, DocumentTab tab)
    {
        var (look, now) = LookAt(stored.Path!, stored.Disk, null, tab.Encoding, stored.Hash);
        // Without a stamp and with no file to be seen, nothing tells what a save would go over.
        if (look != DiskLook.Same)
            return SessionState.ChangedOnDisk(stored, now) || stored.Disk is null;
        tab.Disk = now;
        return false;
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

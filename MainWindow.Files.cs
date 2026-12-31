using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Jester;

/// <summary>Opening, saving, exporting and the recent-files list.</summary>
public partial class MainWindow
{
    // ---------------------------------------------------------------- File ops

    private void OpenViaDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open",
            Filter = "Text Documents (*.txt)|*.txt|All Files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true,
        };

        if (dialog.ShowDialog(this) == true)
            foreach (string file in dialog.FileNames)
                OpenFile(file);
    }

    /// <summary>Opens a file in a tab (focusing an existing tab if already open), reusing
    /// a lone blank document. Safe to call from the command line, the Open dialog, drag
    /// &amp; drop, recent files, and search results.</summary>
    public void OpenFile(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch { full = path; }

        var existing = TabsOnFile(_docs, full).FirstOrDefault();
        if (existing is not null)
        {
            Tabs.SelectedItem = existing;
            AddRecentFile(full);
            return;
        }

        string text;
        Encoding encoding;
        byte[] hash;
        var stamp = DiskStamp.Of(full);
        try
        {
            (text, encoding) = ReadFile(full, out hash);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, OpenFailure(full, ex),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (LooksBinary(text) && MessageBox.Show(this, $"{DisplayName(full)} does not look like a text file.\n\nOpen it anyway?",
                AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var target = OpenInto(_docs, reuseBlank: true, text, full, encoding, stamp, hash, () => CreateEmptyTab(select: false),
            ref _isLoadingFile, out var failure);
        if (target is null)
        {
            MessageBox.Show(this, OpenFailure(full, failure!),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool alreadyActive = ReferenceEquals(target, Active);
        AfterFill(target);
        Tabs.SelectedItem = target;
        // Selecting the tab that is already selected raises no SelectionChanged, which would refresh these.
        if (alreadyActive)
        {
            RefreshStatus();
            UpdateTitle();
            SyncFormatMenus();
        }
        AddRecentFile(full);
    }

    private static bool IsPristineEmpty(DocumentTab tab) =>
        tab.FilePath is null && !tab.IsDirty && tab.Editor.Document.TextLength == 0;

    private bool Save(DocumentTab tab) => tab.FilePath is null ? SaveAs(tab) : WriteToFile(tab, tab.FilePath);

    private bool SaveAs(DocumentTab tab)
    {
        var dialog = SaveAsDialog(tab);
        return dialog.ShowDialog(this) == true && WriteToFile(tab, dialog.FileName);
    }

    internal static SaveFileDialog SaveAsDialog(DocumentTab tab) => new()
    {
        Title = "Save As",
        Filter = "Text Documents (*.txt)|*.txt|All Files (*.*)|*.*",
        FileName = tab.FilePath is null ? tab.UntitledName + ".txt" : Path.GetFileName(tab.FilePath),
        // Empty for a new tab, which leaves the dialog in the folder it last used.
        InitialDirectory = tab.FilePath is null ? "" : Path.GetDirectoryName(tab.FilePath) ?? "",
        DefaultExt = ".txt",
        AddExtension = true,
    };

    private void SaveAll()
    {
        // A tab that is not saved does not stop the others; those left unsaved are named once at the end.
        var left = SaveAllIn(_docs, Active, Save, tab => Tabs.SelectedItem = tab);
        if (UnsavedMessage(left.Select(tab => tab.Name).ToList()) is { } message)
            MessageBox.Show(this, message, AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>Saves every unsaved tab once, going on past one that is not saved, and returns those left
    /// unsaved. A tab whose text a reload moved into a new tab is that new tab.</summary>
    internal static List<DocumentTab> SaveEach(IList<DocumentTab> docs, Func<DocumentTab, bool> save)
    {
        var left = new List<DocumentTab>();
        foreach (var tab in docs.ToList())
        {
            if (!tab.IsDirty || !docs.Contains(tab))
                continue;
            var before = docs.ToList();
            if (save(tab))
                continue;
            IEnumerable<DocumentTab> stayed = tab.IsDirty ? [tab] : docs.Except(before).Where(d => d.IsDirty);
            left.AddRange(stayed);
        }
        return left;
    }

    /// <summary>Saves every unsaved tab as <see cref="SaveEach"/> does, then brings the tab that was in front back to the front
    /// while it is still open, as a question about a tab in the background brings that tab to the front.</summary>
    internal static List<DocumentTab> SaveAllIn(IList<DocumentTab> docs, DocumentTab? front, Func<DocumentTab, bool> save, Action<DocumentTab> select)
    {
        try
        {
            return SaveEach(docs, save);
        }
        finally
        {
            if (front is not null && docs.Contains(front))
                select(front);
        }
    }

    /// <summary>The one sentence that names the tabs Save All left unsaved, or null when it saved them all.</summary>
    internal static string? UnsavedMessage(IReadOnlyList<string> names) => names.Count switch
    {
        0 => null,
        1 => $"{names[0]} is not saved.",
        _ => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]} are not saved.",
    };

    private bool WriteToFile(DocumentTab tab, string path, bool recreate = false)
    {
        var outer = tab.PendingYes;
        SaveYes? yes = null;
        bool saved = WriteToFile(tab, path, recreate, ref yes);
        if (yes is not null)
        {
            // A yes to saving over another version counts only once the save happened.
            if (!saved)
                yes.Undo(tab);
            tab.PendingYes = outer;
            UpdateTitle();
            ScheduleSessionSave();
        }
        return saved;
    }

    private bool WriteToFile(DocumentTab tab, string path, bool recreate, ref SaveYes? yes)
    {
        try
        {
            List<DocumentTab> others;
            bool replaceUnmappable = false, splitNames = false;
            while (true)
            {
                try
                {
                    others = WriteTab(_docs, tab, path, FileOps.Real, replaceUnmappable, recreate: recreate, splitNames: splitNames);
                    break;
                }
                catch (FileHasOtherNamesException)
                {
                    if (MessageBox.Show(this, $"{DisplayName(path)} also has another name, which keeps the old text.\n\nSave it anyway?",
                            AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                        return false;
                    splitNames = true;
                }
                catch (EncoderFallbackException)
                {
                    if (MessageBox.Show(this,
                            $"Some characters in {tab.Name} do not exist in {DescribeEncoding(tab.Encoding)}, so saving replaces them.\n\nSave it anyway?",
                            AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                        return false;
                    replaceUnmappable = true;
                }
                catch (FileChangedOnDiskException changed)
                {
                    if (!ConfirmOverwrite(tab, path, changed.Deleted))
                        return false;
                    var before = DiskMarks.Of(tab);
                    recreate |= TakeOverwriteYes(tab, changed);
                    yes = SaveYes.Noted(tab, before, yes ?? tab.PendingYes, over: !changed.Deleted);
                    tab.PendingYes = yes;
                }
            }

            foreach (var other in others)
                CloseTab(other);
            AddRecentFile(path);
            if (ReferenceEquals(tab, Active))
                UpdateTitle();
            return true;
        }
        catch (Exception ex)
        {
            // The file is gone and only a temp file holds the text, so the tab must not close without asking.
            if (ex is TextLeftInTempException or FolderNotMadeException)
            {
                tab.IsDirty = true;
                UpdateTitle();
            }
            // The folder of a deleted file could not be made again, or a link cannot be followed for sure: the text stays in the
            // tab, and another place is offered.
            if (ex is FolderNotMadeException or LinkUnresolvedException)
            {
                return MessageBox.Show(this, SaveFailure(path, ex) + "\n\nSave it in another place?",
                    AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes && SaveAs(tab);
            }
            MessageBox.Show(this, SaveFailure(path, ex),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>Writes the tab's text to the path and makes it the one tab on that file, as
    /// <see cref="OpenFile"/> expects. Another tab on the file is returned to be closed, or,
    /// when it has unsaved edits, keeps them as an untitled tab. <paramref name="recreate"/> is the
    /// owner's yes to saving a deleted file again, which still asks when the file is back meanwhile and
    /// makes its folder anew when that is gone too. <paramref name="splitNames"/> is the yes to saving a file that has another name.</summary>
    internal static List<DocumentTab> WriteTab(IEnumerable<DocumentTab> docs, DocumentTab tab, string path, FileOps files,
        bool replaceUnmappable = false, bool overwriteChanged = false, bool recreate = false, bool splitNames = false)
    {
        // Another program changed or deleted the tab's file since the tab read or saved it, or the tab is marked so: the caller asks first.
        // A drive or share that does not answer is no sign of a deleted file; the save then fails with its own message.
        if (!overwriteChanged && (tab.Disk is not null || tab.ChangedOnDisk) && TabsOnFile([tab], path).Count > 0)
        {
            var now = DiskStamp.Of(path);
            // Only the time changed, as sync programs and network drives do: the tab takes the new stamp.
            if (!tab.ChangedOnDisk && now != tab.Disk && LookAt(path, tab.Disk, UneditedText(tab), tab.Encoding, tab.Hash, files).Look == DiskLook.Same)
                tab.Disk = now;
            // The file is back as the tab read or saved it, after another version was seen: the mark goes and nothing is asked.
            else if (MarkCanGo(tab) && now is not null && LookAt(path, tab.Disk, UneditedText(tab), tab.Encoding, tab.Hash, files).Look == DiskLook.Same)
                TakeQuietly(tab, DiskLook.Same, now);
            if ((tab.ChangedOnDisk || now != tab.Disk) && (now is not null || (!recreate && MissingLook(path, files) == DiskLook.Gone)))
                throw new FileChangedOnDiskException(now);
        }
        // Writing in place would keep both names, but a write that breaks off would cut the only file; the save replaces it, so the other name keeps the old text.
        if (!splitNames && files.Names(path) > 1)
            throw new FileHasOtherNamesException();

        string text = tab.Editor.Text;
        // Only a yes to saving a deleted file again makes its folder; a save that then stops leaves none behind.
        var made = recreate ? MakeFolders(path, files) : [];
        try
        {
            SafeWrite(path, text, tab.Encoding, files, replaceUnmappable);
        }
        catch
        {
            RemoveFolders(made);
            throw;
        }
        tab.FilePath = path;
        // A file that cannot be looked at just now gets a stamp without a time, so the next look compares its length and content.
        tab.Disk = DiskStamp.Of(path)
            ?? new DiskStamp(0, tab.Encoding.GetPreamble().Length + (replaceUnmappable ? tab.Encoding : Strict(tab.Encoding)).GetByteCount(text));
        tab.Hash = HashOfText(text, tab.Encoding, replaceUnmappable);
        tab.ChangedOnDisk = false;
        tab.FileGone = false;
        tab.IsDirty = false;

        var others = TabsOnFile(docs.Where(d => !ReferenceEquals(d, tab)), path);
        foreach (var other in others.Where(d => d.IsDirty))
        {
            other.FilePath = null;
            other.Disk = null;
            other.Hash = null;
            other.ChangedOnDisk = false;
            other.FileGone = false;
        }
        return others.Where(d => !d.IsDirty).ToList();
    }

    /// <summary>A yes to saving over a file another program changed or deleted is for the version seen,
    /// so a change made after it, while another question is open, still asks. True when the save
    /// makes the deleted file anew.</summary>
    internal static bool TakeOverwriteYes(DocumentTab tab, FileChangedOnDiskException changed)
    {
        if (changed.Deleted)
            return true;
        tab.Disk = changed.Now;
        tab.ChangedOnDisk = false;
        tab.FileGone = false;
        return false;
    }

    /// <summary>Asks before a save goes over a file another program changed or deleted. A reload
    /// keeps the tab's unsaved text in a new tab, so neither version is lost.</summary>
    private bool ConfirmOverwrite(DocumentTab tab, string path, bool deleted)
    {
        _askingAboutDisk = true;
        try
        {
            Tabs.SelectedItem = tab;
            bool save;
            if (deleted)
            {
                save = MessageBox.Show(this, $"{tab.Name} is no longer in {FolderOf(path)}.\n\nSave it there again?",
                    AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
            }
            else
            {
                var answer = MessageBox.Show(this,
                    $"{tab.Name} was changed by another program.\n\nSave your text over it? No reloads it" +
                    (tab.IsDirty ? " and moves your unsaved text to a new tab." : "."),
                    AppName, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
                if (answer == MessageBoxResult.No && Reload(tab))
                    return false;
                save = answer == MessageBoxResult.Yes;
            }
            // Not saved and not reloaded: the tab says so and counts as unsaved, as its text is no longer what is on disk.
            if (!save)
            {
                tab.ChangedOnDisk = true;
                tab.OtherVersionSeen = true;
                tab.IsDirty = true;
                UpdateTitle();
            }
            return save;
        }
        finally
        {
            _askingAboutDisk = false;
        }
    }

    // Set while a question about a file on disk is open, so the focus coming back does not ask again.
    private bool _askingAboutDisk;

    /// <summary>When the window gets the focus, asks about each file another program changed since
    /// its tab read it: reload it, or keep the tab's text and mark the tab. A clean tab whose file
    /// is gone is only marked unsaved.</summary>
    private async void CheckFilesOnDisk()
    {
        // Also run for a dialog of Jester's own that just closed, so only when the window itself is up and active.
        if (!_startAsked || _askingAboutDisk || _lookingAtDisk || _sessionClosed || !IsActive)
            return;

        // A marked tab is only looked at for its file being back as the tab read or saved it; it is not asked about again.
        var tabs = _docs.Where(d => d.FilePath is not null && d.Disk is not null && (!d.ChangedOnDisk || MarkCanGo(d))).ToList();
        if (tabs.Count == 0)
            return;

        _lookingAtDisk = true;
        try
        {
            // A file still being looked up is asked about next time.
            var stamps = WithinPatience(tabs.Select(StampFor).ToList());
            var seen = new List<(DocumentTab Tab, DiskLook Look, DiskStamp? Now, TabState Before)>();
            var compare = new List<(int Seen, Func<DiskLook> Look)>();
            for (int i = 0; i < tabs.Count; i++)
            {
                if (stamps[i] is not { } stamp)
                    continue;
                if (stamp.Look == DiskLook.Compare)
                    compare.Add((seen.Count, ContentFor(tabs[i])));
                seen.Add((tabs[i], stamp.Look, stamp.Now, TabState.Of(tabs[i])));
            }
            if (compare.Count > 0)
            {
                // A big file or a slow share is compared off this thread. Then no answer is used for a tab that changed
                // meanwhile, nor while another question is open: those are looked at next time.
                var looks = await Task.Run(() => compare.Select(c => c.Look()).ToList());
                if (_askingAboutDisk || !IsActive)
                    return;
                foreach (var ((index, _), look) in compare.Zip(looks))
                    seen[index] = seen[index] with { Look = look };
                seen.RemoveAll(s => !_docs.Contains(s.Tab) || TabState.Of(s.Tab) != s.Before);
            }
            if (!_sessionClosed)
                AskAboutDisk(seen.Select(s => (s.Tab, s.Look, s.Now)).ToList());
        }
        finally
        {
            _lookingAtDisk = false;
        }
    }

    // Set while the files are looked at after the focus came back, so another focus does not start a second look.
    private bool _lookingAtDisk;

    /// <summary>Takes in what needs no question, then asks about each file another program changed:
    /// reload it, or keep the tab's text and mark the tab.</summary>
    private void AskAboutDisk(List<(DocumentTab Tab, DiskLook Look, DiskStamp? Now)> seen)
    {
        foreach (var (tab, look, now) in seen)
            TakeQuietly(tab, look, now);
        UpdateTitle();

        _askingAboutDisk = true;
        try
        {
            // Each file is looked at again just before its question, as the answers before it can take long; the list is lazy on purpose.
            var asked = seen.Where(s => s.Look == DiskLook.Changed && !s.Tab.ChangedOnDisk && _docs.Contains(s.Tab) && StillChanged(s.Tab)).Select(s => s.Tab);
            AskInFront(_docs, asked, Active, tab => Tabs.SelectedItem = tab, tab =>
            {
                string question = $"{tab.Name} was changed by another program.\n\nReload it?" +
                    (tab.IsDirty ? " Your unsaved text moves to a new tab." : "");
                if (MessageBox.Show(this, question, AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes
                    || !Reload(tab))
                {
                    // The text in the tab is now not what is on disk, so it is kept as unsaved.
                    tab.ChangedOnDisk = true;
                    tab.OtherVersionSeen = true;
                    tab.FileGone = false;
                    tab.IsDirty = true;
                    UpdateTitle();
                }
            });
            // A file taken in quietly by its second look can be that of the tab in front.
            UpdateTitle();
        }
        finally
        {
            _askingAboutDisk = false;
        }
    }

    /// <summary>Looks at the tab's file again, as a question about it can come long after the first look, by its stamp and the
    /// hash of the bytes last read or saved, so the tab's text is not copied: true when it is still changed or the look takes
    /// longer than the patience. A file back as it was, or gone meanwhile, is taken in quietly; one on a drive or share that
    /// does not answer is left for the next look.</summary>
    internal static bool StillChanged(DocumentTab tab, FileOps? files = null)
    {
        string path = tab.FilePath!;
        var (read, encoding, hash) = (tab.Disk, tab.Encoding, tab.Hash);
        var (look, now) = WithinPatience([() => LookAt(path, read, null, encoding, hash, files)])[0] ?? (DiskLook.Changed, (DiskStamp?)null);
        return !TakeQuietly(tab, look, now);
    }

    /// <summary>Asks about each of the tabs that is still open, with that tab in front, then brings the tab that was in front
    /// before back to the front while it is still open, so that typing goes on in the file it went into before.</summary>
    internal static void AskInFront<T>(IList<T> docs, IEnumerable<T> tabs, T? front, Action<T> select, Action<T> ask) where T : class
    {
        try
        {
            foreach (var tab in tabs)
            {
                if (!docs.Contains(tab))
                    continue;
                select(tab);
                ask(tab);
            }
        }
        finally
        {
            if (front is not null && docs.Contains(front))
                select(front);
        }
    }

    // A drive or share that does not answer is not waited for longer than this.
    private static readonly TimeSpan DiskPatience = TimeSpan.FromMilliseconds(500);

    /// <summary>The tab's file now against the stamp the tab read or saved it with, then, when only the
    /// time changed, against its content: <paramref name="text"/> for a tab without edits of its own,
    /// <paramref name="hash"/> for one with edits.</summary>
    internal static (DiskLook Look, DiskStamp? Now) LookAt(string path, DiskStamp? read, string? text, Encoding encoding, byte[]? hash,
        FileOps? files = null)
    {
        var (look, now) = StampLook(path, read, files);
        return (look == DiskLook.Compare ? ContentLook(path, text, encoding, hash) : look, now);
    }

    /// <summary>The tab's file against the stamp alone. Gone means that the file is not there while its folder,
    /// or the drive or share it was on, is; another length is a change without reading; the time alone changed: compare.</summary>
    internal static (DiskLook Look, DiskStamp? Now) StampLook(string path, DiskStamp? read, FileOps? files = null)
    {
        var now = DiskStamp.Of(path);
        if (now is null)
            return (MissingLook(path, files ?? FileOps.Real), null);
        if (read is null)
            return (DiskLook.Unknown, now);
        if (now == read)
            return (DiskLook.Same, now);
        return (now.Length == read.Length ? DiskLook.Compare : DiskLook.Changed, now);
    }

    /// <summary>Whether the file holds the same content: for a tab without edits, the bytes its text gives in
    /// its encoding, mark included; for one with edits, the hash of the bytes last read or saved, which also
    /// serves a text that does not give its bytes back. A file that cannot be read, or no hash, counts as changed.</summary>
    internal static DiskLook ContentLook(string path, string? text, Encoding encoding, byte[]? hash)
    {
        byte[] bytes;
        try { bytes = ReadAllBytes(path); }
        catch { return DiskLook.Changed; }
        return GivesBytes(text, encoding, bytes) || (hash is not null && HashOf(bytes).AsSpan().SequenceEqual(hash))
            ? DiskLook.Same
            : DiskLook.Changed;
    }

    // A text with characters the encoding lacks, as after a save that replaced them, gives no bytes to compare.
    private static bool GivesBytes(string? text, Encoding encoding, byte[] bytes)
    {
        if (text is null)
            return false;
        try { return bytes.AsSpan().SequenceEqual(Encoded(text, encoding)); }
        catch (EncoderFallbackException) { return false; }
    }

    /// <summary>A hash of a file's bytes, to tell later whether its content changed.</summary>
    internal static byte[] HashOf(ReadOnlySpan<byte> bytes) => SHA256.HashData(bytes);

    /// <summary>The hash of the bytes a save writes for the text, encoded a piece at a time so no whole-text array is needed.</summary>
    internal static byte[] HashOfText(string text, Encoding encoding, bool replaceUnmappable = false)
    {
        const int Piece = 1 << 16;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(encoding.GetPreamble());
        var encoder = (replaceUnmappable ? encoding : Strict(encoding)).GetEncoder();
        var bytes = new byte[encoding.GetMaxByteCount(Piece)];
        for (int at = 0; at < text.Length; at += Piece)
        {
            int length = Math.Min(Piece, text.Length - at);
            // The encoder keeps half a surrogate pair for the next piece; the last one flushes it.
            int count = encoder.GetBytes(text.AsSpan(at, length), bytes, flush: at + length == text.Length);
            hash.AppendData(bytes, 0, count);
        }
        return hash.GetHashAndReset();
    }

    // The bytes a save writes for the text: the mark, then the text; a character the encoding lacks throws unless replaced.
    private static byte[] Encoded(string text, Encoding encoding, bool replaceUnmappable = false) =>
        [.. encoding.GetPreamble(), .. (replaceUnmappable ? encoding : Strict(encoding)).GetBytes(text)];

    // The text of a tab without edits of its own, to compare a file with; null for one with edits.
    private static string? UneditedText(DocumentTab tab) => !tab.IsDirty || tab.FileGone ? tab.Editor.Text : null;

    // What a missing file means, by its folder and the drive or share it is really on. For a link, the file it leads to.
    // One that is there but may not be looked at tells nothing.
    private static DiskLook MissingLook(string path, FileOps files)
    {
        try
        {
            string target = FileIdentity.Target(path);
            if (!File.Exists(target) && !FileIdentity.IsMissing(target))
                return DiskLook.Unknown;
            string real = FileIdentity.RealFolder(Path.GetDirectoryName(target)!);
            bool folder = files.FolderExists(real);
            return MissingLook(folder, folder || files.FolderExists(Path.GetPathRoot(real)!));
        }
        catch
        {
            return DiskLook.Unknown;
        }
    }

    /// <summary>A missing file is gone while its folder is there, and also with the folder gone while the drive or
    /// share of its path answers. A root that does not answer is no sign of a deleted file.</summary>
    internal static DiskLook MissingLook(bool folderThere, bool rootThere) =>
        folderThere || rootThere ? DiskLook.Gone : DiskLook.Unknown;

    // The folders a deleted file was in that are gone too, made anew from the top; their names, to be removed again when the save stops.
    private static List<string> MakeFolders(string path, FileOps files)
    {
        var made = new List<string>();
        string folder;
        try { folder = FileIdentity.RealFolder(Path.GetDirectoryName(FileIdentity.Target(path))!); }
        catch { return made; }
        var missing = new Stack<string>();
        for (string? up = folder; up is not null && !files.FolderExists(up); up = Path.GetDirectoryName(up))
            missing.Push(up);
        try
        {
            while (missing.TryPop(out string? next))
            {
                // One that is there by now was not made here, so it is not removed again either.
                if (files.FolderExists(next))
                    continue;
                files.CreateFolder(next);
                made.Add(next);
            }
        }
        catch (Exception ex)
        {
            RemoveFolders(made);
            throw new FolderNotMadeException(ex);
        }
        return made;
    }

    // Only an empty folder is removed, the last made first, so nothing another program put in one goes with it.
    private static void RemoveFolders(List<string> made)
    {
        for (int i = made.Count - 1; i >= 0; i--)
        {
            try { Directory.Delete(made[i], recursive: false); }
            catch { /* kept when it is not empty or cannot be removed */ }
        }
    }

    // The folder a deleted file was in, through a link to the file it led to.
    private static string? FolderOf(string path)
    {
        try { return Path.GetDirectoryName(FileIdentity.Target(path)); }
        catch { return Path.GetDirectoryName(Path.GetFullPath(path)); }
    }

    /// <summary>Takes in what the disk says that needs no question; false for a changed file, which is
    /// asked about. A clean tab whose file is gone is unsaved from then on, so that closing asks and the
    /// session keeps its text, and one unsaved only for that is saved again once the same bytes are back. A tab marked
    /// after another version was seen loses the mark once the bytes it read or saved are back, and is saved when its text gives them.</summary>
    internal static bool TakeQuietly(DocumentTab tab, DiskLook look, DiskStamp? now)
    {
        switch (look)
        {
            case DiskLook.Changed:
                return false;
            case DiskLook.Gone when !tab.IsDirty:
                tab.FileGone = true;
                tab.IsDirty = true;
                break;
            case DiskLook.Same:
                if (tab.FileGone)
                {
                    tab.FileGone = false;
                    tab.IsDirty = false;
                }
                if (MarkCanGo(tab))
                {
                    tab.ChangedOnDisk = false;
                    tab.IsDirty = !GivesHash(tab);
                }
                tab.Disk = now;
                break;
        }
        return true;
    }

    // A mark set against another version seen, with the hash of the bytes the tab read or saved to tell that they are back.
    private static bool MarkCanGo(DocumentTab tab) => tab.ChangedOnDisk && tab.OtherVersionSeen && tab.Hash is not null;

    // Whether a save of the tab's text would write exactly the bytes of its hash; own edits or another encoding do not.
    private static bool GivesHash(DocumentTab tab)
    {
        try { return HashOfText(tab.Editor.Text, tab.Encoding).AsSpan().SequenceEqual(tab.Hash); }
        catch (EncoderFallbackException) { return false; }
    }

    /// <summary>Looks at the files of the tabs side by side, never waiting longer than the patience, and
    /// takes in what needs no question. Returns what was seen; a file that did not answer is unknown.</summary>
    internal static List<(DocumentTab Tab, DiskLook Look, DiskStamp? Now)> RecheckFiles(IReadOnlyList<DocumentTab> tabs, FileOps? files = null)
    {
        var looks = WithinPatience(tabs.Select(tab => LookFor(tab, files)).ToList());
        var seen = new List<(DocumentTab, DiskLook, DiskStamp?)>();
        for (int i = 0; i < tabs.Count; i++)
        {
            var (look, now) = looks[i] ?? (DiskLook.Unknown, null);
            TakeQuietly(tabs[i], look, now);
            seen.Add((tabs[i], look, now));
        }
        return seen;
    }

    private static Func<(DiskLook Look, DiskStamp? Now)> StampFor(DocumentTab tab)
    {
        string path = tab.FilePath!;
        var read = tab.Disk;
        return () => StampLook(path, read);
    }

    private static Func<DiskLook> ContentFor(DocumentTab tab)
    {
        string path = tab.FilePath!;
        string? text = UneditedText(tab);
        var encoding = tab.Encoding;
        var hash = tab.Hash;
        return () => ContentLook(path, text, encoding, hash);
    }

    // What to look up for a tab, read on this thread; the looking itself runs on another.
    private static Func<(DiskLook, DiskStamp?)> LookFor(DocumentTab tab, FileOps? files)
    {
        string path = tab.FilePath!;
        var read = tab.Disk;
        var encoding = tab.Encoding;
        string? text = UneditedText(tab);
        var hash = tab.Hash;
        return () => LookAt(path, read, text, encoding, hash, files);
    }

    /// <summary>Runs the looks side by side and waits no longer than the patience; one that has not
    /// answered by then is null.</summary>
    internal static T?[] WithinPatience<T>(IReadOnlyList<Func<T>> looks) where T : struct
    {
        // Each look has a thread of its own, so a busy thread pool does not use up the patience before it starts.
        var tasks = looks.Select(look => Task.Factory.StartNew(look, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        try { Task.WaitAll(tasks, DiskPatience); }
        catch (AggregateException) { /* a look that failed counts as not answered */ }
        return tasks.Select(task => task.IsCompletedSuccessfully ? task.Result : (T?)null).ToArray();
    }

    /// <summary>What closing a tab asks, once its file was looked at: nothing when nothing is unsaved;
    /// for a file that is gone, whether to save it there again; for a tab marked changed on disk, or
    /// unsaved only because its file was gone and another is back in its place, whether to save over
    /// that; else as ever.</summary>
    internal static CloseAsk CloseQuestion(DocumentTab tab, DiskLook look, DiskStamp? now = null) =>
        !tab.IsDirty ? CloseAsk.Nothing
        : tab.FilePath is not null && look == DiskLook.Gone ? CloseAsk.SaveAgain
        : (tab.FileGone && look == DiskLook.Changed) || (tab.ChangedOnDisk && now is not null) ? CloseAsk.SaveOver
        : CloseAsk.SaveChanges;

    /// <summary>Reads the tab's file again. Unsaved text first moves to a new tab beside it, so it is
    /// not lost. False when the file could not be read, and the tab is left as it was.</summary>
    private bool Reload(DocumentTab tab)
    {
        string path = tab.FilePath!;
        string text;
        Encoding encoding;
        byte[] hash;
        var stamp = DiskStamp.Of(path);
        var chosen = tab.EncodingChosen ? tab.Encoding : null;
        try
        {
            (text, encoding) = ReadForReload(path, chosen, out hash);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, OpenFailure(path, ex),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        DocumentTab? copy = null;
        var filled = ReloadInto(_docs, tab, path, text, encoding, chosen, stamp, hash, () => copy = CreateEmptyTab(select: false),
            ref _isLoadingFile, out var failure);
        // The unsaved text is in the new tab now: what the session keeps of it goes with it.
        if (copy is not null && _docs.Contains(copy))
            _session.Moved(tab, copy, _session.NextSequence());
        if (filled != Filled.Done)
        {
            MessageBox.Show(this, OpenFailure(path, failure!),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            ScheduleSessionSave();
            RefreshStatus();
            UpdateTitle();
            return false;
        }

        AfterFill(tab, toStart: false);
        tab.View.ScrollIntoView(tab.Editor.CaretOffset);
        Tabs.SelectedItem = tab;
        ScheduleSessionSave();
        RefreshStatus();
        UpdateTitle();
        SyncFormatMenus();
        return true;
    }

    /// <summary>Puts the text read again in the tab. Unsaved text first moves to a new tab from <paramref name="create"/> beside
    /// it; when that tab cannot be filled it goes again and nothing is reloaded. When the tab then cannot be filled, the new tab
    /// goes again once the tab is seen to hold its old text whole, and else stays, as it holds the last copy.</summary>
    internal static Filled ReloadInto(ObservableCollection<DocumentTab> docs, DocumentTab tab, string path, string text, Encoding encoding,
        Encoding? chosen, DiskStamp? stamp, byte[] hash, Func<DocumentTab> create, ref bool loading, out Exception? failure)
    {
        var (line, column) = tab.View.Lines.PositionOf(tab.Editor.CaretOffset);
        DocumentTab? copy = null;
        if (tab.IsDirty)
        {
            string unsaved;
            try { unsaved = tab.Editor.Text; }
            catch (Exception ex)
            {
                failure = ex;
                return Filled.OldKept;
            }
            copy = create();
            if (Fill(copy, unsaved, null, tab.Encoding, null, null, ref loading, out failure) != Filled.Done)
            {
                docs.Remove(copy);
                return Filled.OldKept;
            }
            copy.IsDirty = true;
            docs.Move(docs.IndexOf(copy), docs.IndexOf(tab) + 1);
        }

        var filled = Fill(tab, text, path, encoding, stamp, hash, ref loading, out failure);
        if (filled == Filled.Done)
        {
            tab.EncodingChosen = chosen is not null && ReferenceEquals(encoding, chosen);
            // The caret stays on its line and column where they still exist.
            tab.Editor.CaretOffset = tab.View.Lines.OffsetOf(line, column);
        }
        else if (filled == Filled.OldKept && copy is not null)
            docs.Remove(copy);
        return filled;
    }

    /// <summary>The tabs on the file at the path, found by the file's identity, so another name for
    /// the same file finds them and a name that differs only in capitals does not; by the path
    /// only when the file is missing.</summary>
    internal static List<DocumentTab> TabsOnFile(IEnumerable<DocumentTab> docs, string path)
    {
        var withFiles = docs.Where(d => d.FilePath is not null).ToList();
        if (withFiles.Count == 0)
            return withFiles;
        var ids = FileIdentity.Of([path, .. withFiles.Select(d => d.FilePath!)]);
        return withFiles.Where((d, i) => FileIdentity.Same(path, ids[0], d.FilePath!, ids[i + 1])).ToList();
    }

    /// <summary>Writes to a temp file in the same directory then atomically swaps it in,
    /// so an interrupted or failed write can never truncate the existing file. A code page
    /// that cannot hold a character, or half a surrogate pair in any encoding, throws
    /// <see cref="EncoderFallbackException"/> and leaves the file as it was, unless the
    /// caller allows the replacement.</summary>
    internal static void SafeWrite(string path, string text, Encoding encoding, FileOps files,
        bool replaceUnmappable = false) =>
        SafeWrite(path, temp => files.WriteText(temp, text, replaceUnmappable ? encoding : Strict(encoding)), files);

    /// <summary>Has <paramref name="write"/> fill a temp file in the same directory, then swaps
    /// it in, so a write that fails part way leaves the existing file as it was.</summary>
    internal static void SafeWrite(string path, Action<string> write, FileOps files)
    {
        // A symbolic link stays a link: the save goes to the file it leads to, with the temp file beside that.
        string full = FileIdentity.Target(path);
        string directory = Path.GetDirectoryName(full) ?? Directory.GetCurrentDirectory();
        // Not named after the file: a name near the 255-character limit would leave no room for the rest.
        string temp = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");

        bool onlyCopy = false;
        try
        {
            try
            {
                write(temp);
            }
            catch (UnauthorizedAccessException ex) when (!File.Exists(temp) && (!File.Exists(full) || CanWrite(full)))
            {
                // No temp file could be made: the folder does not let new files in, though the file itself may be written.
                throw new FolderDeniesNewFilesException(ex);
            }
            if (!File.Exists(full))
            {
                files.Move(temp, full, overwrite: false);
            }
            else
            {
                try
                {
                    files.Replace(temp, full);
                }
                catch when (!File.Exists(full) && File.Exists(temp))
                {
                    // ReplaceFile can fail after it took the file away (ERROR_UNABLE_TO_MOVE_REPLACEMENT).
                    onlyCopy = true;
                    try
                    {
                        files.Move(temp, full, overwrite: false);
                    }
                    catch (Exception ex) when (!File.Exists(full))
                    {
                        // The file is gone and the text is only in the temp file, so the message has to say where.
                        throw new TextLeftInTempException(temp, ex);
                    }
                }
            }
        }
        finally
        {
            if (!onlyCopy && File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch { /* best-effort cleanup of the temp file */ }
            }
        }
    }

    // Opening for writing changes nothing in the file; it only asks whether the user may write it.
    private static bool CanWrite(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Encoding Strict(Encoding encoding)
    {
        // A code page would write "?" or a look-alike instead, and a UTF encoding U+FFFD for half a surrogate pair.
        var strict = (Encoding)encoding.Clone();
        strict.EncoderFallback = EncoderFallback.ExceptionFallback;
        return strict;
    }

    /// <summary>Reads a text file, honouring a byte-order mark if present. With a UTF-8 mark or
    /// none, the bytes are UTF-8 only if they are valid UTF-8; otherwise they are read in the
    /// ANSI code page. The detected encoding is returned so the file round-trips faithfully.</summary>
    internal static (string Text, Encoding Encoding) ReadFile(string path) => Detect(ReadAllBytes(path));

    /// <summary>As <see cref="ReadFile(string)"/>, with a hash of the bytes read.</summary>
    internal static (string Text, Encoding Encoding) ReadFile(string path, out byte[] hash)
    {
        byte[] bytes = ReadAllBytes(path);
        hash = HashOf(bytes);
        return Detect(bytes);
    }

    private static (string Text, Encoding Encoding) Detect(byte[] bytes)
    {
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            // The reader would swap in a UTF-8 decoder that does not throw at a UTF-8 mark, so decode past the mark here.
            ReadOnlySpan<byte> mark = Encoding.UTF8.Preamble;
            if (bytes.AsSpan().StartsWith(mark))
                return (strictUtf8.GetString(bytes, mark.Length, bytes.Length - mark.Length), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            using var reader = new StreamReader(new MemoryStream(bytes), strictUtf8, detectEncodingFromByteOrderMarks: true);
            string text = reader.ReadToEnd();
            // Save with a UTF-8 encoder that does not throw, as before; the strict one is only for reading.
            Encoding encoding = ReferenceEquals(reader.CurrentEncoding, strictUtf8)
                ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
                : reader.CurrentEncoding;
            // The UTF-16 and UTF-32 decoders put U+FFFD where the bytes are not whole, and saving would write it over them.
            if (ReferenceEquals(reader.CurrentEncoding, strictUtf8) || Keeps(encoding, text, bytes.AsSpan(encoding.Preamble.Length)))
                return (text, encoding);
        }
        catch (DecoderFallbackException)
        {
            // Not UTF-8. Decoding it as UTF-8 anyway turned every invalid byte into U+FFFD,
            // and saving then wrote EF BF BD over the original character.
        }

        Encoding ansi = AnsiEncoding();
        string ansiText = ansi.GetString(bytes);
        // A double-byte code page has bytes it cannot give back; Windows-1252 keeps every byte.
        if (!Keeps(ansi, ansiText, bytes))
        {
            ansi = Windows1252();
            ansiText = ansi.GetString(bytes);
        }
        return (ansiText, ansi);
    }

    // The longest byte array .NET can hold (Array.MaxLength); a longer file cannot be read at all.
    private const long MaxFileBytes = 0x7FFFFFC7;

    /// <summary>Every byte of the file. Writing and deleting stay shared, so a file another program
    /// keeps open for writing, like a live log, still opens; it is read as far as it was long.</summary>
    internal static byte[] ReadAllBytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.SequentialScan);
        long length = stream.CanSeek ? stream.Length : 0;
        // Checked before reading: a longer file does not fit in one array, so it cannot be held at all.
        if (length > MaxFileBytes)
            throw new FileTooLargeException(length);
        if (length == 0)
        {
            // A file that tells no length, like a device, is read to its end, as File.ReadAllBytes did.
            using var rest = new MemoryStream();
            stream.CopyTo(rest);
            return rest.ToArray();
        }
        var bytes = new byte[length];
        int read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return read == bytes.Length ? bytes : bytes[..read];
    }

    /// <summary>Whether the text read from a file holds a NUL character, which text files do not and most binary files do.</summary>
    internal static bool LooksBinary(string text) => text.Contains('\0');

    /// <summary>Whether saving the text in the encoding gives these bytes back.</summary>
    private static bool Keeps(Encoding encoding, string text, ReadOnlySpan<byte> bytes) =>
        encoding.GetBytes(text).AsSpan().SequenceEqual(bytes);

    /// <summary>Reads a text file in the encoding the user chose rather than the detected one. Bytes the
    /// encoding cannot read would turn into U+FFFD and be written over on the next save, so a file whose
    /// text does not encode back to the bytes after its mark throws <see cref="DecoderFallbackException"/>.</summary>
    internal static (string Text, Encoding Encoding) ReadFile(string path, Encoding encoding) => ReadFile(path, encoding, out _);

    /// <summary>As <see cref="ReadFile(string, Encoding)"/>, with a hash of the bytes read.</summary>
    internal static (string Text, Encoding Encoding) ReadFile(string path, Encoding encoding, out byte[] hash)
    {
        byte[] bytes = ReadAllBytes(path);
        hash = HashOf(bytes);
        return Fit(bytes, encoding);
    }

    private static (string Text, Encoding Encoding) Fit(byte[] bytes, Encoding encoding)
    {
        string text = Decode(bytes, encoding);
        // The mark of the other UTF-16 order, or of another Unicode encoding, would read as characters, and the next save would write a second mark before them.
        if (!Keeps(encoding, text, bytes.AsSpan(MarkLength(bytes, encoding))) || OtherMark(bytes, encoding))
            throw new DecoderFallbackException($"The file does not fit {encoding.WebName}.");
        return (text, encoding);
    }

    /// <summary>Reads a file again for a reload: in the encoding the owner chose through Reopen with Encoding
    /// while it fits, else detected afresh. A file that now begins with the mark of another Unicode encoding is
    /// read by that mark. Only a chosen one is tried first: Windows-1252 fits every byte, so a merely detected
    /// one would show a file that another program rewrote as UTF-8 with wrong letters.</summary>
    internal static (string Text, Encoding Encoding) ReadForReload(string path, Encoding? chosen, out byte[] hash)
    {
        byte[] bytes = ReadAllBytes(path);
        hash = HashOf(bytes);
        int mark = MarkCodePage(bytes);
        // A mark is kept only by a chosen encoding that writes the same one; a save in another would drop it.
        if (chosen is not null && (mark == 0 || (mark == chosen.CodePage && chosen.GetPreamble().Length > 0)))
        {
            try { return Fit(bytes, chosen); }
            catch (DecoderFallbackException) { /* no longer fits: detected afresh */ }
        }
        return Detect(bytes);
    }

    // The code page whose byte-order mark the bytes begin with, or 0; UTF-32 before UTF-16, whose mark begins the same.
    private static int MarkCodePage(byte[] bytes)
    {
        ReadOnlySpan<byte> span = bytes;
        return span.StartsWith(Encoding.UTF8.Preamble) ? 65001
            : span.StartsWith(Encoding.UTF32.Preamble) ? 12000
            : span.StartsWith(new UTF32Encoding(bigEndian: true, byteOrderMark: true).Preamble) ? 12001
            : span.StartsWith(Encoding.Unicode.Preamble) ? 1200
            : span.StartsWith(Encoding.BigEndianUnicode.Preamble) ? 1201
            : 0;
    }

    private static bool OtherMark(byte[] bytes, Encoding encoding) =>
        MarkCodePage(bytes) is var mark && mark != 0 && mark != encoding.CodePage
        && (encoding is UnicodeEncoding || encoding.GetPreamble().Length > 0);

    /// <summary>Decodes the bytes, leaving out a byte-order mark that belongs to the encoding.</summary>
    internal static string Decode(byte[] bytes, Encoding encoding)
    {
        int skip = MarkLength(bytes, encoding);
        return encoding.GetString(bytes, skip, bytes.Length - skip);
    }

    private static int MarkLength(byte[] bytes, Encoding encoding)
    {
        // Any UTF-8 drops the UTF-8 mark, so UTF-8 without one does not show it as a character.
        ReadOnlySpan<byte> bom = encoding is UTF8Encoding ? Encoding.UTF8.Preamble : encoding.Preamble;
        return !bom.IsEmpty && bytes.AsSpan().StartsWith(bom) ? bom.Length : 0;
    }

    internal static Encoding ReopenEncoding(string kind) => kind switch
    {
        "utf-8-bom" => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
        "utf-16le" => Encoding.Unicode,
        "utf-16be" => Encoding.BigEndianUnicode,
        "windows-1252" => Windows1252(),
        "ansi" => AnsiEncoding(),
        _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
    };

    private static Encoding Windows1252()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }

    private void FileMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        // Only a file on disk can be read again.
        ReopenMenu.IsEnabled = Active?.FilePath is not null;
        AnsiReopenMenuItem.Header = $"ANSI (Windows-{AnsiEncoding().CodePage})";
    }

    private void ReopenWithEncoding_Click(object sender, RoutedEventArgs e)
    {
        if (Active is not { FilePath: { } path } tab || sender is not MenuItem { Tag: string kind } item)
            return;

        string text;
        Encoding encoding = ReopenEncoding(kind);
        byte[] hash;
        var stamp = DiskStamp.Of(path);
        try
        {
            (text, encoding) = ReadFile(path, encoding, out hash);
        }
        catch (DecoderFallbackException)
        {
            MessageBox.Show(this, $"{tab.Name} does not fit {item.Header}, so it stays as it was.",
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, OpenFailure(path, ex),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Asked once the file is known to fit, so that a no is the only way the edits stay.
        if (ReopenAsks(tab, hash) && MessageBox.Show(this, ReopenQuestion(tab),
                AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        if (Reopened(tab, text, path, encoding, stamp, hash, ref _isLoadingFile, out var failure) != Filled.Done)
        {
            MessageBox.Show(this, OpenFailure(path, failure!),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            ScheduleSessionSave();
            RefreshStatus();
            UpdateTitle();
            return;
        }

        AfterFill(tab, toStart: false);
        tab.View.ScrollIntoView(tab.Editor.CaretOffset);
        ScheduleSessionSave();
        RefreshStatus();
        UpdateTitle();
        SyncFormatMenus();
    }

    /// <summary>Puts the file read in the encoding the owner chose in its tab, so that a reload tries that encoding first.
    /// The caret stays on its line and column where they still exist.</summary>
    internal static Filled Reopened(DocumentTab tab, string text, string path, Encoding encoding, DiskStamp? stamp, byte[] hash,
        ref bool loading, out Exception? failure)
    {
        var (line, column) = tab.View.Lines.PositionOf(tab.Editor.CaretOffset);
        var filled = Fill(tab, text, path, encoding, stamp, hash, ref loading, out failure);
        if (filled == Filled.Done)
        {
            tab.EncodingChosen = true;
            tab.Editor.CaretOffset = tab.View.Lines.OffsetOf(line, column);
        }
        return filled;
    }

    /// <summary>Whether reopening a tab in another encoding asks first, as it replaces the tab's text. It asks nothing
    /// only for a tab without edits of its own, also one unsaved only because its file was gone, once the hash of the
    /// bytes just read is that of the bytes its text came from; without a hash to tell that, it asks.</summary>
    internal static bool ReopenAsks(DocumentTab tab, byte[] readHash) =>
        (tab.IsDirty && !tab.FileGone) || tab.Hash is null || !readHash.AsSpan().SequenceEqual(tab.Hash);

    /// <summary>What reopening costs: the edits of a tab that has some, else the text of a file that is no longer the
    /// one it came from.</summary>
    internal static string ReopenQuestion(DocumentTab tab) =>
        (tab.IsDirty && !tab.FileGone ? $"Reopening {tab.Name} discards your unsaved changes to it."
            : tab.Hash is null ? "Reopening replaces the text in this tab."
            : $"The file of {tab.Name} was changed by another program. Reopening replaces the text in this tab.") + "\n\nReopen it anyway?";

    private static Encoding AnsiEncoding()
    {
        // .NET only ships UTF and ASCII encodings; the Windows code pages need this provider.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage); }
        catch { return Encoding.GetEncoding(1252); }
    }

    /// <summary>One plain sentence for a file that could not be read; the exception's own text stays out.</summary>
    internal static string OpenFailure(string path, Exception ex)
    {
        string name = DisplayName(path);
        // Reading a folder fails as access denied, which would send the user looking for a permission problem.
        if (Directory.Exists(path))
            return $"{name} is a folder, not a file.";

        return ex switch
        {
            FileTooLargeException large => $"{name} is {large.Length / (1024.0 * 1024 * 1024):0.0} GB, which is too large to open.",
            FileNotFoundException or DirectoryNotFoundException => $"Could not find {name}.",
            UnauthorizedAccessException => $"You do not have permission to open {name}.",
            IOException io when IsInUse(io) => $"{name} is in use by another program.",
            _ => $"Could not open {name}.",
        };
    }

    /// <summary>What a recent file that is no longer there says: the sentence opening it would give.</summary>
    internal static string RecentFileGone(string path) => OpenFailure(path, new FileNotFoundException(null, path));

    internal static string SaveFailure(string path, Exception ex) =>
        WriteFailure(path, ex) ?? $"Could not save {DisplayName(path)}.";

    /// <summary>What a finished export says, also when the font lacked characters that the PDF shows as boxes.</summary>
    internal static string ExportDone(bool lacking, string family) =>
        (lacking ? $"PDF exported, but some characters are not in the font {family}, so the PDF shows boxes or blanks in their place."
            : "PDF exported successfully.") + "\n\nOpen it now?";

    internal static string ExportFailure(string path, Exception ex) =>
        ex is FontNotForPdfException font ? $"Could not export {DisplayName(path)}, because the PDF cannot use the font {font.Family}."
            : WriteFailure(path, ex) ?? $"Could not export {DisplayName(path)}.";

    private static string? WriteFailure(string path, Exception ex)
    {
        string name = DisplayName(path);
        return ex switch
        {
            TextLeftInTempException kept => $"{name} is missing, and the new version is in {kept.Temp}.",
            LinkCycleException => $"{name} leads back to itself, so it cannot be saved.",
            LinkUnresolvedException => $"It is not clear which file {name} leads to, so it cannot be saved.",
            FolderDeniesNewFilesException => $"The folder of {name} does not allow new files, so save it in another place.",
            FolderNotMadeException => $"The folder for {name} could not be made again, so it is not saved.",
            DirectoryNotFoundException => $"The folder for {name} cannot be reached, so it is not saved.",
            UnauthorizedAccessException when IsReadOnly(path) => $"{name} is read-only.",
            UnauthorizedAccessException => $"You do not have permission to save {name} there.",
            IOException io when IsInUse(io) => $"{name} is in use by another program.",
            IOException io when (io.HResult & 0xFFFF) is 39 or 112 => $"There is not enough disk space to save {name}.",
            _ => null,
        };
    }

    // Whether the file, for a link the one it leads to, is there and marked read-only.
    private static bool IsReadOnly(string path)
    {
        try { return new FileInfo(FileIdentity.Target(path)) is { Exists: true, IsReadOnly: true }; }
        catch { return false; }
    }

    // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION.
    private static bool IsInUse(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    private static string DisplayName(string path)
    {
        string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return name.Length > 0 ? name : path;
    }

    /// <summary>Returns true if it is safe to discard the given document.</summary>
    private bool ConfirmClose(DocumentTab tab) => AskClose(tab).Answer != CloseAnswer.Cancel;

    /// <summary>Asks whether to save the given document, and how it was answered; a save that fails counts as a Cancel. Its file
    /// is looked at first, so that a file deleted meanwhile is one question together with saving it there again.</summary>
    private (CloseAnswer Answer, CloseAsk Ask) AskClose(DocumentTab tab)
    {
        var (_, look, now) = tab.FilePath is null
            ? (tab, DiskLook.Unknown, (DiskStamp?)null)
            : RecheckFiles([tab])[0];
        var ask = CloseQuestion(tab, look, now);
        if (ask == CloseAsk.Nothing)
            return (CloseAnswer.Nothing, ask);

        Tabs.SelectedItem = tab;
        UpdateTitle();
        string question = ask switch
        {
            CloseAsk.SaveAgain => $"{tab.Name} is no longer in {FolderOf(tab.FilePath!)}.\n\nSave it there again?",
            CloseAsk.SaveOver => $"{tab.Name} was changed by another program.\n\nSave your text over it?",
            _ => $"Do you want to save changes to {tab.Name}?",
        };
        var result = MessageBox.Show(this, question, AppName, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (result == MessageBoxResult.Yes)
        {
            var before = DiskMarks.Of(tab);
            bool recreate = TakeYes(tab, ask, now);
            var yes = SaveYes.Noted(tab, before, null, over: ask == CloseAsk.SaveOver);
            tab.PendingYes = yes;
            bool saved = recreate ? WriteToFile(tab, tab.FilePath!, recreate: true) : Save(tab);
            // The yes counts only once the save happened.
            if (!saved)
                yes.Undo(tab);
            tab.PendingYes = null;
            UpdateTitle();
            ScheduleSessionSave();
            return (saved ? CloseAnswer.Yes : CloseAnswer.Cancel, ask);
        }
        if (result != MessageBoxResult.No && ask == CloseAsk.SaveOver)
        {
            // Kept open, its text is not what is on disk: marked, so the focus coming back does not ask again.
            tab.ChangedOnDisk = true;
            tab.OtherVersionSeen = true;
            tab.FileGone = false;
        }
        return (result == MessageBoxResult.No ? CloseAnswer.No : CloseAnswer.Cancel, ask);
    }

    /// <summary>A yes to the close question, which the save then does not ask again: the version seen on
    /// disk is the one the owner chose to save over, a change after it still asks. True when the save makes
    /// a deleted file anew.</summary>
    internal static bool TakeYes(DocumentTab tab, CloseAsk ask, DiskStamp? now)
    {
        if (ask == CloseAsk.SaveOver)
        {
            tab.Disk = now;
            tab.FileGone = false;
            tab.ChangedOnDisk = false;
        }
        return ask == CloseAsk.SaveAgain;
    }

    private void ExportToPdf()
    {
        if (Active is not { } tab)
            return;

        string suggested = (tab.FilePath is null
            ? tab.UntitledName
            : Path.GetFileNameWithoutExtension(tab.FilePath)) + ".pdf";

        var dialog = new SaveFileDialog
        {
            Title = "Export to PDF",
            Filter = "PDF Document (*.pdf)|*.pdf",
            FileName = suggested,
            DefaultExt = ".pdf",
            AddExtension = true,
        };

        if (dialog.ShowDialog(this) != true)
            return;

        bool lacking;
        try
        {
            string title = tab.FilePath is null ? tab.UntitledName : Path.GetFileName(tab.FilePath);
            lacking = PdfExporter.Export(dialog.FileName, tab.Editor.Text, title, _fontFamily.Source, _baseFontSizePoints, _bold, _italic);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ExportFailure(dialog.FileName, ex),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var open = MessageBox.Show(this, ExportDone(lacking, _fontFamily.Source),
            AppName, MessageBoxButton.YesNo, lacking ? MessageBoxImage.Warning : MessageBoxImage.Information);
        if (open != MessageBoxResult.Yes)
            return;

        // The PDF is written by now, so a viewer that cannot start is not an export failure.
        try
        {
            Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, OpenFailure(dialog.FileName, ex),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ------------------------------------------------------------ Recent files

    private void AddRecentFile(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch { return; }

        _recentFiles.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        _recentFiles.Insert(0, full);
        _settings.FileOpened(full);
        if (_recentFiles.Count > MaxRecentFiles)
            _recentFiles.RemoveRange(MaxRecentFiles, _recentFiles.Count - MaxRecentFiles);

        RebuildRecentMenu();
        ScheduleSettingsSave();
    }

    private void RebuildRecentMenu()
    {
        RecentFilesMenu.Items.Clear();

        if (_recentFiles.Count == 0)
        {
            RecentFilesMenu.Items.Add(new MenuItem { Header = "(no recent files)", IsEnabled = false });
            return;
        }

        int n = 1;
        foreach (string path in _recentFiles)
        {
            var item = new MenuItem { Header = RecentHeader(n, path), ToolTip = path, Tag = path };
            item.Click += RecentFile_Click;
            RecentFilesMenu.Items.Add(item);
            n++;
        }

        RecentFilesMenu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "_Clear Recent Files" };
        clear.Click += (_, _) => { _recentFiles.Clear(); RebuildRecentMenu(); ScheduleSettingsSave(); };
        RecentFilesMenu.Items.Add(clear);
    }

    /// <summary>The Open Recent header of the n-th file: its number as the access key, then its name.</summary>
    internal static string RecentHeader(int n, string path)
    {
        // The tenth gets 0 as its key, since a 1 would only move between it and the first; later ones get none.
        string number = n < 10 ? $"_{n}" : n == 10 ? "1_0" : n.ToString(CultureInfo.InvariantCulture);
        // The menu takes an underscore as an access key marker, so each one in the name is doubled to show as it is.
        return $"{number} {Path.GetFileName(path).Replace("_", "__", StringComparison.Ordinal)}";
    }

    private void RecentFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string path })
            return;

        // One that is there but cannot be opened, or on a drive or share that does not answer, stays in the list, and opening it says why.
        if (!GoneForGood(path, FileOps.Real))
        {
            OpenFile(path);
        }
        else
        {
            MessageBox.Show(this, RecentFileGone(path), AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            _recentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            RebuildRecentMenu();
            ScheduleSettingsSave();
        }
    }

    /// <summary>Whether no file is at the path while its folder, or the drive or share it was on, answers. A drive that is
    /// away or a share that does not answer within the patience tells nothing.</summary>
    internal static bool GoneForGood(string path, FileOps files) =>
        FileIdentity.IsMissing(path) && WithinPatience<DiskLook>([() => MissingLook(path, files)])[0] == DiskLook.Gone;
}

/// <summary>What the disk holds against what a tab last read or saved.</summary>
internal enum DiskLook
{
    Same,
    Changed,
    Gone,
    Unknown,
    Compare,
}

/// <summary>What a look at the disk was based on, to tell before its answer is used whether the tab changed meanwhile.</summary>
internal readonly record struct TabState(string? Path, DiskStamp? Disk, bool IsDirty, bool FileGone, bool ChangedOnDisk, Encoding Encoding)
{
    public static TabState Of(DocumentTab tab) =>
        new(tab.FilePath, tab.Disk, tab.IsDirty, tab.FileGone, tab.ChangedOnDisk, tab.Encoding);
}

/// <summary>A tab's stamp and its marks for another version of its file on the disk.</summary>
internal readonly record struct DiskMarks(DiskStamp? Disk, bool ChangedOnDisk, bool FileGone, bool OtherVersionSeen = false)
{
    public static DiskMarks Of(DocumentTab tab) => new(tab.Disk, tab.ChangedOnDisk, tab.FileGone, tab.OtherVersionSeen);
}

/// <summary>A yes to saving over another version of the file: the tab's stamp and marks from before the first question of
/// the save, the tab as the yes left it, and whether a version on the disk was to be saved over. The yes counts only once
/// the save happened; until then the session keeps the stamp from before it.</summary>
internal sealed record SaveYes(DiskMarks Before, TabState After, byte[]? AfterHash, bool Over)
{
    /// <summary>Notes a yes just taken; an earlier yes of the same save keeps the marks from before its question.</summary>
    public static SaveYes Noted(DocumentTab tab, DiskMarks before, SaveYes? earlier, bool over) =>
        new(earlier?.Before ?? before, TabState.Of(tab), tab.Hash, over || earlier is { Over: true });

    /// <summary>The save did not happen: the stamp and marks from before the question come back, and with them the
    /// session's, keeping a mark set since, as by a Cancel. After a yes to saving over another version the tab is marked
    /// as unsaved text beside that version, since the owner just chose that text. Not over a reload or a save, which gave
    /// the tab a new hash and the stamp that goes with it.</summary>
    public void Undo(DocumentTab tab)
    {
        if (!ReferenceEquals(tab.Hash, AfterHash) || tab.FilePath != After.Path)
            return;
        bool markedSince = Over || (tab.ChangedOnDisk && !After.ChangedOnDisk);
        bool seen = Over || (tab.ChangedOnDisk && tab.OtherVersionSeen) || (Before.ChangedOnDisk && Before.OtherVersionSeen);
        tab.Disk = Before.Disk;
        tab.ChangedOnDisk = Before.ChangedOnDisk || markedSince;
        tab.OtherVersionSeen = tab.ChangedOnDisk && seen;
        tab.FileGone = Before.FileGone && !markedSince;
        tab.IsDirty |= Over;
    }
}

/// <summary>The one question closing a tab asks, if any.</summary>
internal enum CloseAsk
{
    Nothing,
    SaveChanges,
    SaveAgain,
    SaveOver,
}

/// <summary>How the question closing asks about a tab was answered: none was asked, Yes and saved, No, or Cancel.</summary>
internal enum CloseAnswer
{
    Nothing,
    Yes,
    No,
    Cancel,
}

/// <summary>The file changed or went away on disk since the tab read or saved it, so a save asks first.</summary>
internal sealed class FileChangedOnDiskException(DiskStamp? now)
    : IOException(now is null ? "The file was deleted." : "The file was changed by another program.")
{
    /// <summary>The file as it is now, which a yes to saving over it is for; null when it was deleted.</summary>
    public DiskStamp? Now { get; } = now;

    public bool Deleted => Now is null;
}

/// <summary>The file has another name, which a save that replaces it leaves with the old text, so the caller asks first.</summary>
internal sealed class FileHasOtherNamesException() : IOException("The file has another name.")
{
}

/// <summary>A symbolic link leads back to itself, so there is no file to save to.</summary>
internal sealed class LinkCycleException() : IOException("The link leads back to itself.")
{
}

/// <summary>It cannot be told for sure which file a link leads to, so nothing is saved.</summary>
internal sealed class LinkUnresolvedException() : IOException("The file the link leads to cannot be named.")
{
}

/// <summary>A save took the file away and could not put the new text in its place, which is left in <see cref="Temp"/>.</summary>
internal sealed class TextLeftInTempException(string temp, Exception inner)
    : IOException("The file was removed and the new text is in " + temp + ".", inner)
{
    public string Temp { get; } = temp;
}

/// <summary>A save could not make its temp file beside the file, because the folder does not allow new files.</summary>
internal sealed class FolderDeniesNewFilesException(Exception inner)
    : UnauthorizedAccessException("The folder does not allow new files.", inner)
{
}

/// <summary>The folder of a deleted file could not be made again, so the save did not happen.</summary>
internal sealed class FolderNotMadeException(Exception inner) : IOException("The folder could not be made.", inner)
{
}

/// <summary>The file is longer than any text Jester can hold, so it is not read at all.</summary>
internal sealed class FileTooLargeException(long length) : IOException("The file is too large to open.")
{
    public long Length { get; } = length;
}

using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A text that cannot be put in a tab, as when memory runs out on a big file, leaves every tab as it was: edits
/// still count, a tab on a file keeps its text, file and marks, a tab made for the file goes again, and a stored
/// tab whose text cannot be opened stays in the session. A handler that throws while the text is set stands for
/// the full memory.
/// </summary>
public class FailedLoadTests : IDisposable
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public FailedLoadTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AfterALoadThatFailedTypingInAnotherTabMarksItUnsavedAndTheSessionKeepsIt() => StaThread.Run(() =>
    {
        bool loading = false;
        var first = Opened(Write("notes.txt", "notes"));
        first.Editor.TextChanged += (_, _) => MainWindow.TakeEdit(first, loading);
        var second = new DocumentTab();
        FailOnce(second);

        Assert.Equal(Filled.OldKept, MainWindow.Fill(second, "a big file", Write("big.txt", "a big file"), Utf8, null, null, ref loading, out _));
        first.Editor.Document.Insert(0, "more ");

        Assert.True(first.IsDirty);
        Assert.Equal("more notes", MainWindow.CaptureSession([first, second], 0, DateTime.UtcNow).Tabs[0].Text);
    });

    [Fact]
    public void AReopenInAnotherEncodingThatFailsLeavesTheTabAndThenTheFileAsTheyWere() => StaThread.Run(() =>
    {
        string path = Write("a.txt", "Grüße");
        byte[] bytes = File.ReadAllBytes(path);
        bool loading = false;
        var tab = Opened(path);
        var (encoding, disk, hash) = (tab.Encoding, tab.Disk, tab.Hash);
        var (text, chosen) = MainWindow.ReadFile(path, MainWindow.ReopenEncoding("windows-1252"), out byte[] readHash);
        FailOnce(tab);

        Assert.Equal(Filled.OldKept, MainWindow.Reopened(tab, text, path, chosen, DiskStamp.Of(path), readHash, ref loading, out var failure));

        Assert.IsType<OutOfMemoryException>(failure);
        Assert.False(loading);
        Assert.Equal("Grüße", tab.Editor.Text);
        Assert.Same(encoding, tab.Encoding);
        Assert.Equal(disk, tab.Disk);
        Assert.Same(hash, tab.Hash);
        Assert.False(tab.IsDirty);
        Assert.False(tab.EncodingChosen);
        try { MainWindow.WriteTab([tab], tab, path, FileOps.Real); }
        catch (FileChangedOnDiskException) { /* the save asks */ }
        Assert.Equal(bytes, File.ReadAllBytes(path));
    });

    [Fact]
    public void ATabWhoseOldTextCannotBePutBackAsksBeforeASaveAlsoAfterTheNextStart() => StaThread.Run(() =>
    {
        string path = Write("a.txt", "Grüße");
        bool loading = false;
        var tab = Opened(path);
        var (text, chosen) = MainWindow.ReadFile(path, MainWindow.ReopenEncoding("windows-1252"), out byte[] readHash);
        FailAndKeepFailing(tab);

        Assert.Equal(Filled.OldLost, MainWindow.Reopened(tab, text, path, chosen, DiskStamp.Of(path), readHash, ref loading, out _));

        Assert.True(tab.IsDirty);
        Assert.True(tab.ChangedOnDisk);
        Assert.False(tab.FileGone);
        Assert.Null(tab.Disk);
        Assert.Null(tab.Hash);
        Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
        string sessions = Path.Combine(_dir, "sessions");
        using (var store = new SessionStore(sessions))
            Assert.True(store.Write(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow), store.NextSequence()));
        using var next = new SessionStore(sessions);
        var stored = Assert.Single(Assert.Single(next.ClaimOrphans()).Tabs);
        Assert.True(MainWindow.RestoredChanged(stored, new DocumentTab { FilePath = path }));
        Assert.Equal("Grüße", File.ReadAllText(path));
    });

    [Fact]
    public void AYesToSavingOverAnotherVersionThenAReloadThatFailsLeavesTheNextSaveAsking() => StaThread.Run(() =>
    {
        string path = Write("a.txt", "old");
        bool loading = false;
        var tab = Opened(path);
        tab.Editor.Document.Insert(0, "mine, ");
        tab.IsDirty = true;
        var read = tab.Disk;
        File.WriteAllText(path, "theirs");
        // As the window takes a yes to saving over the version another program wrote.
        var asked = Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
        var before = DiskMarks.Of(tab);
        MainWindow.TakeOverwriteYes(tab, asked);
        var yes = SaveYes.Noted(tab, before, null, over: true);
        File.WriteAllText(path, "theirs, written later");
        Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
        var docs = new ObservableCollection<DocumentTab> { tab };
        var (text, encoding) = MainWindow.ReadForReload(path, null, out byte[] hash);
        FailOnce(tab);

        Assert.Equal(Filled.OldKept, MainWindow.ReloadInto(docs, tab, path, text, encoding, null, DiskStamp.Of(path), hash, () => Added(docs), ref loading, out _));
        // Not reloaded and not saved, as the window then leaves the tab: marked, and the yes taken back.
        tab.ChangedOnDisk = true;
        tab.IsDirty = true;
        yes.Undo(tab);

        Assert.Equal(read, tab.Disk);
        Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
        Assert.Equal("theirs, written later", File.ReadAllText(path));
        Assert.Equal("mine, old", Assert.Single(docs).Editor.Text);
    });

    [Fact]
    public void AReloadThatFailsAfterMovingTheUnsavedTextTakesTheNewTabAwayAndTheTabKeepsTheText() => StaThread.Run(() =>
    {
        string path = Write("a.txt", "old");
        bool loading = false;
        var tab = Edited(path, "mine");
        var (disk, hash) = (tab.Disk, tab.Hash);
        var docs = new ObservableCollection<DocumentTab> { tab };
        File.WriteAllText(path, "theirs");
        var (text, encoding) = MainWindow.ReadForReload(path, null, out byte[] readHash);
        FailOnce(tab);

        Assert.Equal(Filled.OldKept, MainWindow.ReloadInto(docs, tab, path, text, encoding, null, DiskStamp.Of(path), readHash, () => Added(docs), ref loading, out _));

        Assert.Same(tab, Assert.Single(docs));
        Assert.Equal("mine", tab.Editor.Text);
        Assert.True(tab.IsDirty);
        Assert.Equal(path, tab.FilePath);
        Assert.Equal(disk, tab.Disk);
        Assert.Same(hash, tab.Hash);
    });

    [Fact]
    public void ANewTabForTheUnsavedTextThatCannotBeFilledGoesAndNothingIsReloaded() => StaThread.Run(() =>
    {
        string path = Write("a.txt", "old");
        bool loading = false;
        var tab = Edited(path, "mine");
        var disk = tab.Disk;
        var docs = new ObservableCollection<DocumentTab> { tab };
        File.WriteAllText(path, "theirs");
        var (text, encoding) = MainWindow.ReadForReload(path, null, out byte[] readHash);
        DocumentTab Failing()
        {
            var copy = Added(docs);
            FailOnce(copy);
            return copy;
        }

        Assert.Equal(Filled.OldKept, MainWindow.ReloadInto(docs, tab, path, text, encoding, null, DiskStamp.Of(path), readHash, Failing, ref loading, out _));

        Assert.Same(tab, Assert.Single(docs));
        Assert.Equal("mine", tab.Editor.Text);
        Assert.Equal(disk, tab.Disk);
    });

    [Fact]
    public void WhenTheOldTextCannotBePutBackTheNewTabStaysWithTheLastCopy() => StaThread.Run(() =>
    {
        string path = Write("a.txt", "old");
        bool loading = false;
        var tab = Edited(path, "mine");
        var docs = new ObservableCollection<DocumentTab> { tab };
        File.WriteAllText(path, "theirs");
        var (text, encoding) = MainWindow.ReadForReload(path, null, out byte[] readHash);
        FailAndKeepFailing(tab);

        Assert.Equal(Filled.OldLost, MainWindow.ReloadInto(docs, tab, path, text, encoding, null, DiskStamp.Of(path), readHash, () => Added(docs), ref loading, out _));

        Assert.Equal(2, docs.Count);
        Assert.Equal("mine", docs[1].Editor.Text);
        Assert.True(docs[1].IsDirty);
        Assert.Null(docs[1].FilePath);
        Assert.True(tab.IsDirty);
        Assert.True(tab.ChangedOnDisk);
        Assert.Null(tab.Disk);
    });

    [Fact]
    public void ATabMadeForAFileThatCannotBeFilledGoesAgain() => StaThread.Run(() =>
    {
        bool loading = false;
        var other = Opened(Write("other.txt", "other"));
        var docs = new ObservableCollection<DocumentTab> { other };
        string path = Write("a.txt", "text");
        DocumentTab Failing()
        {
            var tab = Added(docs);
            FailOnce(tab);
            return tab;
        }

        Assert.Null(MainWindow.OpenInto(docs, reuseBlank: true, "text", path, Utf8, DiskStamp.Of(path), MainWindow.HashOf(File.ReadAllBytes(path)),
            Failing, ref loading, out var failure));

        Assert.Same(other, Assert.Single(docs));
        Assert.Equal("Could not open a.txt.", MainWindow.OpenFailure(path, failure!));
    });

    [Fact]
    public void ABlankTabThatWasThereStaysBlankAndWithoutAFile() => StaThread.Run(() =>
    {
        bool loading = false;
        var blank = new DocumentTab();
        var docs = new ObservableCollection<DocumentTab> { blank };
        string path = Write("a.txt", "text");
        FailOnce(blank);

        Assert.Null(MainWindow.OpenInto(docs, reuseBlank: true, "text", path, Utf8, DiskStamp.Of(path), MainWindow.HashOf(File.ReadAllBytes(path)),
            () => Added(docs), ref loading, out _));

        Assert.Same(blank, Assert.Single(docs));
        Assert.Equal("", blank.Editor.Text);
        Assert.Null(blank.FilePath);
        Assert.Null(blank.Disk);
        Assert.False(blank.IsDirty);
    });

    [Fact]
    public void AStoredTabWhoseTextCannotBeOpenedIsKeptForTheNextStart() => StaThread.Run(() =>
    {
        string path = Write("notes.txt", "on disk");
        string sessions = Path.Combine(_dir, "sessions");
        using (var first = new SessionStore(sessions))
        {
            var snapshot = new SessionSnapshot
            {
                SavedUtc = DateTime.UtcNow,
                Tabs = { new SessionTab { Text = "first draft" }, new SessionTab { Path = path, Text = "second draft", Disk = DiskStamp.Of(path) } },
            };
            Assert.True(first.Write(snapshot, first.NextSequence()));
        }

        bool loading = false;
        var opened = new List<DocumentTab>();
        var carried = new List<SessionTab>();
        using (var second = new SessionStore(sessions))
        {
            foreach (var stored in SessionState.Merge(second.ClaimOrphans()).Tabs)
            {
                var tab = new DocumentTab();
                if (stored.Text == "second draft")
                    FailOnce(tab);
                if (MainWindow.RestoreUnsaved(tab, stored, carried, ref loading))
                    opened.Add(tab);
            }

            Assert.Equal("first draft", Assert.Single(opened).Editor.Text);
            Assert.Equal("notes.txt could not be opened, so its text is kept for the next start.", MainWindow.CarriedMessage(carried));
            Assert.True(second.Write(MainWindow.CaptureSession(opened, 0, DateTime.UtcNow, carried), second.NextSequence()));
            Assert.Single(Directory.GetFiles(sessions, "*.json"));
        }

        using var third = new SessionStore(sessions);
        var again = SessionState.Merge(third.ClaimOrphans());
        Assert.Equal(new[] { "second draft", "first draft" }, again.Tabs.Select(t => t.Text));
        Assert.Equal(path, again.Tabs[0].Path);
        Assert.Equal(1, again.ActiveTab);
    });

    // The change goes in, then setting the text breaks off, once.
    private static void FailOnce(DocumentTab tab)
    {
        bool thrown = false;
        tab.Editor.Document.Changed += (_, _) =>
        {
            if (thrown)
                return;
            thrown = true;
            throw new OutOfMemoryException();
        };
    }

    // As FailOnce, and the old text cannot be put back either.
    private static void FailAndKeepFailing(DocumentTab tab)
    {
        FailOnce(tab);
        bool loaded = false;
        tab.Editor.Document.Changing += (_, _) =>
        {
            if (loaded)
                throw new OutOfMemoryException();
            loaded = true;
        };
    }

    // A tab the window made and listed, as CreateEmptyTab does.
    private static DocumentTab Added(ObservableCollection<DocumentTab> docs)
    {
        var tab = new DocumentTab();
        docs.Add(tab);
        return tab;
    }

    // A tab as opening the file leaves it.
    private static DocumentTab Opened(string path)
    {
        bool loading = false;
        var tab = new DocumentTab();
        var (text, encoding) = MainWindow.ReadFile(path, out byte[] hash);
        Assert.Equal(Filled.Done, MainWindow.Fill(tab, text, path, encoding, DiskStamp.Of(path), hash, ref loading, out _));
        return tab;
    }

    private static DocumentTab Edited(string path, string text)
    {
        var tab = Opened(path);
        tab.Editor.Text = text;
        tab.IsDirty = true;
        return tab;
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }
}

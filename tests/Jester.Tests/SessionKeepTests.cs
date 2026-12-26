using System.IO;
using System.Text.Json;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// When unsaved tabs cannot be kept, the window says so and tries again: a failed write is a sentence in the status
/// bar until a write at least as new succeeds, a text too large for the session is left out and named while the rest
/// is written, closing asks about exactly the tabs left out, and the last stored version of a text left out stays on
/// the disk in a session file of its own until a newer one is stored or the owner has answered for it.
/// </summary>
public class SessionKeepTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AFailedWriteIsSaidAndTheNextTryWithoutAChangeWritesTheText() => StaThread.Run(() =>
    {
        using var store = new SessionStore(_dir, new MoveFailsOnce());
        var writes = new SessionWrites();
        var tab = Untitled("keep me");

        long first = store.NextSequence();
        writes.Take(first, store.Write(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out var keys), first, keys));

        Assert.True(writes.Failing);
        Assert.Equal("Unsaved tabs could not be kept for the next start, so Jester tries again.", MainWindow.SessionSentence(writes.Failing, []));

        long next = store.NextSequence();
        writes.Take(next, store.Write(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out keys), next, keys));

        Assert.False(writes.Failing);
        Assert.Null(MainWindow.SessionSentence(writes.Failing, []));
        Assert.Equal("keep me", Assert.Single(Stored(store.Path)).Text);
    });

    [Fact]
    public void ATextTooLargeIsLeftOutAndNamedTheOtherIsWrittenAndClosingAsksAboutItAlone() => StaThread.Run(() =>
    {
        using var store = new SessionStore(_dir, FileOps.Real, Limit(10));
        var small = Untitled("small");
        var large = Untitled("far too large for it");
        var docs = new List<DocumentTab> { small, large };

        var write = store.Write(MainWindow.CaptureSession(docs, 0, DateTime.UtcNow, null, out var keys), store.NextSequence(), keys);

        Assert.True(write.Written);
        Assert.Same(large, Assert.Single(write.LeftOut));
        Assert.Equal("small", Assert.Single(Stored(store.Path)).Text);
        Assert.Equal($"{large.Name} is too large to keep for the next start.",
            MainWindow.SessionSentence(false, MainWindow.NotKeptNames(write.LeftOut)));
        Assert.Same(large, Assert.Single(MainWindow.CloseAsks(docs, write)));
        Assert.Equal(docs, MainWindow.CloseAsks(docs, SessionWrite.Failed));
    });

    [Fact]
    public void ATextWrittenThatCannotBeReadBackIsLeftOut() => StaThread.Run(() =>
    {
        Func<SessionSnapshot, string> unreadable = snapshot =>
            snapshot.Tabs.Any(t => t.Text?.Length > 10) ? "{ \"Tabs\": [ { \"Text\": \"cut off" : JsonSerializer.Serialize(snapshot);
        using var store = new SessionStore(_dir, FileOps.Real, unreadable);
        var small = Untitled("small");
        var large = Untitled("far too large for it");

        var write = store.Write(MainWindow.CaptureSession([small, large], 0, DateTime.UtcNow, null, out var keys), store.NextSequence(), keys);

        Assert.True(write.Written);
        Assert.Same(large, Assert.Single(write.LeftOut));
        Assert.Equal("small", Assert.Single(Stored(store.Path)).Text);
    });

    [Fact]
    public void AFullDiskLeavesNoTabOut() => StaThread.Run(() =>
    {
        using var store = new SessionStore(_dir, new FullDisk());
        var tab = Untitled("text");

        var write = store.Write(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out var keys), store.NextSequence(), keys);

        Assert.False(write.Written);
        Assert.Empty(write.LeftOut);
    });

    [Fact]
    public void ANewerWriteThatFailsIsNotEndedByAnOlderOneThatSucceedsLateAndTheNextTryWritesTheNewestText() => StaThread.Run(() =>
    {
        using var store = new SessionStore(_dir, new MoveFailsOnce());
        var writes = new SessionWrites();
        var tab = Untitled("older");
        var olderSnapshot = MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out var olderKeys);
        long older = store.NextSequence();
        tab.Editor.Text = "newest";
        var newerSnapshot = MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out var newerKeys);
        long newer = store.NextSequence();

        writes.Take(newer, store.Write(newerSnapshot, newer, newerKeys));
        writes.Take(older, store.Write(olderSnapshot, older, olderKeys));

        Assert.True(writes.Failing);
        long retry = store.NextSequence();
        writes.Take(retry, store.Write(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out var keys), retry, keys));
        Assert.False(writes.Failing);
        Assert.Equal("newest", Assert.Single(Stored(store.Path)).Text);
    });

    [Fact]
    public void AnOlderWriteThatFailsAfterANewerOneWasWrittenSaysNothing()
    {
        var writes = new SessionWrites();

        writes.Take(5, SessionWrite.Done);
        writes.Take(4, SessionWrite.Failed);

        Assert.False(writes.Failing);
    }

    [Fact]
    public void ATextKeptOnceThenTooLargeComesBackAfterACrash() => StaThread.Run(() =>
    {
        var tab = Untitled("v1");
        var other = Untitled("other");
        using (var store = new SessionStore(_dir, FileOps.Real, Limit(10)))
        {
            Assert.True(store.Write(MainWindow.CaptureSession([tab, other], 1, DateTime.UtcNow, null, out var keys), store.NextSequence(), keys).Written);
            tab.Editor.Text = "v2, too large to keep";
            var write = store.Write(MainWindow.CaptureSession([tab, other], 1, DateTime.UtcNow, null, out keys), store.NextSequence(), keys);
            Assert.Same(tab, Assert.Single(write.LeftOut));
            // A crash: nobody answered for the tab, and the window's locks go with it.
        }

        using var next = new SessionStore(_dir);
        var merged = SessionState.Merge(next.ClaimOrphans());
        Assert.Equal(new[] { "other", "v1" }, merged.Tabs.Select(t => t.Text).Order());
        Assert.Equal("other", merged.Tabs[merged.ActiveTab].Text);
    });

    [Fact]
    public void ATakenOverSessionWhoseTextBecameTooLargeBringsEveryTabBackOnceOverThreeStarts() => StaThread.Run(() =>
    {
        using (var first = new SessionStore(_dir))
            Assert.True(first.Write(Session(Edited("v1"), Edited("other")), first.NextSequence()));

        using (var second = new SessionStore(_dir, FileOps.Real, Limit(10)))
        {
            var opened = Restored(second);
            opened[0].Editor.Text = "v2, too large to keep";

            var write = second.Write(MainWindow.CaptureSession(opened, 1, DateTime.UtcNow, null, out var keys), second.NextSequence(), keys);

            Assert.Same(opened[0], Assert.Single(write.LeftOut));
            // Its own session and the file of the tab left out; the taken-over one is gone.
            Assert.Equal(2, Directory.GetFiles(_dir, "*.json").Length);
        }

        using var third = new SessionStore(_dir);
        var merged = SessionState.Merge(third.ClaimOrphans());
        Assert.Equal(new[] { "other", "v1" }, merged.Tabs.Select(t => t.Text).Order());
    });

    [Fact]
    public void WhenTheFileOfATabLeftOutCannotBeWrittenNeitherSessionFileIsReplacedOrDeleted() => StaThread.Run(() =>
    {
        using (var first = new SessionStore(_dir))
            Assert.True(first.Write(Session(Edited("v1"), Edited("other")), first.NextSequence()));
        string taken = Assert.Single(Directory.GetFiles(_dir, "*.json"));

        using var second = new SessionStore(_dir, new KeptFilesFail(), Limit(10));
        var opened = Restored(second);
        opened[0].Editor.Text = "v2, too large to keep";
        var write = second.Write(MainWindow.CaptureSession(opened, 1, DateTime.UtcNow, null, out var keys), second.NextSequence(), keys);

        Assert.False(write.Written);
        Assert.True(File.Exists(taken));
        Assert.False(File.Exists(second.Path));

        opened[0].Editor.Text = "v1, again";
        Assert.True(second.Write(MainWindow.CaptureSession(opened, 1, DateTime.UtcNow, null, out keys), second.NextSequence(), keys).Written);
        opened[0].Editor.Text = "v2, too large to keep";
        Assert.False(second.Write(MainWindow.CaptureSession(opened, 1, DateTime.UtcNow, null, out keys), second.NextSequence(), keys).Written);
        Assert.Equal(new[] { "other", "v1, again" }, Stored(second.Path).Select(t => t.Text).Order());
    });

    [Fact]
    public void TheFileOfATabLeftOutGoesOnceItIsAnsweredForAndTheWindowCloses() => StaThread.Run(() =>
    {
        var tab = Untitled("v1");
        var store = new SessionStore(_dir, FileOps.Real, Limit(10));
        Assert.True(store.Write(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out var keys), store.NextSequence(), keys).Written);
        tab.Editor.Text = "v2, too large to keep";
        Assert.Same(tab, Assert.Single(store.Write(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out keys), store.NextSequence(), keys).LeftOut));
        Assert.Equal(2, Directory.GetFiles(_dir, "*.json").Length);

        store.Answered([tab]);
        store.Dispose();

        Assert.Equal(store.Path, Assert.Single(Directory.GetFiles(_dir, "*.json")));
    });

    [Fact]
    public void TheFileOfATabLeftOutGoesOnceANewerVersionIsStored() => StaThread.Run(() =>
    {
        var tab = Untitled("v1");
        using var store = new SessionStore(_dir, FileOps.Real, Limit(10));
        Assert.True(store.Write(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out var keys), store.NextSequence(), keys).Written);
        tab.Editor.Text = "v2, too large to keep";
        store.Write(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out keys), store.NextSequence(), keys);
        tab.Editor.Text = "v3";

        Assert.Empty(store.Write(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out keys), store.NextSequence(), keys).LeftOut);

        Assert.Equal(store.Path, Assert.Single(Directory.GetFiles(_dir, "*.json")));
        Assert.Equal("v3", Assert.Single(Stored(store.Path)).Text);
    });

    [Fact]
    public void ACarriedTabLeftOutIsNotAskedAboutNorNamedAndComesBackFromAFileOfItsOwn() => StaThread.Run(() =>
    {
        // As several large texts together are refused while each alone is not.
        int tries = 0;
        Func<SessionSnapshot, string> total = snapshot =>
        {
            if (snapshot.Tabs.Count > 1)
                tries++;
            return snapshot.Tabs.Sum(t => t.Text?.Length ?? 0) > 20 ? throw new OutOfMemoryException() : JsonSerializer.Serialize(snapshot);
        };
        var carried = new SessionTab { Path = Path.Combine(_dir, "notes.txt"), Text = "carried, sixteen" };
        var small = Untitled("small");
        using (var store = new SessionStore(_dir, FileOps.Real, total))
        {
            store.Stored(carried, carried, DateTime.UtcNow.AddMinutes(-1));

            var write = store.Write(MainWindow.CaptureSession([small], 0, DateTime.UtcNow, [carried], out var keys), store.NextSequence(), keys);

            Assert.Same(carried, Assert.Single(write.LeftOut));
            Assert.Empty(MainWindow.CloseAsks([small], write));
            Assert.Empty(MainWindow.NotKeptNames(write.LeftOut));
            Assert.Equal("small", Assert.Single(Stored(store.Path)).Text);
            // Its own file holds it as it is, so the next write does not try it again.
            tries = 0;
            Assert.Same(carried, Assert.Single(store.Write(MainWindow.CaptureSession([small], 0, DateTime.UtcNow, [carried], out keys), store.NextSequence(), keys).LeftOut));
            Assert.Equal(0, tries);
        }

        using var next = new SessionStore(_dir);
        var merged = SessionState.Merge(next.ClaimOrphans());
        Assert.Equal(new[] { "carried, sixteen", "small" }, merged.Tabs.Select(t => t.Text).Order());
    });

    [Fact]
    public void AReloadMovesTheFileOfALeftOutTextToTheTabThatNowHoldsTheText() => StaThread.Run(() =>
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(path, "disk");
        var tab = new DocumentTab { FilePath = path, Disk = DiskStamp.Of(path) };
        tab.Editor.Text = "v1";
        tab.IsDirty = true;
        var docs = new System.Collections.ObjectModel.ObservableCollection<DocumentTab> { tab };
        using (var store = new SessionStore(Path.Combine(_dir, "sessions"), FileOps.Real, Limit(10)))
        {
            Assert.True(store.Write(MainWindow.CaptureSession(docs, 0, DateTime.UtcNow, null, out var keys), store.NextSequence(), keys).Written);
            tab.Editor.Text = "v2, too large to keep";
            Assert.Same(tab, Assert.Single(store.Write(MainWindow.CaptureSession(docs, 0, DateTime.UtcNow, null, out keys), store.NextSequence(), keys).LeftOut));
            File.WriteAllText(path, "theirs");
            var (text, encoding) = MainWindow.ReadForReload(path, null, out byte[] hash);
            bool loading = false;
            Assert.Equal(Filled.Done, MainWindow.ReloadInto(docs, tab, path, text, encoding, null, DiskStamp.Of(path), hash,
                () => { var copy = new DocumentTab(); docs.Add(copy); return copy; }, ref loading, out _));
            // As the window does once the reload moved the unsaved text.
            store.Moved(tab, docs[1], store.NextSequence());

            var write = store.Write(MainWindow.CaptureSession(docs, 0, DateTime.UtcNow, null, out keys), store.NextSequence(), keys);

            Assert.Same(docs[1], Assert.Single(write.LeftOut));
            // A crash: nobody answered for the moved text.
        }

        using var next = new SessionStore(Path.Combine(_dir, "sessions"));
        Assert.Contains(SessionState.Merge(next.ClaimOrphans()).Tabs, t => t.Text == "v1");
    });

    [Fact]
    public void TheNewerEditOfAFileKeptInAFileOfItsOwnKeepsTheFilesName() => StaThread.Run(() =>
    {
        string path = Path.Combine(_dir, "notes.txt");
        var now = DateTime.UtcNow;
        using (var first = new SessionStore(_dir))
            Assert.True(first.Write(new SessionSnapshot { SavedUtc = now.AddMinutes(-3), Tabs = { new SessionTab { Path = path, Text = "older" } } }, first.NextSequence()));
        var tab = new DocumentTab { FilePath = path };
        tab.Editor.Text = "newer";
        tab.IsDirty = true;
        using (var second = new SessionStore(_dir, FileOps.Real, Limit(10)))
        {
            Assert.True(second.Write(MainWindow.CaptureSession([tab], 0, now.AddMinutes(-2), null, out var keys), second.NextSequence(), keys).Written);
            tab.Editor.Text = "newer, too large now";
            Assert.Same(tab, Assert.Single(second.Write(MainWindow.CaptureSession([tab], 0, now.AddMinutes(-1), null, out keys), second.NextSequence(), keys).LeftOut));
        }

        using var third = new SessionStore(_dir);
        var merged = SessionState.Merge(third.ClaimOrphans());
        Assert.Equal("newer", Assert.Single(merged.Tabs, t => t.Path == path).Text);
        Assert.Contains(merged.Tabs, t => t.Text == "older");
    });

    [Fact]
    public void ALateAnswerOfAnOlderWriteDoesNotChangeWhatTheNewestLeftOut()
    {
        var writes = new SessionWrites();

        writes.Take(6, new SessionWrite(true, ["the large tab"]));
        writes.Take(5, SessionWrite.Done);

        Assert.Equal(new object[] { "the large tab" }, writes.LeftOut);
    }

    // The tabs of the sessions taken over, as the window restores them and names their stored versions.
    private static List<DocumentTab> Restored(SessionStore store)
    {
        var opened = new List<DocumentTab>();
        var merged = SessionState.Merge(store.ClaimOrphans());
        foreach (var stored in merged.Tabs)
        {
            bool loading = false;
            var tab = new DocumentTab();
            Assert.True(MainWindow.RestoreUnsaved(tab, stored, [], ref loading));
            store.Stored(tab, stored, merged.SavedUtc);
            opened.Add(tab);
        }
        return opened;
    }

    // As a test hands in a limit: turning a session with a longer text into JSON throws, as for a text too large for .NET.
    private static Func<SessionSnapshot, string> Limit(int length) => snapshot =>
        snapshot.Tabs.Any(t => t.Text?.Length > length) ? throw new ArgumentException("The JSON value is too large.") : JsonSerializer.Serialize(snapshot);

    private static DocumentTab Untitled(string text)
    {
        var tab = new DocumentTab();
        tab.Editor.Text = text;
        tab.IsDirty = true;
        return tab;
    }

    private static SessionTab Edited(string text) => new() { Text = text };

    private static SessionSnapshot Session(params SessionTab[] tabs) => new() { SavedUtc = DateTime.UtcNow, Tabs = tabs.ToList() };

    private static List<SessionTab> Stored(string path) => JsonSerializer.Deserialize<SessionSnapshot>(File.ReadAllText(path))!.Tabs;

    /// <summary>A disk that refuses the first move that puts a session in place.</summary>
    private sealed class MoveFailsOnce : FileOps
    {
        private bool _failed;

        public override void Move(string source, string target, bool overwrite)
        {
            if (!_failed)
            {
                _failed = true;
                throw new IOException("The disk refused.");
            }
            base.Move(source, target, overwrite);
        }
    }

    /// <summary>A write that fails as a full disk does.</summary>
    private sealed class FullDisk : FileOps
    {
        public override FileStream Create(string path) =>
            throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
    }

    /// <summary>A disk that refuses to put a new session file in place, as the file of a tab left out is.</summary>
    private sealed class KeptFilesFail : FileOps
    {
        public override void Move(string source, string target, bool overwrite)
        {
            if (!overwrite)
                throw new IOException("The disk refused.");
            base.Move(source, target, overwrite);
        }
    }
}

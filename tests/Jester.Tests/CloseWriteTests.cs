using System.IO;
using System.Text.Json;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Closing asks about the tabs the session left out only after it was written. Once at least one question was asked and
/// every one answered, the session is written once more: a tab saved by a Yes comes back as a saved file, one answered No
/// without its unsaved text, and a Cancel or no question at all writes nothing because of the answers.
/// </summary>
public class CloseWriteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    private string Sessions => Path.Combine(_dir, "sessions");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ATabSavedAtClosingComesBackAsASavedFile() => StaThread.Run(() =>
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "large.txt");
        var small = Untitled("small");
        var large = Untitled("far too large for it");
        var docs = new List<DocumentTab> { small, large };
        using (var store = new SessionStore(Sessions, FileOps.Real, Limit(10)))
        {
            var write = First(store, docs);
            Assert.Same(large, Assert.Single(write.LeftOut));

            Assert.True(MainWindow.ConfirmNotKept(store, docs, 0, null, write, tab => SavedTo(tab, path), new CloseAnswers(), out _));
        }

        var next = Restored();
        Assert.Equal(2, next.Tabs.Count);
        Assert.Contains(next.Tabs, t => t.Path == path && t.Text is null);
        Assert.Contains(next.Tabs, t => t.Path is null && t.Text == "small");
    });

    [Fact]
    public void ATabAnsweredNoComesBackWithoutItsTextAsASavedFileWhileItsFileIsThere() => StaThread.Run(() =>
    {
        Directory.CreateDirectory(_dir);
        string there = Path.Combine(_dir, "there.txt");
        File.WriteAllText(there, "on disk");
        string gone = Path.Combine(_dir, "gone.txt");
        var small = Untitled("small");
        var untitled = Untitled("untitled, too large");
        var onFile = OnFile(there, "edits, too large to keep");
        var onGone = OnFile(gone, "edits to a file that is gone");
        var docs = new List<DocumentTab> { small, untitled, onFile, onGone };
        using (var store = new SessionStore(Sessions, FileOps.Real, Limit(10)))
        {
            var write = First(store, docs);
            Assert.Equal(3, write.LeftOut.Count);

            Assert.True(MainWindow.ConfirmNotKept(store, docs, 0, null, write,
                tab => (CloseAnswer.No, ReferenceEquals(tab, onGone) ? CloseAsk.SaveAgain : CloseAsk.SaveChanges), new CloseAnswers(), out _));
        }

        var next = Restored();
        Assert.Equal(2, next.Tabs.Count);
        Assert.Contains(next.Tabs, t => t.Path is null && t.Text == "small");
        Assert.Contains(next.Tabs, t => t.Path == there && t.Text is null);
    });

    [Fact]
    public void AnEncodingTurnedDownWithTheTextIsNotKeptForTheFile() => StaThread.Run(() =>
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "plain.txt");
        File.WriteAllText(path, "plain text");
        var tab = OnFile(path, "far too large for it");
        Assert.True(MainWindow.SetEncoding(tab, "utf-16le"));
        var docs = new List<DocumentTab> { tab };
        using (var store = new SessionStore(Sessions, FileOps.Real, Limit(10)))
        {
            var write = First(store, docs);
            Assert.True(MainWindow.ConfirmNotKept(store, docs, 0, null, write, _ => (CloseAnswer.No, CloseAsk.SaveChanges), new CloseAnswers(), out _));
        }

        var stored = Assert.Single(Restored().Tabs);
        Assert.Equal(path, stored.Path);
        Assert.Null(SessionState.KeptEncoding(stored, DiskStamp.Of(path)));
    });

    [Fact]
    public void ACancelAfterAYesWritesNothingBecauseOfTheAnswers() => StaThread.Run(() =>
    {
        Directory.CreateDirectory(_dir);
        var small = Untitled("small");
        var first = Untitled("the first, too large");
        var second = Untitled("the second, too large");
        var docs = new List<DocumentTab> { small, first, second };
        using var store = new SessionStore(Sessions, FileOps.Real, Limit(10));
        var write = First(store, docs);
        byte[] before = File.ReadAllBytes(store.Path);

        Assert.False(MainWindow.ConfirmNotKept(store, docs, 0, null, write,
            tab => ReferenceEquals(tab, first) ? SavedTo(tab, Path.Combine(_dir, "first.txt")) : (CloseAnswer.Cancel, CloseAsk.SaveChanges), new CloseAnswers(), out var again));

        Assert.Null(again);
        Assert.Equal(before, File.ReadAllBytes(store.Path));
    });

    [Fact]
    public void WhenTheSecondWriteFailsTheWindowClosesAllTheSameAndTheSmallTabComesBack() => StaThread.Run(() =>
    {
        Directory.CreateDirectory(_dir);
        var files = new Refusing();
        var small = Untitled("small");
        var large = Untitled("far too large for it");
        var docs = new List<DocumentTab> { small, large };
        using (var store = new SessionStore(Sessions, files, Limit(10)))
        {
            var write = First(store, docs);
            files.Refuse = true;

            Assert.True(MainWindow.ConfirmNotKept(store, docs, 0, null, write, tab => SavedTo(tab, Path.Combine(_dir, "large.txt")), new CloseAnswers(), out var again));
            Assert.False(again!.Value.Write.Written);
        }

        Assert.Contains(Restored().Tabs, t => t.Text == "small");
    });

    [Fact]
    public void WithoutAQuestionThereIsNoSecondWrite() => StaThread.Run(() =>
    {
        var files = new Refusing();
        var tab = Untitled("small");
        using var store = new SessionStore(Sessions, files, Limit(10));
        var write = First(store, [tab]);
        int moves = files.Moves;

        Assert.True(MainWindow.ConfirmNotKept(store, [tab], 0, null, write, _ => throw new InvalidOperationException("No question."), new CloseAnswers(), out var again));

        Assert.Null(again);
        Assert.Equal(moves, files.Moves);
    });

    // As the window answers Yes: the text is saved to the file, and the tab is a saved one from then on.
    private static (CloseAnswer, CloseAsk) SavedTo(DocumentTab tab, string path)
    {
        File.WriteAllText(path, tab.Editor.Text);
        tab.FilePath = path;
        tab.Disk = DiskStamp.Of(path);
        tab.IsDirty = false;
        return (CloseAnswer.Yes, CloseAsk.SaveChanges);
    }

    private static SessionWrite First(SessionStore store, List<DocumentTab> docs)
    {
        var write = store.Write(MainWindow.CaptureSession(docs, 0, DateTime.UtcNow, null, out var keys), store.NextSequence(), keys);
        Assert.True(write.Written);
        return write;
    }

    private SessionSnapshot Restored()
    {
        using var next = new SessionStore(Sessions);
        return SessionState.Merge(next.ClaimOrphans());
    }

    private static Func<SessionSnapshot, string> Limit(int length) => snapshot =>
        snapshot.Tabs.Any(t => t.Text?.Length > length) ? throw new ArgumentException("The JSON value is too large.") : JsonSerializer.Serialize(snapshot);

    private static DocumentTab Untitled(string text)
    {
        var tab = new DocumentTab();
        tab.Editor.Text = text;
        tab.IsDirty = true;
        return tab;
    }

    private static DocumentTab OnFile(string path, string text)
    {
        var tab = new DocumentTab { FilePath = path, Disk = DiskStamp.Of(path) };
        tab.Editor.Text = text;
        tab.IsDirty = true;
        return tab;
    }

    /// <summary>A disk that counts the moves that put a session in place, and refuses them once told to.</summary>
    private sealed class Refusing : FileOps
    {
        public bool Refuse { get; set; }
        public int Moves { get; private set; }

        public override void Move(string source, string target, bool overwrite)
        {
            if (Refuse)
                throw new IOException("The disk refused.");
            Moves++;
            base.Move(source, target, overwrite);
        }
    }
}

using System.IO;
using System.Text.Json;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A reload moves unsaved text to a new tab while a session write captured before it may still wait. Such a write
/// follows the moves made after it was captured, in their order: the last stored version, the file of its own and
/// the answer that names the tabs left out are those of the tab that holds the text now.
/// </summary>
public class SessionMoveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AWriteCapturedBeforeAReloadKeepsTheLastVersionUnderTheNewTab() => StaThread.Run(() =>
    {
        var tab = Edited("v1");
        var copy = new DocumentTab();
        using (var store = new SessionStore(_dir, FileOps.Real, Limit(10)))
        {
            Assert.True(Write(store, [tab]).Written);
            tab.Editor.Text = "v2, too large to keep";
            var snapshot = MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out var keys);
            long sequence = store.NextSequence();
            Reloaded(tab, copy);
            store.Moved(tab, copy, store.NextSequence());

            var write = store.Write(snapshot, sequence, keys);

            Assert.True(write.Written);
            Assert.Same(copy, Assert.Single(write.LeftOut));
            // A crash: nobody answered for the moved text.
        }

        Assert.Equal(["v1"], Texts());
    });

    [Fact]
    public void AWriteCapturedAfterTheMoveMeansTheOldTab() => StaThread.Run(() =>
    {
        var tab = Edited("v1");
        var copy = new DocumentTab();
        using (var store = new SessionStore(_dir, FileOps.Real, Limit(10)))
        {
            Assert.True(Write(store, [tab]).Written);
            tab.Editor.Text = "v2, too large to keep";
            Reloaded(tab, copy);
            store.Moved(tab, copy, store.NextSequence());
            tab.Editor.Text = "typed after the reload, too large";
            tab.IsDirty = true;

            var write = Write(store, [tab, copy]);

            Assert.Equal(new object[] { tab, copy }, write.LeftOut);
        }

        Assert.Equal(["v1"], Texts());
    });

    [Fact]
    public void TwoMovesOfOneTabEachWithAWriteCapturedBeforeItAreFollowedInTheirOrder() => StaThread.Run(() =>
    {
        var tab = Edited("v1");
        var first = new DocumentTab();
        var second = new DocumentTab();
        using (var store = new SessionStore(_dir, FileOps.Real, Limit(10)))
        {
            Assert.True(Write(store, [tab]).Written);
            tab.Editor.Text = "v2, too large to keep";
            var before = MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out var beforeKeys);
            long beforeSequence = store.NextSequence();
            Reloaded(tab, first);
            store.Moved(tab, first, store.NextSequence());
            tab.Editor.Text = "w1";
            tab.IsDirty = true;
            var between = MainWindow.CaptureSession([tab, first], 0, DateTime.UtcNow, null, out var betweenKeys);
            long betweenSequence = store.NextSequence();
            Reloaded(tab, second);
            store.Moved(tab, second, store.NextSequence());

            Assert.Same(first, Assert.Single(store.Write(before, beforeSequence, beforeKeys).LeftOut));
            Assert.Same(first, Assert.Single(store.Write(between, betweenSequence, betweenKeys).LeftOut));
            // A crash.
        }

        Assert.Equal(["v1", "w1"], Texts());
    });

    [Fact]
    public void AWriteCapturedBeforeTheMoveThatKeepsTheTextLeavesItOnTheDiskOnce() => StaThread.Run(() =>
    {
        var tab = Edited("v1");
        var copy = new DocumentTab();
        using (var store = new SessionStore(_dir, FileOps.Real, Limit(10)))
        {
            Assert.True(Write(store, [tab]).Written);
            tab.Editor.Text = "v2, too large to keep";
            Assert.Same(tab, Assert.Single(Write(store, [tab]).LeftOut));
            // Undone back to the version its own file holds.
            tab.Editor.Text = "v1";
            var snapshot = MainWindow.CaptureSession([tab], 0, DateTime.UtcNow, null, out var keys);
            long sequence = store.NextSequence();
            Reloaded(tab, copy);
            store.Moved(tab, copy, store.NextSequence());

            Assert.Empty(store.Write(snapshot, sequence, keys).LeftOut);
        }

        Assert.Equal(["v1"], Texts());
    });

    // As a reload does: the unsaved text goes to the new tab, the old one holds the file's text.
    private static void Reloaded(DocumentTab tab, DocumentTab copy)
    {
        copy.Editor.Text = tab.Editor.Text;
        copy.IsDirty = true;
        tab.Editor.Text = "disk";
        tab.IsDirty = false;
    }

    private static SessionWrite Write(SessionStore store, List<DocumentTab> docs) =>
        store.Write(MainWindow.CaptureSession(docs, 0, DateTime.UtcNow, null, out var keys), store.NextSequence(), keys);

    // Every unsaved text a window that starts now would get back.
    private List<string?> Texts()
    {
        using var next = new SessionStore(_dir);
        return SessionState.Merge(next.ClaimOrphans()).Tabs.Where(t => t.Text is not null).Select(t => t.Text).Order().ToList();
    }

    private static Func<SessionSnapshot, string> Limit(int length) => snapshot =>
        snapshot.Tabs.Any(t => t.Text?.Length > length) ? throw new ArgumentException("The JSON value is too large.") : JsonSerializer.Serialize(snapshot);

    private static DocumentTab Edited(string text)
    {
        var tab = new DocumentTab { FilePath = Path.Combine(Path.GetTempPath(), "jester_moved.txt") };
        tab.Editor.Text = text;
        tab.IsDirty = true;
        return tab;
    }
}

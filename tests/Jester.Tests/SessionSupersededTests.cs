using System.IO;
using System.Text.Json;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A session file that may go but cannot be deleted does not come back again and again: the session names its id, a start
/// that reads that session whole does not take its tabs again and carries the name on while the file is there.
/// </summary>
public class SessionSupersededTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ATakenSessionThatCannotBeDeletedBringsItsTabBackOnceOverTwoFurtherStarts() => StaThread.Run(() =>
    {
        using (var first = new SessionStore(_dir))
            Assert.True(first.Write(Session("untitled text"), first.NextSequence()));

        var refusing = new RefusingDeletes();
        for (int start = 0; start < 2; start++)
        {
            using var store = new SessionStore(_dir, refusing);
            var opened = Restored(store);
            Assert.Equal(["untitled text"], opened.Select(t => t.Editor.Text));
            Assert.True(Write(store, opened).Written);
        }

        using var last = new SessionStore(_dir, refusing);
        Assert.Equal(["untitled text"], Restored(last).Select(t => t.Editor.Text));
    });

    [Fact]
    public void WhenTheNamingSessionIsDamagedTheTabComesBackRatherThanBeingLost() => StaThread.Run(() =>
    {
        using (var first = new SessionStore(_dir))
            Assert.True(first.Write(Session("untitled text"), first.NextSequence()));
        string naming;
        using (var second = new SessionStore(_dir, new RefusingDeletes()))
        {
            var opened = Restored(second);
            // Typed on, so that the text the naming session holds is not the one the taken session holds.
            opened[0].Editor.Text = "typed on";
            Assert.True(Write(second, opened).Written);
            naming = second.Path;
        }
        byte[] bytes = File.ReadAllBytes(naming);
        File.WriteAllBytes(naming, bytes[..(bytes.Length / 2)]);

        using var third = new SessionStore(_dir);
        Assert.Contains("untitled text", Restored(third).Select(t => t.Editor.Text));
    });

    [Fact]
    public void TheOwnFileOfATabAnsweredNoThatCannotBeDeletedStaysAway() => StaThread.Run(() =>
    {
        var refusing = new RefusingDeletes();
        var small = Untitled("small");
        var large = Untitled("v1");
        var docs = new List<DocumentTab> { small, large };
        using (var store = new SessionStore(_dir, refusing, Limit(10)))
        {
            Assert.True(Write(store, docs).Written);
            large.Editor.Text = "v2, too large to keep";
            var write = Write(store, docs);
            Assert.Same(large, Assert.Single(write.LeftOut));
            Assert.Equal(2, Directory.GetFiles(_dir, "*.json").Length);

            Assert.True(MainWindow.ConfirmNotKept(store, docs, 0, null, write, _ => (CloseAnswer.No, CloseAsk.SaveChanges), new CloseAnswers(), out _));
        }
        Assert.Equal(2, Directory.GetFiles(_dir, "*.json").Length);

        using var next = new SessionStore(_dir);
        Assert.Equal(["small"], Restored(next).Select(t => t.Editor.Text));
    });

    [Fact]
    public void TheOwnFileOfATabStoredAgainIsNamedByThatWrite() => StaThread.Run(() =>
    {
        var refusing = new RefusingDeletes();
        var tab = Untitled("v1");
        using (var store = new SessionStore(_dir, refusing, Limit(10)))
        {
            Assert.True(Write(store, [tab]).Written);
            tab.Editor.Text = "v2, too large to keep";
            Assert.Same(tab, Assert.Single(Write(store, [tab]).LeftOut));
            tab.Editor.Text = "v3";
            Assert.Empty(Write(store, [tab]).LeftOut);
        }

        using var next = new SessionStore(_dir);
        Assert.Equal(["v3"], Restored(next).Select(t => t.Editor.Text));
    });

    [Fact]
    public void ANamedSessionThatIsHeldAtAStartIsNamedOnUntilItGoes() => StaThread.Run(() =>
    {
        using (var first = new SessionStore(_dir))
            Assert.True(first.Write(Session("untitled text"), first.NextSequence()));
        string taken = Assert.Single(Directory.GetFiles(_dir, "*.json"));
        using (var second = new SessionStore(_dir, new RefusingDeletes()))
            Assert.True(Write(second, Restored(second)).Written);

        using (new FileStream(taken, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using var third = new SessionStore(_dir);
            var opened = Restored(third);
            Assert.Equal(["untitled text"], opened.Select(t => t.Editor.Text));
            Assert.True(Write(third, opened).Written);
        }

        using var fourth = new SessionStore(_dir);
        Assert.Equal(["untitled text"], Restored(fourth).Select(t => t.Editor.Text));
    });

    [Fact]
    public void ASessionWithoutTheNamesReadsAsBefore()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json"), """{ "Tabs": [{ "Text": "old" }] }""");

        using var store = new SessionStore(_dir);
        var claimed = Assert.Single(store.ClaimOrphans());

        Assert.Null(claimed.Superseded);
        Assert.Equal("old", Assert.Single(claimed.Tabs).Text);
    }

    private static SessionWrite Write(SessionStore store, List<DocumentTab> docs) =>
        store.Write(MainWindow.CaptureSession(docs, 0, DateTime.UtcNow, null, out var keys), store.NextSequence(), keys);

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

    private static SessionSnapshot Session(string text) => new() { SavedUtc = DateTime.UtcNow, Tabs = { new SessionTab { Text = text } } };

    private static Func<SessionSnapshot, string> Limit(int length) => snapshot =>
        snapshot.Tabs.Any(t => t.Text?.Length > length) ? throw new ArgumentException("The JSON value is too large.") : JsonSerializer.Serialize(snapshot);

    private static DocumentTab Untitled(string text)
    {
        var tab = new DocumentTab();
        tab.Editor.Text = text;
        tab.IsDirty = true;
        return tab;
    }

    /// <summary>A disk that refuses to delete a session file, as Windows does while another program holds it.</summary>
    private sealed class RefusingDeletes : FileOps
    {
        public override void Delete(string path)
        {
            if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new IOException("The file is in use.");
            base.Delete(path);
        }
    }
}

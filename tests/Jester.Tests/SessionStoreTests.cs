using System.IO;
using System.Text.Json;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// The session files on disk. Each window writes only its own file, a window that
/// is still running keeps its session, and one that is gone hands its tabs to the
/// next window that starts, without a moment where they exist nowhere.
/// </summary>
public class SessionStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static SessionSnapshot Session(string text) => new()
    {
        SavedUtc = DateTime.UtcNow,
        Tabs = { new SessionTab { Text = text } },
    };

    private static bool Write(SessionStore store, SessionSnapshot snapshot) => store.Write(snapshot, store.NextSequence());

    [Fact]
    public void AFreshInstallHasNoSessions()
    {
        using var store = new SessionStore(_dir);

        Assert.False(store.HadSessions);
        Assert.Empty(store.ClaimOrphans());
    }

    [Fact]
    public void AClosedWindowsSessionComesBackInTheNextOne()
    {
        using (var first = new SessionStore(_dir))
            Assert.True(Write(first, Session("keep me")));

        using var second = new SessionStore(_dir);
        var claimed = second.ClaimOrphans();

        Assert.True(second.HadSessions);
        Assert.Equal("keep me", Assert.Single(Assert.Single(claimed).Tabs).Text);
    }

    [Fact]
    public void ARunningWindowKeepsItsSession()
    {
        using var first = new SessionStore(_dir);
        Assert.True(Write(first, Session("mine")));

        using var second = new SessionStore(_dir);

        Assert.Empty(second.ClaimOrphans());
    }

    [Fact]
    public void TwoWindowsWriteTwoFiles()
    {
        using var first = new SessionStore(_dir);
        using var second = new SessionStore(_dir);

        Assert.True(Write(first, Session("one")));
        Assert.True(Write(second, Session("two")));

        Assert.NotEqual(first.Path, second.Path);
        Assert.Equal(2, Directory.GetFiles(_dir, "*.json").Length);
    }

    [Fact]
    public void AClaimedSessionStaysOnDiskUntilTheNewSessionIsWritten()
    {
        using (var first = new SessionStore(_dir))
            Write(first, Session("old"));
        string oldPath = Directory.GetFiles(_dir, "*.json").Single();

        using var second = new SessionStore(_dir);
        second.ClaimOrphans();
        Assert.True(File.Exists(oldPath));

        Assert.True(Write(second, Session("old")));
        Assert.False(File.Exists(oldPath));
        Assert.Equal(second.Path, Directory.GetFiles(_dir, "*.json").Single());
    }

    [Fact]
    public void TwoWindowsStartingTogetherDoNotBothTakeTheSameSession()
    {
        using (var first = new SessionStore(_dir))
            Write(first, Session("once"));

        using var second = new SessionStore(_dir);
        using var third = new SessionStore(_dir);

        Assert.Single(second.ClaimOrphans());
        Assert.Empty(third.ClaimOrphans());
    }

    [Fact]
    public void ATakenSessionThatCannotBeDeletedYetStaysTakenAndGoesOnTheNextWrite()
    {
        using (var first = new SessionStore(_dir))
            Write(first, Session("once"));
        string oldPath = Directory.GetFiles(_dir, "*.json").Single();

        using var second = new SessionStore(_dir);
        second.ClaimOrphans();
        using (new FileStream(oldPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.True(Write(second, Session("once")));

        using (var third = new SessionStore(_dir))
            Assert.Empty(third.ClaimOrphans());

        Assert.True(Write(second, Session("once")));
        Assert.False(File.Exists(oldPath));
    }

    [Fact]
    public void ATakenSessionThatCouldNotBeDeletedGoesWhenTheWindowCloses()
    {
        using (var first = new SessionStore(_dir))
            Write(first, Session("once"));
        string oldPath = Directory.GetFiles(_dir, "*.json").Single();

        var second = new SessionStore(_dir);
        second.ClaimOrphans();
        using (new FileStream(oldPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.True(Write(second, Session("once")));
        second.Dispose();

        Assert.False(File.Exists(oldPath));
    }

    [Fact]
    public void AWindowClosedBeforeItsFirstWriteLeavesTheTakenSessions()
    {
        using (var first = new SessionStore(_dir))
            Write(first, Session("once"));

        using (var second = new SessionStore(_dir))
            Assert.Single(second.ClaimOrphans());

        using var third = new SessionStore(_dir);
        Assert.Equal("once", Assert.Single(Assert.Single(third.ClaimOrphans()).Tabs).Text);
    }

    [Fact]
    public void ASessionThatCannotBeReadIsLeftAlone()
    {
        Directory.CreateDirectory(_dir);
        string bad = Path.Combine(_dir, "broken.json");
        File.WriteAllText(bad, "{ not json");

        using var store = new SessionStore(_dir);
        Assert.Empty(store.ClaimOrphans());
        Write(store, Session("x"));

        // Kept out of the way of the next start, with its bytes as they were.
        Assert.True(File.Exists(bad + ".unreadable"));
        Assert.Equal("{ not json", File.ReadAllText(bad + ".unreadable"));
    }

    private void WriteSessionFile(string json)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json"), json);
    }

    [Fact]
    public void ANullTabListComesBackAsNoTabsAndIsGoneAfterTheNextWrite()
    {
        WriteSessionFile("""{ "SavedUtc": "2026-10-01T12:00:00Z", "ActiveTab": 0, "Tabs": null }""");

        using var store = new SessionStore(_dir);
        var merged = SessionState.Merge(store.ClaimOrphans());

        Assert.Empty(merged.Tabs);
        Assert.True(Write(store, merged));
        Assert.Equal(store.Path, Directory.GetFiles(_dir, "*.json").Single());
    }

    [Fact]
    public void ANullTabComesBackAsNoTab()
    {
        WriteSessionFile("""{ "Tabs": [null] }""");

        using var store = new SessionStore(_dir);
        var merged = SessionState.Merge(store.ClaimOrphans());

        Assert.Empty(merged.Tabs);
    }

    [Fact]
    public void ANullTabBesideARealOneKeepsTheRealTabActive()
    {
        WriteSessionFile("""{ "ActiveTab": 2, "Tabs": [{ "Text": "first" }, null, { "Text": "keep me" }] }""");

        using var store = new SessionStore(_dir);
        var merged = SessionState.Merge(store.ClaimOrphans());

        Assert.Equal(new[] { "first", "keep me" }, merged.Tabs.Select(t => t.Text));
        Assert.Equal(1, merged.ActiveTab);
    }

    [Fact]
    public void AnOlderSnapshotNeverOverwritesANewerOne()
    {
        using var store = new SessionStore(_dir);
        long older = store.NextSequence();
        long newer = store.NextSequence();

        Assert.True(store.Write(Session("newer"), newer));
        Assert.True(store.Write(Session("older"), older));

        Assert.Contains("newer", File.ReadAllText(store.Path));
    }

    [Fact]
    public void AWriteLeavesNoTempFiles()
    {
        using var store = new SessionStore(_dir);
        Write(store, Session("a"));
        Write(store, Session("b"));

        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void KeepsTheTextExactly()
    {
        const string text = "caf\u00E9 \U0001F600\r\nline\ttwo\rthree\n\"quoted\"";
        using (var first = new SessionStore(_dir))
            Write(first, Session(text));

        using var second = new SessionStore(_dir);

        Assert.Equal(text, second.ClaimOrphans().Single().Tabs.Single().Text);
    }

    [Fact]
    public void KeepsHalfASurrogatePairExactly()
    {
        // Half a pair, as a paste can bring: alone, at the end, twice and in the wrong order, beside a whole pair and escapes.
        const string text = "half \uD800 pair \uDC00\U0001F600 \\u \"q\"\r\n\t\u0001\uDC00\uD800\uD83D\uD83D";
        const string path = "C:\\notes\\half\uDC00.txt";
        var session = Session(text);
        session.Tabs.Add(new SessionTab { Path = path });
        using (var first = new SessionStore(_dir))
            Assert.True(Write(first, session));

        using var second = new SessionStore(_dir);
        var tabs = second.ClaimOrphans().Single().Tabs;

        Assert.Equal(text, tabs[0].Text);
        Assert.Equal(path, tabs[1].Path);
    }

    [Fact]
    public void ATextThatIsNotUtf8IsStillDamage()
    {
        Directory.CreateDirectory(_dir);
        string file = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllBytes(file, [.. "{\"Format\":1,\"Tabs\":[{\"Text\":\"a"u8, 0xFF, 0xFE, .. "b\"}]}"u8]);

        using var store = new SessionStore(_dir);

        Assert.Empty(store.ClaimOrphans());
        Assert.Equal(UnreadKind.Damaged, Assert.Single(store.Unread).Kind);
    }

    [Fact]
    public void KeepsTheLengthOfTheDiskStampButNotItsTime()
    {
        var stamp = new DiskStamp(638_000_000_000_000_000, 42);
        using (var first = new SessionStore(_dir))
        {
            var snapshot = Session("x");
            snapshot.Tabs[0].Path = @"C:\notes.txt";
            snapshot.Tabs[0].Disk = stamp;
            Write(first, snapshot);
        }

        using var second = new SessionStore(_dir);

        Assert.Equal(stamp.WithoutTime(), second.ClaimOrphans().Single().Tabs.Single().Disk);
    }

    [Fact]
    public void AnEmptySessionsFolderIsNoSession()
    {
        Directory.CreateDirectory(_dir);

        using var store = new SessionStore(_dir);

        Assert.False(store.HadSessions);
    }

    [Fact]
    public void TheFolderIsMadeWhenTheSessionIsFirstWritten()
    {
        Directory.CreateDirectory(_dir);
        string blocked = Path.Combine(_dir, "sessions");
        File.WriteAllText(blocked, "a file where the folder belongs");
        using var store = new SessionStore(blocked);
        Assert.False(Write(store, Session("one")));

        File.Delete(blocked);

        Assert.True(Write(store, Session("two")));
        Assert.Equal("two", JsonSerializer.Deserialize<SessionSnapshot>(File.ReadAllText(store.Path))!.Tabs.Single().Text);
    }

    [Fact]
    public void ASessionThatDoesNotReadBackNeverReplacesTheStoredOne()
    {
        using var store = new SessionStore(_dir);
        Assert.True(Write(store, Session("kept")));
        using var broken = new SessionStore(_dir, FileOps.Real, serialize: _ => "{ \"Tabs\": [");

        Assert.False(Write(broken, Session("lost")));

        Assert.False(File.Exists(broken.Path));
        Assert.Equal("kept", Assert.Single(SessionStore.Read(File.ReadAllBytes(store.Path), out _)!.Tabs).Text);
    }

    [Fact]
    public void ASessionFileWithAUtf8MarkStillReads()
    {
        byte[] json = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Session("marked")));

        var read = SessionStore.Read([0xEF, 0xBB, 0xBF, .. json], out int? format);

        Assert.Equal(SessionSnapshot.CurrentFormat, format);
        Assert.Equal("marked", Assert.Single(read!.Tabs).Text);
    }

    [Fact]
    public void AWriteCapturedBeforeTheAnswersAtClosingDoesNotRunAfterThem()
    {
        using var store = new SessionStore(_dir);
        long early = store.NextSequence();
        long closing = store.NextSequence();

        store.Abandon(closing);

        Assert.False(store.Write(Session("turned down"), early));
        Assert.False(File.Exists(store.Path));
    }

    [Fact]
    public void AfterTheAnswersTheOwnSessionGoesOnlyWhenEveryTextInItWasAnsweredFor()
    {
        var answered = new object();
        var open = new object();
        using var store = new SessionStore(_dir);
        Assert.True(store.Write(Session("one"), store.NextSequence(), [answered]).Written);
        store.Answered([answered]);
        store.Abandon(store.NextSequence());
        Assert.False(File.Exists(store.Path));

        using var other = new SessionStore(Path.Combine(_dir, "other"));
        Assert.True(other.Write(Session("two"), other.NextSequence(), [open]).Written);
        other.Abandon(other.NextSequence());
        Assert.True(File.Exists(other.Path));
    }
}

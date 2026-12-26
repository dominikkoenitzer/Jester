using System.IO;
using System.Text.Json;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A write that was cut off leaves nothing behind and loses nothing: of a session and its temp files, the whole one with
/// the higher write number is taken over, the texts it left out come from the other, and every file of the id goes after
/// the first good write of the window that took it over, never while another window holds its lock.
/// </summary>
public class SessionTempTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ACutTempFileBesideASessionIsGoneAfterTheFirstWrite()
    {
        string id = Id();
        File.WriteAllText(Session(id), Json(3, DateTime.UtcNow, "whole"));
        string temp = Temp(id);
        File.WriteAllText(temp, Json(4, DateTime.UtcNow, "cut off")[..20]);

        using var store = new SessionStore(_dir);
        Assert.Equal(["whole"], Texts(store.ClaimOrphans()));
        Assert.True(File.Exists(temp));

        Assert.True(store.Write(Snapshot("whole"), store.NextSequence()));

        Assert.False(File.Exists(temp));
        Assert.False(File.Exists(Session(id)));
    }

    [Fact]
    public void OnlyAWholeTempFileIsASessionWhoseTabsComeBack()
    {
        string id = Id();
        File.WriteAllText(Temp(id), Json(4, DateTime.UtcNow, "only in the temp file"));

        using var store = new SessionStore(_dir);
        var claimed = store.ClaimOrphans();

        Assert.False(MainWindow.OpensSavedFiles(store.HadSessions, claimed.Count, store.Unread.Count, store.Running));
        Assert.Equal(["only in the temp file"], Texts(claimed));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-60)]
    public void AWholeTempFileNewerThanTheSessionIsTakenOverAlsoWithTheClockSetBack(int minutes)
    {
        string id = Id();
        var now = DateTime.UtcNow;
        File.WriteAllText(Session(id), Json(3, now, "older"));
        File.WriteAllText(Temp(id), Json(4, now.AddMinutes(minutes), "newer"));

        using var store = new SessionStore(_dir);
        Assert.Equal(["newer"], Texts(store.ClaimOrphans()));
        Assert.True(store.Write(Snapshot("newer"), store.NextSequence()));

        Assert.Empty(Directory.GetFiles(_dir, id + "*"));
    }

    [Fact]
    public void ATextTheNewerOneLeftOutComesFromTheOlder()
    {
        string id = Id();
        var now = DateTime.UtcNow;
        File.WriteAllText(Session(id), Json(3, now, "kept", "left out of the newer"));
        File.WriteAllText(Temp(id), Json(4, now, ["kept"], [new LeftOutTab()]));

        using var store = new SessionStore(_dir);

        Assert.Equal(["kept", "left out of the newer"], Texts(store.ClaimOrphans()));
    }

    [Fact]
    public void ATextTheNewerOneLeftOutThatLiesWholeInItsOwnFileComesBackOnce()
    {
        string id = Id();
        string own = Id();
        var now = DateTime.UtcNow;
        File.WriteAllText(Session(id), Json(3, now, "kept", "left out of the newer"));
        File.WriteAllText(Temp(id), Json(4, now, ["kept"], [new LeftOutTab { Own = own }]));
        File.WriteAllText(Session(own), Json(4, now.AddTicks(-1), "left out of the newer"));

        using var store = new SessionStore(_dir);

        Assert.Equal(["kept", "left out of the newer"], Texts(store.ClaimOrphans()));
    }

    [Fact]
    public void WhenTheOwnFileHoldsAnotherTextBothComeBack()
    {
        string id = Id();
        string own = Id();
        var now = DateTime.UtcNow;
        File.WriteAllText(Session(id), Json(3, now, "kept", "older version"));
        File.WriteAllText(Temp(id), Json(4, now, ["kept"], [new LeftOutTab { Own = own }]));
        File.WriteAllText(Session(own), Json(4, now.AddTicks(-1), "stored version"));

        using var store = new SessionStore(_dir);

        Assert.Equal(["kept", "older version", "stored version"], Texts(store.ClaimOrphans()));
    }

    [Fact]
    public void WhileAnotherWindowHoldsTheLockTheTempFileStays()
    {
        string id = Id();
        string temp = Temp(id);
        File.WriteAllText(temp, Json(4, DateTime.UtcNow, "theirs"));

        using (new FileStream(Path.Combine(_dir, id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            using var store = new SessionStore(_dir);
            Assert.Empty(store.ClaimOrphans());
            Assert.True(store.Write(Snapshot("mine"), store.NextSequence()));
            Assert.True(File.Exists(temp));
        }
    }

    [Fact]
    public void WhenTheFirstWriteFailsEverythingStays()
    {
        string id = Id();
        File.WriteAllText(Session(id), Json(3, DateTime.UtcNow, "older"));
        string temp = Temp(id);
        File.WriteAllText(temp, Json(4, DateTime.UtcNow, "newer"));
        string cut = Temp(id);
        File.WriteAllText(cut, Json(5, DateTime.UtcNow, "cut off")[..20]);

        using var store = new SessionStore(_dir, new FailingMoves());
        Assert.Equal(["newer"], Texts(store.ClaimOrphans()));
        Assert.False(store.Write(Snapshot("newer"), store.NextSequence()));

        Assert.True(File.Exists(Session(id)));
        Assert.True(File.Exists(temp));
        Assert.True(File.Exists(cut));
    }

    [Fact]
    public void ACutTempFileWithNothingWholeBesideItIsKeptUnderAnotherNameAndNamed()
    {
        string id = Id();
        string temp = Temp(id);
        string cut = Json(4, DateTime.UtcNow, "the only copy")[..30];
        File.WriteAllText(temp, cut);

        using var store = new SessionStore(_dir);
        Assert.Empty(store.ClaimOrphans());

        var unread = Assert.Single(store.Unread);
        Assert.Equal(UnreadKind.Damaged, unread.Kind);
        Assert.Equal(cut, File.ReadAllText(unread.Path));
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public void WhenAnOlderFileOfTheIdCannotBeDeletedTheNewestStaysBesideIt()
    {
        string id = Id();
        File.WriteAllText(Session(id), Json(3, DateTime.UtcNow, "older"));
        string temp = Temp(id);
        File.WriteAllText(temp, Json(4, DateTime.UtcNow, "newer"));

        using (var store = new SessionStore(_dir, new RefusingDelete(Session(id))))
        {
            Assert.Equal(["newer"], Texts(store.ClaimOrphans()));
            Assert.True(store.Write(Snapshot("newer"), store.NextSequence()));
        }

        Assert.True(File.Exists(temp));
    }

    [Theory]
    [InlineData("""{ "Sequence": 4, "LeftOut": [null], "Tabs": [{ "Text": "newer" }] }""")]
    [InlineData("""{ "Sequence": 4, "LeftOut": [{ "Path": null }], "Tabs": [{ "Text": "newer" }] }""")]
    public void SessionsWrittenByHandDoNotStopTheStart(string newer)
    {
        string id = Id();
        File.WriteAllText(Session(id), """{ "Sequence": 3, "Tabs": [{ "Text": "older" }] }""");
        File.WriteAllText(Temp(id), newer);

        using var store = new SessionStore(_dir);

        Assert.Contains("newer", Texts(store.ClaimOrphans()));
    }

    [Fact]
    public void TheWriteNumberAndWhatWasLeftOutAreInTheSession() => StaThread.Run(() =>
    {
        Func<SessionSnapshot, string> limit = snapshot =>
            snapshot.Tabs.Any(t => t.Text?.Length > 10) ? throw new ArgumentException("Too large.") : JsonSerializer.Serialize(snapshot);
        var small = new DocumentTab();
        small.Editor.Text = "small";
        small.IsDirty = true;
        var large = new DocumentTab { FilePath = Path.Combine(_dir, "large.txt") };
        large.Editor.Text = "v1";
        large.IsDirty = true;
        using var store = new SessionStore(_dir, FileOps.Real, limit);
        long first = store.NextSequence();
        Assert.True(store.Write(MainWindow.CaptureSession([small, large], 0, DateTime.UtcNow, null, out var keys), first, keys).Written);
        large.Editor.Text = "v2, too large to keep";
        long second = store.NextSequence();
        Assert.Same(large, Assert.Single(store.Write(MainWindow.CaptureSession([small, large], 0, DateTime.UtcNow, null, out keys), second, keys).LeftOut));

        var written = JsonSerializer.Deserialize<SessionSnapshot>(File.ReadAllText(store.Path))!;
        Assert.Equal(second, written.Sequence);
        var left = Assert.Single(written.LeftOut!);
        Assert.Equal(large.FilePath, left.Path);
        string own = Path.Combine(_dir, left.Own + ".json");
        Assert.Equal("v1", Assert.Single(JsonSerializer.Deserialize<SessionSnapshot>(File.ReadAllText(own))!.Tabs).Text);
    });

    private string Id()
    {
        Directory.CreateDirectory(_dir);
        return Guid.NewGuid().ToString("N");
    }

    private string Session(string id) => Path.Combine(_dir, id + ".json");

    private string Temp(string id) => Path.Combine(_dir, id + ".json." + Guid.NewGuid().ToString("N") + ".tmp");

    private static string Json(long sequence, DateTime savedUtc, params string[] texts) => Json(sequence, savedUtc, texts, []);

    private static string Json(long sequence, DateTime savedUtc, string[] texts, List<LeftOutTab> leftOut) => JsonSerializer.Serialize(new SessionSnapshot
    {
        Sequence = sequence,
        SavedUtc = savedUtc,
        Tabs = texts.Select(t => new SessionTab { Text = t }).ToList(),
        LeftOut = leftOut,
    });

    private static SessionSnapshot Snapshot(string text) => new() { SavedUtc = DateTime.UtcNow, Tabs = { new SessionTab { Text = text } } };

    private static List<string?> Texts(List<SessionSnapshot> claimed) =>
        SessionState.Merge(claimed).Tabs.Select(t => t.Text).Order().ToList();

    /// <summary>A disk that refuses to delete one file, as Windows does while another program holds it.</summary>
    private sealed class RefusingDelete(string refused) : FileOps
    {
        public override void Delete(string path)
        {
            if (string.Equals(path, refused, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The file is in use.");
            base.Delete(path);
        }
    }

    /// <summary>A disk that refuses to put a session in place.</summary>
    private sealed class FailingMoves : FileOps
    {
        public override void Move(string source, string target, bool overwrite) => throw new IOException("The disk refused.");
    }
}

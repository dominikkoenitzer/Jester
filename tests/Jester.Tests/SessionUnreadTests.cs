using System.IO;
using System.Text.Json;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A session file that cannot be read is named, and kept: a damaged one under the name &lt;id&gt;.json.unreadable with its
/// bytes as they were, one from a newer Jester and one that cannot be opened just now as they are. When none of the stored
/// sessions could be read, the files listed in settings.json open, as on a first start.
/// </summary>
public class SessionUnreadTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ACutFileBesideAWholeOneIsKeptUnderANewNameWithItsBytesAndNamedOnce()
    {
        using (var first = new SessionStore(_dir))
            Assert.True(first.Write(Session("whole"), first.NextSequence()));
        var (cut, bytes) = CutFile();

        using (var second = new SessionStore(_dir))
        {
            Assert.Equal("whole", Assert.Single(Assert.Single(second.ClaimOrphans()).Tabs).Text);

            Assert.False(File.Exists(cut));
            Assert.Equal(bytes, File.ReadAllBytes(cut + ".unreadable"));
            var unread = Assert.Single(second.Unread);
            Assert.Equal(cut + ".unreadable", unread.Path);
            Assert.Equal($"A stored session could not be read, so it is kept as {Path.GetFileName(cut)}.unreadable in {_dir}.",
                MainWindow.UnreadMessage(second.Unread));
            Assert.False(MainWindow.OpensSavedFiles(second.HadSessions, 1, second.Unread.Count, second.Running));
            Assert.True(second.Write(Session("whole"), second.NextSequence()));
        }

        using var third = new SessionStore(_dir);
        Assert.Single(third.ClaimOrphans());
        Assert.Empty(third.Unread);
        Assert.Null(MainWindow.UnreadMessage(third.Unread));
    }

    [Fact]
    public void WhenOnlyACutFileIsThereTheFilesOfTheSettingsOpen()
    {
        var (cut, bytes) = CutFile();

        using var store = new SessionStore(_dir);
        Assert.True(store.HadSessions);
        Assert.Empty(store.ClaimOrphans());

        Assert.Equal(bytes, File.ReadAllBytes(cut + ".unreadable"));
        Assert.Equal(UnreadKind.Damaged, Assert.Single(store.Unread).Kind);
        Assert.True(MainWindow.OpensSavedFiles(store.HadSessions, 0, store.Unread.Count, store.Running));
    }

    [Theory]
    [InlineData("""{ "Format": 2, "SavedUtc": "2026-10-01T12:00:00Z", "ActiveTab": 0, "Tabs": [{ "Text": "newer" }] }""")]
    [InlineData("""{ "Format": 2, "Tabs": { "first": { "Body": "a tab list of another form" } } }""")]
    [InlineData("""{ "Format": "2", "Tabs": [{ "Text": "newer" }] }""")]
    [InlineData("""{ "Format": 2.5, "Tabs": [{ "Text": "newer" }] }""")]
    [InlineData("""{ "SavedUtc": "2026-10-01T12:00:00Z", "Format": 3000000000, "Tabs": [{ "Text": "newer" }] }""")]
    public void ASessionOfANewerFormatIsNotTakenOverRenamedOrDeletedAndIsNamed(string json)
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        byte[] bytes = File.ReadAllBytes(path);

        using var store = new SessionStore(_dir);
        Assert.Empty(store.ClaimOrphans());
        Assert.True(store.Write(Session("mine"), store.NextSequence()));

        Assert.Equal(bytes, File.ReadAllBytes(path));
        var unread = Assert.Single(store.Unread);
        Assert.Equal((path, UnreadKind.Newer), (unread.Path, unread.Kind));
        Assert.Equal($"A stored session, {Path.GetFileName(path)} in {_dir}, is from a newer version of Jester, so its tabs are not opened.",
            MainWindow.UnreadMessage(store.Unread));
    }

    [Theory]
    [InlineData("""{ "\uDC00": 0, "Tabs": [] }""")]
    [InlineData("""{ "Format": 1, "Tabs": [{ "Body": "a tab of another form" }] }""")]
    public void ASessionThatCannotBeMadeSenseOfIsKeptUnderAnotherName(string json)
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);

        using var store = new SessionStore(_dir);
        Assert.Empty(store.ClaimOrphans());

        Assert.Equal(json, File.ReadAllText(path + ".unreadable"));
        Assert.Equal(UnreadKind.Damaged, Assert.Single(store.Unread).Kind);
    }

    [Fact]
    public void ASessionInUtf16WithoutAFormatReadsAsBefore()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json"), """{ "Tabs": [{ "Text": "old" }] }""", System.Text.Encoding.Unicode);

        using var store = new SessionStore(_dir);

        Assert.Equal("old", Assert.Single(Assert.Single(store.ClaimOrphans()).Tabs).Text);
    }

    [Fact]
    public void BesideARunningWindowTheFilesOfTheSettingsDoNotOpenAgain()
    {
        using var running = new SessionStore(_dir);
        Assert.True(running.Write(Session("theirs"), running.NextSequence()));
        CutFile();

        using var store = new SessionStore(_dir);
        Assert.Empty(store.ClaimOrphans());

        Assert.Single(store.Unread);
        Assert.False(MainWindow.OpensSavedFiles(store.HadSessions, 0, store.Unread.Count, store.Running));
    }

    [Fact]
    public void ASessionWithoutAFormatIsOfTheFirstAndANewOneSaysSo()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json"), """{ "Tabs": [{ "Text": "old" }] }""");

        using var store = new SessionStore(_dir);
        var claimed = Assert.Single(store.ClaimOrphans());
        Assert.Equal(1, claimed.Format);
        Assert.True(store.Write(Session("old"), store.NextSequence()));

        Assert.Equal(1, JsonDocument.Parse(File.ReadAllText(store.Path)).RootElement.GetProperty("Format").GetInt32());
    }

    [Fact]
    public void AFileHeldByAnotherProgramIsLeftAsItIsAndComesBackLater()
    {
        using (var first = new SessionStore(_dir))
            Assert.True(first.Write(Session("held"), first.NextSequence()));
        string path = Assert.Single(Directory.GetFiles(_dir, "*.json"));
        byte[] bytes = File.ReadAllBytes(path);

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using var second = new SessionStore(_dir);
            Assert.Empty(second.ClaimOrphans());
            Assert.Equal(UnreadKind.Busy, Assert.Single(second.Unread).Kind);
        }

        Assert.Equal(bytes, File.ReadAllBytes(path));
        using var third = new SessionStore(_dir);
        Assert.Equal("held", Assert.Single(Assert.Single(third.ClaimOrphans()).Tabs).Text);
    }

    // A session file cut in half, as a disk that lost the end of it leaves it.
    private (string Path, byte[] Bytes) CutFile()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        byte[] whole = JsonSerializer.SerializeToUtf8Bytes(Session("cut in half, this text is lost"));
        byte[] half = whole[..(whole.Length / 2)];
        File.WriteAllBytes(path, half);
        return (path, half);
    }

    private static SessionSnapshot Session(string text) => new() { SavedUtc = DateTime.UtcNow, Tabs = { new SessionTab { Text = text } } };
}

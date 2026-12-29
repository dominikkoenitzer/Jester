using System.IO;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Sync programs and network drives change the time of a file alone. Only a change of the content
/// asks: at the same length the content is compared, by the tab's own text when it has no edits and
/// by a hash of the bytes last read or saved when it has.
/// </summary>
public class ContentChangeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public ContentChangeTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void TheTimeAloneChangedAsksNothingForACleanTab()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Touch(path);

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));

            Assert.Equal(DiskLook.Same, look);
            Assert.Equal(DiskStamp.Of(path), now);
            Assert.Equal(now, tab.Disk);
            Assert.False(tab.IsDirty);
        });
    }

    [Fact]
    public void TheTimeAloneChangedAsksNothingForATabWithEdits()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Edit(tab, "my words");
            Touch(path);

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));

            Assert.Equal(DiskLook.Same, look);
            Assert.Equal(now, tab.Disk);
            Assert.True(tab.IsDirty);
            Assert.Equal("my words", tab.Editor.Text);
        });
    }

    [Fact]
    public void OneByteChangedAtTheSameLengthAsks()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var clean = Open(path);
            var edited = Open(path);
            Edit(edited, "my words");
            Change(path, "wordz");

            Assert.All(MainWindow.RecheckFiles([clean, edited]), seen => Assert.Equal(DiskLook.Changed, seen.Look));
        });
    }

    [Fact]
    public void AnotherLengthIsAChangeWithoutReading()
    {
        string path = Write("a.txt", "words");
        var read = DiskStamp.Of(path);
        File.WriteAllText(path, "more words");

        Assert.Equal(DiskLook.Changed, MainWindow.StampLook(path, read).Look);
        Assert.Equal(DiskLook.Compare, MainWindow.StampLook(path, new DiskStamp(1, "more words".Length)).Look);
    }

    [Fact]
    public void TheSameTextInAnotherEncodingAsks()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "ab", Encoding.Unicode);

        StaThread.Run(() =>
        {
            var tab = Open(path);
            File.WriteAllText(path, "ab", Encoding.BigEndianUnicode);

            Assert.Equal(DiskLook.Changed, Assert.Single(MainWindow.RecheckFiles([tab])).Look);
        });
    }

    [Fact]
    public void ATabWithEditsAndNoHashAsks()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Edit(tab, "my words");
            tab.Hash = null;
            Touch(path);

            Assert.Equal(DiskLook.Changed, Assert.Single(MainWindow.RecheckFiles([tab])).Look);
        });
    }

    [WindowsFact]
    public void AFileAnotherProgramHoldsAsks()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Touch(path);
            using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            Assert.Equal(DiskLook.Changed, Assert.Single(MainWindow.RecheckFiles([tab])).Look);
        });
    }

    [Fact]
    public void ACleanTabWhoseSaveReplacedCharactersAsksNothingWhenOnlyTheTimeChanged()
    {
        string path = Path.Combine(_dir, "a.txt");

        StaThread.Run(() =>
        {
            var tab = new DocumentTab { Encoding = MainWindow.ReopenEncoding("windows-1252") };
            tab.Editor.Text = "a→b";
            MainWindow.WriteTab([tab], tab, path, FileOps.Real, replaceUnmappable: true);
            Touch(path);

            Assert.Equal(DiskLook.Same, Assert.Single(MainWindow.RecheckFiles([tab])).Look);
            Assert.False(tab.IsDirty);
        });
    }

    [Fact]
    public void ACleanTabReopenedWithoutTheMarkOfItsFileAsksNothingWhenOnlyTheTimeChanged()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "words", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        StaThread.Run(() =>
        {
            var stamp = DiskStamp.Of(path);
            var (text, encoding) = MainWindow.ReadFile(path, MainWindow.ReopenEncoding("utf-8"), out byte[] hash);
            var tab = new DocumentTab { FilePath = path, Encoding = encoding, Disk = stamp, Hash = hash };
            tab.Editor.Text = text;
            Touch(path);

            Assert.Equal(DiskLook.Same, Assert.Single(MainWindow.RecheckFiles([tab])).Look);
        });
    }

    [Fact]
    public void ASaveAfterATimeOnlyChangeGoesThrough()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Edit(tab, "my words");
            Touch(path);

            MainWindow.WriteTab([tab], tab, path, FileOps.Real);

            Assert.Equal("my words", File.ReadAllText(path));
            Assert.False(tab.IsDirty);
        });
    }

    [Fact]
    public void ASaveAfterAChangeOfTheContentStillAsks()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Edit(tab, "my words");
            Change(path, "wordz");

            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.Equal("wordz", File.ReadAllText(path));
        });
    }

    [Fact]
    public void AMarkedTabStillAsksWhenOnlyTheTimeChanged()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Edit(tab, "my words");
            tab.ChangedOnDisk = true;
            Touch(path);

            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.True(tab.ChangedOnDisk);
        });
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-8-bom")]
    [InlineData("utf-16be")]
    [InlineData("windows-1252")]
    public void TheHashOfASaveIsThatOfTheBytesWritten(string kind)
    {
        string path = Path.Combine(_dir, "a.txt");

        StaThread.Run(() =>
        {
            var tab = new DocumentTab { Encoding = MainWindow.ReopenEncoding(kind) };
            tab.Editor.Text = "Grüße\r\nzwei";

            MainWindow.WriteTab([tab], tab, path, FileOps.Real);

            Assert.Equal(MainWindow.HashOf(File.ReadAllBytes(path)), tab.Hash);
        });
    }

    [Fact]
    public void ARestoredTabWhoseTimeAloneChangedIsNotMarked()
    {
        string path = Write("a.txt", "words");
        MainWindow.ReadFile(path, out byte[] hash);
        var stored = new SessionTab { Path = path, Text = "my words", Disk = DiskStamp.Of(path), Hash = hash };
        Touch(path);

        StaThread.Run(() =>
        {
            var tab = new DocumentTab { FilePath = path };

            Assert.False(MainWindow.RestoredChanged(stored, tab));
            Assert.Equal(DiskStamp.Of(path), tab.Disk);
        });
    }

    [Fact]
    public void ARestoredTabWhoseContentChangedIsMarked()
    {
        string path = Write("a.txt", "words");
        MainWindow.ReadFile(path, out byte[] hash);
        var stored = new SessionTab { Path = path, Text = "my words", Disk = DiskStamp.Of(path), Hash = hash };
        Change(path, "wordz");

        StaThread.Run(() => Assert.True(MainWindow.RestoredChanged(stored, new DocumentTab { FilePath = path })));
    }

    [Fact]
    public void TheHashGoesIntoTheSessionWithAndWithoutUnsavedEditsAndComesBack()
    {
        var stored = SessionState.Capture(@"C:\a.txt", "edits", isDirty: true, 0, new UTF8Encoding(false), new DiskStamp(1, 5), [1, 2, 3])!;

        var back = JsonSerializer.Deserialize<SessionTab>(JsonSerializer.Serialize(stored))!;

        Assert.Equal([1, 2, 3], back.Hash);
        Assert.Equal([1, 2, 3], SessionState.Capture(@"C:\a.txt", "", isDirty: false, 0, new UTF8Encoding(false), new DiskStamp(1, 5), [1, 2, 3])!.Hash);
    }

    [Fact]
    public void AnOlderSessionWithoutTheHashStillLoads()
    {
        var snapshot = JsonSerializer.Deserialize<SessionSnapshot>(
            """{"SavedUtc":"2026-01-01T00:00:00Z","ActiveTab":0,"Tabs":[{"Path":"C:\\a.txt","Text":"edits","Caret":0,"CodePage":65001,"Bom":false,"Disk":{"LastWriteUtcTicks":1,"Length":5}}]}""")!;

        Assert.Null(Assert.Single(snapshot.Tabs).Hash);
        Assert.Equal("edits", snapshot.Tabs[0].Text);
    }

    [Fact]
    public void ASessionWithAFieldTheVersionDoesNotKnowStillLoads()
    {
        // How the version before reads a session that holds the hash: the field is passed over.
        var snapshot = JsonSerializer.Deserialize<SessionSnapshot>(
            """{"SavedUtc":"2026-01-01T00:00:00Z","ActiveTab":0,"Tabs":[{"Path":"C:\\a.txt","Text":"edits","Later":"AQID"}]}""")!;

        Assert.Equal("edits", Assert.Single(snapshot.Tabs).Text);
    }

    [Fact]
    public void AnAnswerIsNotUsedForATabThatChangedMeanwhile()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            var before = TabState.Of(tab);

            Edit(tab, "typed while the file was compared");

            Assert.NotEqual(before, TabState.Of(tab));
        });
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    // As the window opens a file: the stamp before the reading, the hash of the bytes read.
    private static DocumentTab Open(string path)
    {
        var stamp = DiskStamp.Of(path);
        var (text, encoding) = MainWindow.ReadFile(path, out byte[] hash);
        var tab = new DocumentTab { FilePath = path, Encoding = encoding, Disk = stamp, Hash = hash };
        tab.Editor.Text = text;
        return tab;
    }

    private static void Edit(DocumentTab tab, string text)
    {
        tab.Editor.Text = text;
        tab.IsDirty = true;
        tab.FileGone = false;
    }

    // Two writes in a row can get one and the same time, so the second one is given a later time.
    private static void Change(string path, string text)
    {
        File.WriteAllText(path, text);
        Touch(path);
    }

    // What a sync program does: a new time, the same bytes.
    private static void Touch(string path) =>
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(3));
}

using System.IO;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A tab marked after another version of its file was seen, as a No to reloading leaves it, loses the mark once the
/// file holds the bytes the tab read or saved again: on focus, before closing and before saving. It counts as saved
/// only when its text gives those bytes. A tab without a hash, or whose file is not back, keeps the mark.
/// </summary>
public class MarkBackTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public MarkBackTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ASaveOfATabWhoseFileIsBackAsksNothing()
    {
        string path = Write("a.txt", "one");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Change(path, "two");
            MarkAsAfterANo(tab);
            Change(path, "one");

            MainWindow.WriteTab([tab], tab, path, FileOps.Real);

            Assert.Equal("one", File.ReadAllText(path));
            Assert.False(tab.ChangedOnDisk);
            Assert.False(tab.IsDirty);
        });
    }

    [Fact]
    public void ClosingATabWhoseFileIsBackAsksNothingWhenItsTextIsTheFile()
    {
        string path = Write("a.txt", "one");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Change(path, "two");
            MarkAsAfterANo(tab);
            Change(path, "one");

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));

            Assert.Equal(CloseAsk.Nothing, MainWindow.CloseQuestion(tab, look, now));
            Assert.False(tab.ChangedOnDisk);
            Assert.Equal("a.txt", tab.Header);
        });
    }

    [Fact]
    public void ClosingATabWithOwnEditsWhoseFileIsBackAsksAsEver()
    {
        string path = Write("a.txt", "one");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            tab.Editor.Text = "one more";
            tab.IsDirty = true;
            Change(path, "two");
            MarkAsAfterANo(tab);
            Change(path, "one");

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));

            Assert.Equal(CloseAsk.SaveChanges, MainWindow.CloseQuestion(tab, look, now));
            Assert.False(tab.ChangedOnDisk);
            Assert.True(tab.IsDirty);
        });
    }

    [Fact]
    public void TheLookOnFocusTakesTheMarkAwayWhenTheFileIsBack()
    {
        string path = Write("a.txt", "one");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Change(path, "two");
            MarkAsAfterANo(tab);
            Change(path, "one");

            Assert.False(MainWindow.StillChanged(tab));
            Assert.False(tab.ChangedOnDisk);
            Assert.False(tab.IsDirty);
            Assert.Equal(DiskStamp.Of(path), tab.Disk);
        });
    }

    [Fact]
    public void ATabWhoseFileIsNotBackKeepsTheMarkAndClosingAsksToSaveOver()
    {
        string path = Write("a.txt", "one");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Change(path, "two");
            MarkAsAfterANo(tab);
            Change(path, "six");

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));

            Assert.Equal(CloseAsk.SaveOver, MainWindow.CloseQuestion(tab, look, now));
            Assert.True(tab.ChangedOnDisk);
            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.Equal("six", File.ReadAllText(path));
        });
    }

    [Fact]
    public void ATabWithoutAHashKeepsTheMarkWhenTheFileIsBack()
    {
        string path = Write("a.txt", "one");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Change(path, "two");
            MarkAsAfterANo(tab);
            tab.Hash = null;
            Change(path, "one");

            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.True(tab.ChangedOnDisk);
        });
    }

    [Fact]
    public void AfterTheMarkWentTheNextChangeAsksAgain()
    {
        string path = Write("a.txt", "one");

        StaThread.Run(() =>
        {
            var tab = Open(path);
            Change(path, "two");
            MarkAsAfterANo(tab);
            Change(path, "one");
            Assert.False(MainWindow.StillChanged(tab));
            Change(path, "ten");

            Assert.True(MainWindow.StillChanged(tab));
            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.Equal("ten", File.ReadAllText(path));
        });
    }

    // As the window leaves a tab after a No to reloading the version another program wrote.
    private static void MarkAsAfterANo(DocumentTab tab)
    {
        tab.ChangedOnDisk = true;
        tab.OtherVersionSeen = true;
        tab.FileGone = false;
        tab.IsDirty = true;
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static DocumentTab Open(string path)
    {
        var stamp = DiskStamp.Of(path);
        var (text, encoding) = MainWindow.ReadFile(path, out byte[] hash);
        var tab = new DocumentTab { FilePath = path, Encoding = encoding, Disk = stamp, Hash = hash };
        tab.Editor.Text = text;
        return tab;
    }

    // Two writes in a row can get one and the same time, so each write is given a later time.
    private static void Change(string path, string text)
    {
        var time = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, time.AddMinutes(3));
    }
}

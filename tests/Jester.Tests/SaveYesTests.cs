using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A yes to saving over another version of a file counts only once the save happened: when the save then
/// stops at another question or fails, the tab and its session say again that another version is on the
/// disk, so the next save asks, and the text counts as unsaved. A reload after the yes keeps what the reload gave the tab.
/// </summary>
public class SaveYesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public SaveYesTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AYesThenANoToTheSecondNameLeavesTheNextSaveAsking()
    {
        string path = Write("a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Edited("mine", path);
            var read = tab.Disk;
            File.WriteAllText(path, "theirs, written later");
            var yes = Yes(tab, Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, new NamedOps(2))));

            Assert.Throws<FileHasOtherNamesException>(() => MainWindow.WriteTab([tab], tab, path, new NamedOps(2)));
            yes.Undo(tab);

            Assert.Equal(read, tab.Disk);
            Assert.Equal(read, Assert.Single(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow).Tabs).Disk);
            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.Equal("theirs, written later", File.ReadAllText(path));
        });
    }

    [Fact]
    public void AYesThenAFailedWriteLeavesTheNextSaveAsking()
    {
        string path = Write("a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Edited("mine", path);
            var read = tab.Disk;
            File.WriteAllText(path, "theirs, written later");
            var yes = Yes(tab, Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real)));

            Assert.ThrowsAny<IOException>(() => MainWindow.WriteTab([tab], tab, path, new FailingOps()));
            yes.Undo(tab);

            Assert.Equal(read, tab.Disk);
            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.Equal("theirs, written later", File.ReadAllText(path));
        });
    }

    [Fact]
    public void ATabWithoutEditsIsMarkedUnsavedWhenTheSaveAfterAYesFails()
    {
        string path = Write("a.txt", "mine");

        StaThread.Run(() =>
        {
            var tab = Edited("mine", path);
            tab.IsDirty = false;
            File.WriteAllText(path, "theirs, written later");
            var yes = Yes(tab, Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real)));

            Assert.ThrowsAny<IOException>(() => MainWindow.WriteTab([tab], tab, path, new FailingOps()));
            yes.Undo(tab);

            Assert.True(tab.IsDirty);
            Assert.True(tab.ChangedOnDisk);
            Assert.False(tab.FileGone);
            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));
            Assert.Equal(CloseAsk.SaveOver, MainWindow.CloseQuestion(tab, look, now));
            Assert.Equal("mine", Assert.Single(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow).Tabs).Text);
        });
    }

    [Fact]
    public void AYesToSaveOverStillCountsWhenTheFileIsThenDeletedAndTheSaveFails()
    {
        string path = Write("a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Edited("mine", path);
            tab.IsDirty = false;
            File.WriteAllText(path, "theirs, written later");
            var over = Yes(tab, Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real)));
            File.Delete(path);
            var gone = Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.True(gone.Deleted);
            var before = DiskMarks.Of(tab);
            bool recreate = MainWindow.TakeOverwriteYes(tab, gone);
            var yes = SaveYes.Noted(tab, before, over, over: false);

            Assert.ThrowsAny<IOException>(() => MainWindow.WriteTab([tab], tab, path, new FailingOps(), recreate: recreate));
            yes.Undo(tab);

            Assert.True(tab.IsDirty);
            Assert.True(tab.ChangedOnDisk);
            Assert.False(tab.FileGone);
        });
    }

    [Theory]
    [InlineData("a no to the second name")]
    [InlineData("a failed write")]
    public void ClosingAndAYesThenASaveThatStopsLeavesTheTabMarked(string stop)
    {
        string path = Write("a.txt", "theirs");

        StaThread.Run(() =>
        {
            // As a restored tab is marked: unsaved edits, the file changed since, and no stamp in the session.
            var tab = new DocumentTab { FilePath = path, ChangedOnDisk = true };
            tab.Editor.Text = "mine";
            tab.IsDirty = true;
            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));
            var ask = MainWindow.CloseQuestion(tab, look, now);
            var before = DiskMarks.Of(tab);
            bool recreate = MainWindow.TakeYes(tab, ask, now);
            var yes = SaveYes.Noted(tab, before, null, over: ask == CloseAsk.SaveOver);
            FileOps files = stop == "a failed write" ? new FailingOps() : new NamedOps(2);

            Assert.ThrowsAny<IOException>(() => MainWindow.WriteTab([tab], tab, path, files, recreate: recreate));
            yes.Undo(tab);

            Assert.True(tab.ChangedOnDisk);
            Assert.Null(tab.Disk);
            Assert.Equal(CloseAsk.SaveOver, MainWindow.CloseQuestion(tab, look, now));
            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            var stored = Assert.Single(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow).Tabs);
            Assert.True(MainWindow.RestoredChanged(stored, new DocumentTab { FilePath = path }));
            Assert.Equal("theirs", File.ReadAllText(path));
        });
    }

    [Fact]
    public void AYesThenAnotherChangeAndAReloadKeepsWhatTheReloadGave()
    {
        string path = Write("a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Edited("mine", path);
            File.WriteAllText(path, "theirs");
            var yes = Yes(tab, Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real)));
            File.WriteAllText(path, "theirs, written later");
            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));

            Reload(tab, path);
            var reloaded = DiskMarks.Of(tab);
            yes.Undo(tab);

            Assert.Equal(reloaded, DiskMarks.Of(tab));
            Assert.Equal(DiskStamp.Of(path), tab.Disk);
            Assert.False(tab.ChangedOnDisk);
        });
    }

    [Fact]
    public void TheSessionKeepsTheStampFromBeforeAYesWhileItsSaveIsUnderWay()
    {
        string path = Write("a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Edited("mine", path);
            var read = tab.Disk;
            File.WriteAllText(path, "theirs, written later");
            // As the window holds the yes while the next question is open.
            tab.PendingYes = Yes(tab, Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real)));

            var stored = Assert.Single(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow).Tabs);

            Assert.Equal(read, stored.Disk);
            Assert.True(MainWindow.RestoredChanged(stored, new DocumentTab { FilePath = path }));
        });
    }

    [Fact]
    public void ACancelAfterAYesKeepsItsMarkAndPutsBackTheStamp()
    {
        string path = Write("a.txt", "theirs");

        StaThread.Run(() =>
        {
            // As a restored tab is marked: unsaved edits, the file changed since, and no stamp in the session.
            var tab = new DocumentTab { FilePath = path, ChangedOnDisk = true };
            tab.Editor.Text = "mine";
            tab.IsDirty = true;
            var yes = Yes(tab, Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real)));
            File.WriteAllText(path, "theirs, written later");
            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));

            // Cancel to the second question: the tab is kept, marked, as the window does.
            tab.ChangedOnDisk = true;
            yes.Undo(tab);

            Assert.True(tab.ChangedOnDisk);
            Assert.Null(tab.Disk);
            var stored = Assert.Single(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow).Tabs);
            Assert.True(MainWindow.RestoredChanged(stored, new DocumentTab { FilePath = path }));
        });
    }

    [Fact]
    public void AYesAndASaveThatGoesThroughAskNothingMore()
    {
        string path = Write("a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Edited("mine", path);
            File.WriteAllText(path, "theirs");
            var yes = Yes(tab, Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real)));

            MainWindow.WriteTab([tab], tab, path, FileOps.Real);
            // Nothing to put back once the save happened.
            yes.Undo(tab);
            Assert.Equal(DiskStamp.Of(path), tab.Disk);
            tab.Editor.Text = "mine again";
            tab.IsDirty = true;
            MainWindow.WriteTab([tab], tab, path, FileOps.Real);

            Assert.Equal("mine again", File.ReadAllText(path));
        });
    }

    // As the window takes a yes to saving over the version another program wrote.
    private static SaveYes Yes(DocumentTab tab, FileChangedOnDiskException asked)
    {
        var before = DiskMarks.Of(tab);
        MainWindow.TakeOverwriteYes(tab, asked);
        return SaveYes.Noted(tab, before, null, over: !asked.Deleted);
    }

    // As a reload leaves the tab: the text, stamp and hash of the file as it is now.
    private static void Reload(DocumentTab tab, string path)
    {
        var stamp = DiskStamp.Of(path);
        var (text, encoding) = MainWindow.ReadFile(path, out byte[] hash);
        tab.Editor.Text = text;
        tab.Encoding = encoding;
        tab.Disk = stamp;
        tab.Hash = hash;
        tab.ChangedOnDisk = false;
        tab.FileGone = false;
        tab.IsDirty = false;
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static DocumentTab Edited(string text, string path)
    {
        var tab = new DocumentTab { FilePath = path, Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) };
        tab.Editor.Text = text;
        tab.IsDirty = true;
        tab.Disk = DiskStamp.Of(path);
        tab.Hash = MainWindow.HashOf(File.ReadAllBytes(path));
        return tab;
    }

    /// <summary>Real file calls, with the count of names a test gives.</summary>
    private sealed class NamedOps(uint names) : FileOps
    {
        public override uint? Names(string path) => names;
    }

    /// <summary>A write that fails as a full disk does.</summary>
    private sealed class FailingOps : FileOps
    {
        public override FileStream Create(string path) =>
            throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
    }
}

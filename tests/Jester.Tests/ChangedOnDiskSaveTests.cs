using System.IO;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A tab marked "changed on disk" asks before its save goes over its own file, also when it holds no
/// stamp, as a restored tab can. Saving it under another name asks nothing new.
/// </summary>
public class ChangedOnDiskSaveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public ChangedOnDiskSaveTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AMarkedTabWithoutAStampAsksBeforeItSaves()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "theirs");

        StaThread.Run(() =>
        {
            var tab = Marked("mine", path);

            var asked = Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));

            Assert.False(asked.Deleted);
            Assert.Equal("theirs", File.ReadAllText(path));
            Assert.True(tab.IsDirty);
        });
    }

    [Fact]
    public void AMarkedTabWithoutAStampWhoseFileIsDeletedAsks()
    {
        string path = Path.Combine(_dir, "a.txt");

        StaThread.Run(() =>
        {
            var tab = Marked("mine", path);

            var asked = Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));

            Assert.True(asked.Deleted);
            Assert.False(File.Exists(path));
        });
    }

    [Fact]
    public void AfterAYesTheMarkIsGoneAndTheNextSaveAsksNothing()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "theirs");

        StaThread.Run(() =>
        {
            var tab = Marked("mine", path);

            MainWindow.WriteTab([tab], tab, path, FileOps.Real, overwriteChanged: true);
            Assert.False(tab.ChangedOnDisk);
            tab.Editor.Text = "mine again";
            tab.IsDirty = true;
            MainWindow.WriteTab([tab], tab, path, FileOps.Real);

            Assert.Equal("mine again", File.ReadAllText(path));
        });
    }

    [Fact]
    public void AMarkedTabWithAStampAsksEvenWhenTheStampStillFits()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "theirs");

        StaThread.Run(() =>
        {
            var tab = Marked("mine", path);
            tab.Disk = DiskStamp.Of(path);

            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.Equal("theirs", File.ReadAllText(path));
        });
    }

    [Fact]
    public void SavingAMarkedTabUnderAnotherNameAsksNothing()
    {
        string path = Path.Combine(_dir, "a.txt");
        string other = Path.Combine(_dir, "b.txt");
        File.WriteAllText(path, "theirs");

        StaThread.Run(() =>
        {
            var tab = Marked("mine", path);

            MainWindow.WriteTab([tab], tab, other, FileOps.Real);

            Assert.Equal("mine", File.ReadAllText(other));
            Assert.Equal("theirs", File.ReadAllText(path));
            Assert.Equal(other, tab.FilePath);
            Assert.False(tab.ChangedOnDisk);
        });
    }

    [Fact]
    public void ClosingAMarkedTabAsksOnceAndAYesSavesOverTheOtherVersion()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "theirs");

        StaThread.Run(() =>
        {
            var tab = Marked("mine", path);

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));
            var ask = MainWindow.CloseQuestion(tab, look, now);
            bool recreate = MainWindow.TakeYes(tab, ask, now);
            MainWindow.WriteTab([tab], tab, path, FileOps.Real, recreate: recreate);

            Assert.Equal(CloseAsk.SaveOver, ask);
            Assert.Equal("mine", File.ReadAllText(path));
            Assert.False(tab.ChangedOnDisk);
        });
    }

    [Fact]
    public void ClosingAMarkedTabWhoseFileIsGoneAsksOnceWhetherToSaveItThereAgain()
    {
        string path = Path.Combine(_dir, "a.txt");

        StaThread.Run(() =>
        {
            var tab = Marked("mine", path);

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));
            var ask = MainWindow.CloseQuestion(tab, look, now);
            bool recreate = MainWindow.TakeYes(tab, ask, now);
            MainWindow.WriteTab([tab], tab, path, FileOps.Real, recreate: recreate);

            Assert.Equal(CloseAsk.SaveAgain, ask);
            Assert.Equal("mine", File.ReadAllText(path));
        });
    }

    [Fact]
    public void ClosingAMarkedTabOnAFolderThatDoesNotAnswerAsksAsEver()
    {
        string path = NoDrive.File(_dir, "a.txt");

        StaThread.Run(() =>
        {
            var tab = Marked("mine", path);

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab], NoDrive.Ops));

            Assert.Equal(CloseAsk.SaveChanges, MainWindow.CloseQuestion(tab, look, now));
            Assert.True(tab.ChangedOnDisk);
        });
    }

    [Fact]
    public void ARestoredTabWithoutAStampWhoseFileCannotBeSeenIsMarked()
    {
        string path = Path.Combine(_dir, "share", "a.txt");
        var stored = new SessionTab { Path = path, Text = "mine" };

        StaThread.Run(() => Assert.True(MainWindow.RestoredChanged(stored, new DocumentTab { FilePath = path })));
    }

    [Fact]
    public void TheTooltipOfAMarkedTabSaysThatSavingAsksFirst() => StaThread.Run(() =>
    {
        var tab = new DocumentTab { FilePath = Path.Combine(_dir, "a.txt"), ChangedOnDisk = true };

        Assert.EndsWith("\nChanged on disk since these unsaved edits. Saving asks first.", tab.ToolTip);
    });

    [Fact]
    public void AYesToSavingOverAChangedFileIsForTheVersionSeen()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        StaThread.Run(() =>
        {
            var tab = new DocumentTab { FilePath = path, Disk = DiskStamp.Of(path) };
            tab.Editor.Text = "mine";
            tab.IsDirty = true;
            File.WriteAllText(path, "theirs");
            var asked = Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));

            Assert.False(MainWindow.TakeOverwriteYes(tab, asked));
            // Written again while another question, like the one about characters, is open.
            File.WriteAllText(path, "theirs, later");

            Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.Equal("theirs, later", File.ReadAllText(path));
        });
    }

    [Fact]
    public void AYesToSavingOverAChangedFileSavesWhenNothingChangedSince()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        StaThread.Run(() =>
        {
            var tab = Marked("mine", path);
            var asked = Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));

            MainWindow.TakeOverwriteYes(tab, asked);
            MainWindow.WriteTab([tab], tab, path, FileOps.Real);

            Assert.Equal("mine", File.ReadAllText(path));
            Assert.False(tab.ChangedOnDisk);
        });
    }

    // As a restored tab is marked: unsaved edits, the file changed since, and no stamp in the session.
    private static DocumentTab Marked(string text, string path)
    {
        var tab = new DocumentTab { FilePath = path };
        tab.Editor.Text = text;
        tab.IsDirty = true;
        tab.ChangedOnDisk = true;
        return tab;
    }
}

using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A clean tab whose file another program deleted holds the last copy of the text, so it counts as
/// unsaved: closing it asks once, and the session keeps its text. A drive that does not answer is no
/// deleted file, and a file that is back with the same bytes leaves the tab saved again.
/// </summary>
public class FileGoneTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public FileGoneTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ACleanTabWhoseFileWasDeletedKeepsItsTextInTheSession()
    {
        string path = Write("a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            File.Delete(path);

            MainWindow.RecheckBeforeSessionEnds([tab]);
            var stored = Assert.Single(MainWindow.CaptureSession([tab], 0).Tabs);

            Assert.True(tab.IsDirty);
            Assert.Equal("the only copy", stored.Text);
            Assert.Equal(path, stored.Path);
        });
    }

    [Fact]
    public void ClosingItAsksOnceAndAYesSavesItThereAgain()
    {
        string path = Write("a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            File.Delete(path);

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));
            var ask = MainWindow.CloseQuestion(tab, look);
            bool recreate = MainWindow.TakeYes(tab, ask, now);
            MainWindow.WriteTab([tab], tab, path, FileOps.Real, recreate: recreate);

            Assert.Equal(CloseAsk.SaveAgain, ask);
            Assert.Equal("the only copy", File.ReadAllText(path));
            Assert.False(tab.IsDirty);
        });
    }

    [Fact]
    public void AYesToSaveItThereAgainStillAsksWhenTheFileIsBackMeanwhile()
    {
        string path = Write("a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            File.Delete(path);
            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));
            bool recreate = MainWindow.TakeYes(tab, MainWindow.CloseQuestion(tab, look), now);
            File.WriteAllText(path, "theirs");

            var asked = Assert.Throws<FileChangedOnDiskException>(() =>
                MainWindow.WriteTab([tab], tab, path, FileOps.Real, recreate: recreate));

            Assert.False(asked.Deleted);
            Assert.Equal("theirs", File.ReadAllText(path));
        });
    }

    [Fact]
    public void AFolderThatCannotBeReachedChangesNothing()
    {
        string path = NoDrive.File(_dir, "a.txt");

        StaThread.Run(() =>
        {
            var tab = Clean("words", path);
            // As read while the drive still answered.
            tab.Disk = new DiskStamp(1, 5);

            var (_, look, _) = Assert.Single(MainWindow.RecheckFiles([tab], NoDrive.Ops));
            MainWindow.RecheckBeforeSessionEnds([tab], NoDrive.Ops);

            Assert.Equal(DiskLook.Unknown, look);
            Assert.False(tab.IsDirty);
            Assert.Equal(CloseAsk.Nothing, MainWindow.CloseQuestion(tab, look));
            Assert.Null(Assert.Single(MainWindow.CaptureSession([tab], 0).Tabs).Text);
        });
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-8-bom")]
    [InlineData("utf-16le")]
    public void AFileBackWithTheSameBytesCountsAsSavedAgain(string kind)
    {
        var encoding = MainWindow.ReopenEncoding(kind);
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Grüße\r\nzwei", encoding);
        byte[] bytes = File.ReadAllBytes(path);

        StaThread.Run(() =>
        {
            var tab = Clean("Grüße\r\nzwei", path);
            tab.Encoding = encoding;
            File.Delete(path);
            MainWindow.RecheckFiles([tab]);
            Assert.True(tab.IsDirty);

            // Saved by another program that writes a new file and renames it into place.
            File.WriteAllBytes(path + ".new", bytes);
            File.Move(path + ".new", path);
            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));

            Assert.Equal(DiskLook.Same, look);
            Assert.False(tab.IsDirty);
            Assert.False(tab.FileGone);
            Assert.Equal(now, tab.Disk);
            Assert.Equal(CloseAsk.Nothing, MainWindow.CloseQuestion(tab, look));
        });
    }

    [Fact]
    public void AFileBackWithOtherBytesAsksOnce()
    {
        string path = Write("a.txt", "mine");

        StaThread.Run(() =>
        {
            var tab = Clean("mine", path);
            File.Delete(path);
            MainWindow.RecheckFiles([tab]);
            File.WriteAllText(path, "theirs, longer");

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));
            var ask = MainWindow.CloseQuestion(tab, look);
            bool recreate = MainWindow.TakeYes(tab, ask, now);
            MainWindow.WriteTab([tab], tab, path, FileOps.Real, recreate: recreate);

            Assert.Equal(CloseAsk.SaveOver, ask);
            Assert.Equal("mine", File.ReadAllText(path));
        });
    }

    [Fact]
    public void AFileRenamedByAnotherProgramCountsAsGone()
    {
        string path = Write("a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            File.Move(path, Path.Combine(_dir, "b.txt"));

            MainWindow.RecheckBeforeSessionEnds([tab]);

            Assert.True(tab.IsDirty);
            Assert.Equal("the only copy", Assert.Single(MainWindow.CaptureSession([tab], 0).Tabs).Text);
        });
    }

    [Fact]
    public void ATabWithEditsWhoseFileIsGoneAsksOnlyWhetherToSaveItThereAgain()
    {
        string path = Write("a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Clean("old", path);
            tab.Editor.Text = "edited";
            tab.IsDirty = true;
            File.Delete(path);

            var (_, look, _) = Assert.Single(MainWindow.RecheckFiles([tab]));

            Assert.False(tab.FileGone);
            Assert.Equal(CloseAsk.SaveAgain, MainWindow.CloseQuestion(tab, look));
        });
    }

    [Fact]
    public void AnotherEncodingIsAnEditThatAFileBackDoesNotUndo()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Clean("words", path);
            var stamp = tab.Disk;
            File.Move(path, path + ".away");
            MainWindow.RecheckFiles([tab]);

            MainWindow.SetEncoding(tab, "utf-16le");
            File.Move(path + ".away", path);
            MainWindow.RecheckFiles([tab]);

            Assert.Equal(stamp, DiskStamp.Of(path));
            Assert.False(tab.FileGone);
            Assert.True(tab.IsDirty);
        });
    }

    [Fact]
    public void AFileThatIsThereAsBeforeAsksNothing()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Clean("words", path);

            var (_, look, _) = Assert.Single(MainWindow.RecheckFiles([tab]));

            Assert.Equal(DiskLook.Same, look);
            Assert.False(tab.IsDirty);
            Assert.Equal(CloseAsk.Nothing, MainWindow.CloseQuestion(tab, look));
        });
    }

    [Fact]
    public void ALookThatDoesNotAnswerIsNotWaitedForLongerThanHalfASecond()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var looks = MainWindow.WithinPatience<int>([() => 1, () => { Thread.Sleep(5000); return 2; }]);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), clock.Elapsed.ToString());
        Assert.Equal(new int?[] { 1, null }, looks);
    }

    [Fact]
    public void ALookIsAnsweredWhileTheThreadPoolIsBusy()
    {
        var release = new ManualResetEventSlim();
        for (int i = 0; i < Environment.ProcessorCount * 4; i++)
            ThreadPool.QueueUserWorkItem(_ => release.Wait(10000));
        try
        {
            Assert.Equal(new int?[] { 1 }, MainWindow.WithinPatience<int>([() => 1]));
        }
        finally
        {
            release.Set();
        }
    }

    [Theory]
    [InlineData("still gone")]
    [InlineData("back as it was")]
    [InlineData("back with other text")]
    public void AfterARestartATabUnsavedOnlyForItsDeletedFileClaimsNoEdits(string then)
    {
        string sessions = Path.Combine(_dir, "sessions");
        string path = Write("a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            tab.Hash = MainWindow.HashOf(File.ReadAllBytes(path));
            File.Delete(path);
            MainWindow.RecheckBeforeSessionEnds([tab]);
            using (var store = new SessionStore(sessions))
                Assert.True(store.Write(MainWindow.CaptureSession([tab], 0), store.NextSequence()));
            if (then == "back as it was")
                Write("a.txt", "the only copy");
            else if (then == "back with other text")
                Write("a.txt", "theirs");

            var restored = Restore(sessions);

            // A file back as it was leaves the tab saved, as in one run; the start names no edits, as none were made.
            Assert.Equal("the only copy", restored.Editor.Text);
            Assert.Equal(then != "back as it was", restored.IsDirty);
            Assert.Equal(then != "back as it was", restored.ChangedOnDisk);
            Assert.Empty(MainWindow.ChangedUnderEdits([restored]));
        });
    }

    [Fact]
    public void AfterARestartATabWhoseReloadWasDeclinedKeepsItsMarkWithoutClaimingEdits()
    {
        string sessions = Path.Combine(_dir, "sessions");
        string path = Write("a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            tab.Hash = MainWindow.HashOf(File.ReadAllBytes(path));
            Write("a.txt", "theirs");
            // What a No to "Reload it?" leaves.
            tab.ChangedOnDisk = true;
            tab.IsDirty = true;
            using (var store = new SessionStore(sessions))
                Assert.True(store.Write(MainWindow.CaptureSession([tab], 0), store.NextSequence()));

            var restored = Restore(sessions);

            Assert.True(restored.ChangedOnDisk);
            Assert.True(restored.IsDirty);
            Assert.Empty(MainWindow.ChangedUnderEdits([restored]));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterARestartEditsWhoseFileWasDeletedAreStillNamed(bool back)
    {
        string sessions = Path.Combine(_dir, "sessions");
        string path = Write("a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            tab.Hash = MainWindow.HashOf(File.ReadAllBytes(path));
            tab.Editor.Text = "my edits";
            tab.IsDirty = true;
            File.Delete(path);
            using (var store = new SessionStore(sessions))
                Assert.True(store.Write(MainWindow.CaptureSession([tab], 0), store.NextSequence()));
            if (back)
                Write("a.txt", "the only copy");

            var restored = Restore(sessions);

            Assert.True(restored.IsDirty);
            Assert.Equal(!back, restored.ChangedOnDisk);
            Assert.Equal(back ? [] : [path], MainWindow.ChangedUnderEdits([restored]));
        });
    }

    // The one tab of the stored session, as a window that starts now restores it.
    private static DocumentTab Restore(string sessions)
    {
        using var next = new SessionStore(sessions);
        var stored = Assert.Single(SessionState.Merge(next.ClaimOrphans()).Tabs);
        bool loading = false;
        var restored = new DocumentTab();
        Assert.True(MainWindow.RestoreUnsaved(restored, stored, [], ref loading));
        return restored;
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static DocumentTab Clean(string text, string path)
    {
        var tab = new DocumentTab { FilePath = path, Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) };
        tab.Editor.Text = text;
        tab.Disk = DiskStamp.Of(path);
        return tab;
    }
}

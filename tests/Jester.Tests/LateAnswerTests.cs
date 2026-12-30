using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// The questions about files another program changed come one after the other, and an answer can take long. A file
/// is looked at again just before its own question: one back as it was is no change, one gone meanwhile is marked as
/// gone and not as changed, and only one still changed is asked about.
/// </summary>
public class LateAnswerTests : IDisposable
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public LateAnswerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AFileBackAsItWasIsNotAskedAboutAndTheTabStaysSaved() => StaThread.Run(() =>
    {
        string path = Write("the notes");
        var tab = Opened(path);
        File.WriteAllText(path, "the notes, changed", Utf8);
        Assert.Equal(DiskLook.Changed, FirstLook(tab, path));

        File.WriteAllText(path, "the notes", Utf8);

        Assert.False(MainWindow.StillChanged(tab));
        Assert.False(MainWindow.StillChanged(tab));
        Assert.False(tab.IsDirty);
        Assert.False(tab.ChangedOnDisk);
        Assert.Equal(DiskStamp.Of(path), tab.Disk);
    });

    [Fact]
    public void AFileGoneMeanwhileIsMarkedGoneAndIsSavedAgainOnceItIsBack() => StaThread.Run(() =>
    {
        string path = Write("the notes");
        var tab = Opened(path);
        File.WriteAllText(path, "the notes, changed", Utf8);
        Assert.Equal(DiskLook.Changed, FirstLook(tab, path));

        File.Delete(path);

        Assert.False(MainWindow.StillChanged(tab));
        Assert.True(tab.FileGone);
        Assert.True(tab.IsDirty);
        Assert.False(tab.ChangedOnDisk);

        File.WriteAllText(path, "the notes", Utf8);
        var (_, look, _) = Assert.Single(MainWindow.RecheckFiles([tab]));

        Assert.Equal(DiskLook.Same, look);
        Assert.False(tab.IsDirty);
        Assert.False(tab.FileGone);
    });

    [Fact]
    public void AFileChangedAgainIsStillAskedAboutAndTheTabIsLeftAsItWas() => StaThread.Run(() =>
    {
        string path = Write("the notes");
        var tab = Opened(path);
        var disk = tab.Disk;
        File.WriteAllText(path, "the notes, changed", Utf8);
        Assert.Equal(DiskLook.Changed, FirstLook(tab, path));

        File.WriteAllText(path, "the notes, changed once more", Utf8);

        Assert.True(MainWindow.StillChanged(tab));
        Assert.False(tab.IsDirty);
        Assert.False(tab.ChangedOnDisk);
        Assert.Equal(disk, tab.Disk);
    });

    [Fact]
    public void ATabWithEditsWhoseFileIsBackAsItWasKeepsItsEditsUnsavedAndUnmarked() => StaThread.Run(() =>
    {
        string path = Write("the notes");
        var tab = Opened(path);
        tab.Editor.Document.Insert(0, "my ");
        tab.IsDirty = true;
        File.WriteAllText(path, "the notes, changed", Utf8);
        Assert.Equal(DiskLook.Changed, FirstLook(tab, path));

        File.WriteAllText(path, "the notes", Utf8);

        Assert.False(MainWindow.StillChanged(tab));
        Assert.True(tab.IsDirty);
        Assert.False(tab.ChangedOnDisk);
        Assert.Equal("my the notes", tab.Editor.Text);
    });

    [Fact]
    public void AFileWhoseDriveStoppedAnsweringIsLeftForTheNextLook() => StaThread.Run(() =>
    {
        string path = Write("the notes");
        var tab = Opened(path);
        var disk = tab.Disk;
        File.WriteAllText(path, "the notes, changed", Utf8);
        Assert.Equal(DiskLook.Changed, FirstLook(tab, path));

        File.Delete(path);

        Assert.False(MainWindow.StillChanged(tab, new Silent()));
        Assert.False(tab.IsDirty);
        Assert.False(tab.FileGone);
        Assert.False(tab.ChangedOnDisk);
        Assert.Equal(disk, tab.Disk);
    });

    // Neither the folder nor the drive answers.
    private sealed class Silent : FileOps
    {
        public override bool FolderExists(string path) => false;
    }

    private string Write(string text)
    {
        string path = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(path, text, Utf8);
        return path;
    }

    private static DocumentTab Opened(string path)
    {
        var (text, encoding) = MainWindow.ReadFile(path, out byte[] hash);
        var tab = new DocumentTab();
        bool loading = false;
        Assert.Equal(Filled.Done, MainWindow.Fill(tab, text, path, encoding, DiskStamp.Of(path), hash, ref loading, out _));
        return tab;
    }

    // The look taken when the window got the focus, before the first question.
    private static DiskLook FirstLook(DocumentTab tab, string path) =>
        MainWindow.LookAt(path, tab.Disk, tab.IsDirty ? null : tab.Editor.Text, tab.Encoding, tab.Hash).Look;
}

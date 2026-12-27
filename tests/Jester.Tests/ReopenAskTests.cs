using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Reopen with Encoding replaces the tab's text, so it asks first unless that text is what the file holds: a tab
/// without edits, or unsaved only because its file was gone, asks nothing once the same bytes are read, and asks
/// when other bytes took their place, since the tab then holds the only copy of the old text.
/// </summary>
public class ReopenAskTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public ReopenAskTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AFileGoneAndBackWithOtherBytesAsksBeforeItIsReopened()
    {
        string path = Write("a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            File.Delete(path);
            MainWindow.RecheckFiles([tab]);
            Assert.True(tab.FileGone);
            File.WriteAllText(path, "another file in its place");

            MainWindow.ReadFile(path, MainWindow.ReopenEncoding("windows-1252"), out byte[] read);

            Assert.True(MainWindow.ReopenAsks(tab, read));
        });
    }

    [Fact]
    public void AFileGoneAndBackWithTheSameBytesIsReopenedWithoutAQuestion()
    {
        string path = Write("a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            File.Move(path, path + ".away");
            MainWindow.RecheckFiles([tab]);
            Assert.True(tab.FileGone);
            File.Move(path + ".away", path);

            MainWindow.ReadFile(path, MainWindow.ReopenEncoding("windows-1252"), out byte[] read);

            Assert.False(MainWindow.ReopenAsks(tab, read));
        });
    }

    [Fact]
    public void AFileGoneWithoutAHashToCompareWithAsks()
    {
        string path = Write("a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            tab.Hash = null;
            tab.FileGone = true;
            tab.IsDirty = true;

            MainWindow.ReadFile(path, MainWindow.ReopenEncoding("utf-8"), out byte[] read);

            Assert.True(MainWindow.ReopenAsks(tab, read));
        });
    }

    [Fact]
    public void ACleanTabWhoseFileAnotherProgramReplacedAsks()
    {
        string path = Write("a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            File.WriteAllText(path + ".new", "another version");
            File.Move(path + ".new", path, overwrite: true);

            MainWindow.ReadFile(path, MainWindow.ReopenEncoding("windows-1252"), out byte[] read);

            Assert.True(MainWindow.ReopenAsks(tab, read));
            Assert.Equal("The file of a.txt was changed by another program. Reopening replaces the text in this tab.\n\nReopen it anyway?",
                MainWindow.ReopenQuestion(tab));
        });
    }

    [Fact]
    public void UnsavedEditsAskAndACleanTabOnTheSameBytesDoesNot()
    {
        string path = Write("a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Clean("words", path);
            MainWindow.ReadFile(path, MainWindow.ReopenEncoding("utf-8"), out byte[] read);
            Assert.False(MainWindow.ReopenAsks(tab, read));

            tab.Editor.Text = "words, edited";
            tab.IsDirty = true;

            Assert.True(MainWindow.ReopenAsks(tab, read));
            Assert.Equal("Reopening a.txt discards your unsaved changes to it.\n\nReopen it anyway?", MainWindow.ReopenQuestion(tab));
        });
    }

    [Fact]
    public void WithoutAHashNobodySaysThatTheFileChanged()
    {
        StaThread.Run(() =>
        {
            var tab = Clean("words", Write("a.txt", "words"));
            tab.Hash = null;

            Assert.Equal("Reopening replaces the text in this tab.\n\nReopen it anyway?", MainWindow.ReopenQuestion(tab));
        });
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    // As a file is opened: its text, stamp and the hash of the bytes read.
    private static DocumentTab Clean(string text, string path)
    {
        var tab = new DocumentTab { FilePath = path, Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) };
        tab.Editor.Text = text;
        tab.Disk = DiskStamp.Of(path);
        tab.Hash = MainWindow.HashOf(File.ReadAllBytes(path));
        return tab;
    }
}

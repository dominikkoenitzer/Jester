using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Saving a document, the session and the settings through a temp file. A crash, a
/// power cut or a failed replace must leave either the old file or the new one.
/// </summary>
public class SaveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public SaveTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData("utf-8", "")]
    [InlineData("utf-8", "Grüße\r\nzwei")]
    [InlineData("utf-8-bom", "")]
    [InlineData("utf-8-bom", "Grüße\r\nzwei")]
    [InlineData("utf-16le", "Grüße\r\nzwei")]
    [InlineData("utf-16be", "Grüße\r\nzwei")]
    [InlineData("windows-1252", "Grüße\r\nzwei")]
    public void WritesTheSameBytesAsWriteAllText(string kind, string text)
    {
        var encoding = MainWindow.ReopenEncoding(kind);
        string expected = Path.Combine(_dir, "expected.txt");
        string actual = Path.Combine(_dir, "actual.txt");

        File.WriteAllText(expected, text, encoding);
        FileOps.Real.WriteText(actual, text, encoding);

        Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
    }

    [Fact]
    public void WritesALongTextWithSurrogatePairsUnchanged()
    {
        string text = string.Concat(Enumerable.Repeat("ab\U0001F600\r\n", 20000));
        string path = Path.Combine(_dir, "long.txt");

        FileOps.Real.WriteText(path, text);

        Assert.Equal(new UTF8Encoding(false).GetBytes(text), File.ReadAllBytes(path));
    }

    [Fact]
    public void ADocumentReachesTheDiskBeforeItReplacesTheFile()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");
        var files = new RecordingOps();

        MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), files);

        Assert.Equal(["flush", "replace"], files.Calls);
        Assert.Equal("new", File.ReadAllText(path));
    }

    [Fact]
    public void ANewDocumentReachesTheDiskBeforeItIsMovedInPlace()
    {
        string path = Path.Combine(_dir, "a.txt");
        var files = new RecordingOps();

        MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), files);

        Assert.Equal(["flush", "move"], files.Calls);
        Assert.Equal("new", File.ReadAllText(path));
    }

    [Fact]
    public void TheSessionReachesTheDiskBeforeItReplacesTheOldOne()
    {
        var files = new RecordingOps();
        using var store = new SessionStore(Path.Combine(_dir, "sessions"), files);

        Assert.True(store.Write(new SessionSnapshot { Tabs = { new SessionTab { Text = "keep" } } }, store.NextSequence()));

        Assert.Equal(["flush", "move"], files.Calls);
    }

    [Fact]
    public void TheSettingsReachTheDiskBeforeTheyReplaceTheOldOnes()
    {
        string path = Path.Combine(_dir, "settings.json");
        var files = new RecordingOps();

        new AppSettings { FontSize = 14 }.SaveTo(path, files);

        Assert.Equal(["flush", "move"], files.Calls);
        Assert.Equal(14, AppSettings.LoadFrom(path).FontSize);
    }

    [Fact]
    public void SavesAFileWithAVeryLongName()
    {
        string path = Path.Combine(_dir, new string('n', 226) + ".txt");
        File.WriteAllText(path, "old");

        MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), FileOps.Real);

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void AReplaceThatFailsAfterRemovingTheFileStillLeavesTheNewText()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), new HalfReplaceOps(moveFails: false));

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void AReplaceThatFailsAfterRemovingTheFileNeverDeletesTheNewText()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        Assert.ThrowsAny<IOException>(() =>
            MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), new HalfReplaceOps(moveFails: true)));

        Assert.Equal("new", File.ReadAllText(Assert.Single(Directory.GetFiles(_dir, "*.tmp"))));
    }

    [Fact]
    public void AReplaceThatFailsAfterRemovingTheFileSaysWhereTheTextIs()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        var ex = Assert.ThrowsAny<Exception>(() =>
            MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), new HalfReplaceOps(moveFails: true)));

        string temp = Assert.Single(Directory.GetFiles(_dir, "*.tmp"));
        string message = MainWindow.SaveFailure(path, ex);
        Assert.Contains("a.txt is missing", message);
        Assert.Contains(temp, message);
    }

    [Fact]
    public void SavesAWritableFileInAFolderThatDeniesNewFiles()
    {
        if (!OperatingSystem.IsWindows())
            return;
        string folder = Path.Combine(_dir, "no new files");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "a.txt");
        File.WriteAllText(path, "old");
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl();
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles,
            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
        security.AddAccessRule(rule);
        info.SetAccessControl(security);

        try
        {
            var ex = Assert.ThrowsAny<Exception>(() => MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), FileOps.Real));

            Assert.Equal("The folder of a.txt does not allow new files, so save it in another place.", MainWindow.SaveFailure(path, ex));
            Assert.Equal("old", File.ReadAllText(path));
        }
        finally
        {
            security.RemoveAccessRule(rule);
            info.SetAccessControl(security);
        }
    }

    [Fact]
    public void SavingOverAFileAnotherTabHoldsClosesThatTab()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        StaThread.Run(() =>
        {
            var held = Tab("old", path, dirty: false);
            var saved = Tab("new", null, dirty: true);
            var docs = new List<DocumentTab> { held, saved };

            docs.RemoveAll(MainWindow.WriteTab(docs, saved, path, FileOps.Real).Contains);

            Assert.Same(saved, Assert.Single(docs));
            Assert.Equal(path, saved.FilePath);
            Assert.Equal("new", File.ReadAllText(path));
        });
    }

    [Fact]
    public void SavingOverAFileAnotherTabHoldsWithUnsavedEditsKeepsThemUntitled()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        StaThread.Run(() =>
        {
            var held = Tab("edits", path.ToUpperInvariant(), dirty: true);
            var saved = Tab("new", null, dirty: true);
            var docs = new List<DocumentTab> { held, saved };

            Assert.Empty(MainWindow.WriteTab(docs, saved, path, FileOps.Real));

            Assert.Null(held.FilePath);
            Assert.True(held.IsDirty);
            Assert.Equal("edits", held.Editor.Text);
            Assert.Equal(path, saved.FilePath);
        });
    }

    [Fact]
    public void SavingAFileAnotherProgramRewroteStopsForAChoice()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        StaThread.Run(() =>
        {
            var tab = Tab("mine", path, dirty: true);
            tab.Disk = DiskStamp.Of(path);
            File.WriteAllText(path, "theirs, written later");

            Assert.ThrowsAny<IOException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));

            Assert.Equal("theirs, written later", File.ReadAllText(path));
            Assert.True(tab.IsDirty);
        });
    }

    [Fact]
    public void SavingAFileAnotherProgramDeletedStopsToSaySo()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        StaThread.Run(() =>
        {
            var tab = Tab("mine", path, dirty: true);
            tab.Disk = DiskStamp.Of(path);
            File.Delete(path);

            Assert.ThrowsAny<IOException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));

            Assert.False(File.Exists(path));
            Assert.True(tab.IsDirty);
        });
    }

    [Fact]
    public void AFileAwayRightAfterItsSaveStillStopsTheNextSaveOnceAnotherProgramRewroteIt()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        StaThread.Run(() =>
        {
            var tab = Tab("mine", path, dirty: true);
            tab.Disk = DiskStamp.Of(path);
            MainWindow.WriteTab([tab], tab, path, new AwayAfterReplaceOps());
            File.WriteAllText(path, "theirs, written later");
            tab.Editor.Text = "mine again";

            Assert.ThrowsAny<IOException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));

            Assert.Equal("theirs, written later", File.ReadAllText(path));
        });
    }

    [Fact]
    public void AFileAwayRightAfterItsSaveAndBackAsItWasSavesWithoutAsking()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        StaThread.Run(() =>
        {
            var tab = Tab("mine", path, dirty: true);
            tab.Disk = DiskStamp.Of(path);
            var away = new AwayAfterReplaceOps();
            MainWindow.WriteTab([tab], tab, path, away);
            File.Move(away.Moved!, path);
            tab.Editor.Text = "mine again";

            MainWindow.WriteTab([tab], tab, path, FileOps.Real);

            Assert.Equal("mine again", File.ReadAllText(path));
        });
    }

    [Fact]
    public void SavingAFileUnchangedOnDiskWritesItWithoutAsking()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        StaThread.Run(() =>
        {
            var tab = Tab("mine", path, dirty: true);
            tab.Disk = DiskStamp.Of(path);

            MainWindow.WriteTab([tab], tab, path, FileOps.Real);
            tab.Editor.Text = "mine again";
            MainWindow.WriteTab([tab], tab, path, FileOps.Real);

            Assert.Equal("mine again", File.ReadAllText(path));
        });
    }

    [Fact]
    public void SavingOverAFileAnotherTabHoldsUnderItsShortNameUntitlesThatTab()
    {
        string longPath = Path.Combine(_dir, "a file with a long name.txt");
        File.WriteAllText(longPath, "old");
        string shortPath = ShortName(longPath);
        // Without 8.3 names on this volume there is no second name to hold the file under.
        if (string.Equals(shortPath, longPath, StringComparison.OrdinalIgnoreCase))
            return;

        StaThread.Run(() =>
        {
            var held = Tab("edits", shortPath, dirty: true);
            var saved = Tab("new", longPath, dirty: true);
            var docs = new List<DocumentTab> { held, saved };

            Assert.Empty(MainWindow.WriteTab(docs, saved, longPath, FileOps.Real));

            Assert.Null(held.FilePath);
            Assert.True(held.IsDirty);
            Assert.Equal("edits", held.Editor.Text);
        });
    }

    private static string ShortName(string path)
    {
        if (!OperatingSystem.IsWindows())
            return path;
        var buffer = new StringBuilder(1024);
        return GetShortPathNameW(path, buffer, (uint)buffer.Capacity) is > 0 and < 1024 ? buffer.ToString() : path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string longPath, StringBuilder shortPath, uint size);

    [Fact]
    public void SavingATabToItsOwnFileClosesNothing()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        StaThread.Run(() =>
        {
            var saved = Tab("new", path, dirty: true);

            Assert.Empty(MainWindow.WriteTab([saved], saved, path, FileOps.Real));
            Assert.Equal(path, saved.FilePath);
            Assert.False(saved.IsDirty);
        });
    }

    private static DocumentTab Tab(string text, string? path, bool dirty)
    {
        var tab = new DocumentTab { FilePath = path };
        tab.Editor.Text = text;
        tab.IsDirty = dirty;
        return tab;
    }

    /// <summary>A replace that fails the way ReplaceFile does with ERROR_UNABLE_TO_MOVE_REPLACEMENT
    /// and no backup name: the file is gone and the new text is still under the temp name.</summary>
    private sealed class HalfReplaceOps(bool moveFails) : FileOps
    {
        public override void Replace(string source, string target)
        {
            File.Delete(target);
            throw new IOException("Unable to move the replacement file to the file to be replaced.", unchecked((int)0x80070498));
        }

        public override void Move(string source, string target, bool overwrite)
        {
            if (moveFails)
                throw new IOException("The process cannot access the file because it is being used by another process.");
            base.Move(source, target, overwrite);
        }
    }

    /// <summary>A replace after which another program takes the file away for a moment, as a sync program or a share that drops does.</summary>
    private sealed class AwayAfterReplaceOps : FileOps
    {
        public string? Moved { get; private set; }

        public override void Replace(string source, string target)
        {
            base.Replace(source, target);
            Moved = target + ".away";
            File.Move(target, Moved);
        }
    }

    /// <summary>Notes each flush to disk and each replace or move, in order.</summary>
    private sealed class RecordingOps : FileOps
    {
        public List<string> Calls { get; } = new();

        public override FileStream Create(string path) => new RecordingStream(path, Calls);

        public override void Replace(string source, string target)
        {
            Calls.Add("replace");
            base.Replace(source, target);
        }

        public override void Move(string source, string target, bool overwrite)
        {
            Calls.Add("move");
            base.Move(source, target, overwrite);
        }
    }

    private sealed class RecordingStream(string path, List<string> calls)
        : FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read)
    {
        public override void Flush(bool flushToDisk)
        {
            if (flushToDisk)
                calls.Add("flush");
            base.Flush(flushToDisk);
        }
    }
}

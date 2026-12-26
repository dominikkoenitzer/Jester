using System.IO;
using System.Runtime.InteropServices;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A symbolic link stays a link: a save through it goes to the file it leads to, and the tab keeps the
/// name it was opened by. A file with a second name is not replaced without a question, since the
/// other name keeps the old text.
/// </summary>
public class LinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));
    private readonly string _data;
    private readonly string _links;

    public LinkTests()
    {
        _data = Directory.CreateDirectory(Path.Combine(_dir, "data")).FullName;
        _links = Directory.CreateDirectory(Path.Combine(_dir, "links")).FullName;
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [SymlinkFact]
    public void ASaveThroughALinkGoesToTheFileItLeadsTo()
    {
        string target = Write(_data, "a.txt", "old");
        string link = Link(_links, "a.txt", target);

        StaThread.Run(() =>
        {
            var tab = Tab("new", link);

            MainWindow.WriteTab([tab], tab, link, FileOps.Real);

            Assert.Equal("new", File.ReadAllText(target));
            Assert.Equal(target, new FileInfo(link).LinkTarget);
            Assert.Equal(link, tab.FilePath);
            Assert.Equal(DiskStamp.Of(target), tab.Disk);
            Assert.Equal([link], Directory.GetFiles(_links));
            Assert.Equal([target], Directory.GetFiles(_data));
        });
    }

    [SymlinkFact]
    public void ASaveThroughALinkToALinkGoesToTheLastFile()
    {
        string target = Write(_data, "a.txt", "old");
        string first = Link(_data, "first.txt", target);
        string link = Link(_links, "a.txt", first);

        MainWindow.SafeWrite(link, "new", new System.Text.UTF8Encoding(false), FileOps.Real);

        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal(first, new FileInfo(link).LinkTarget);
        Assert.Equal(target, new FileInfo(first).LinkTarget);
    }

    [SymlinkFact]
    public void ALinkWithARelativeTargetIsFollowedFromItsOwnFolder()
    {
        string target = Write(_data, "a.txt", "old");
        string link = Path.Combine(_links, "a.txt");
        File.CreateSymbolicLink(link, Path.Combine("..", "data", "a.txt"));

        MainWindow.SafeWrite(link, "new", new System.Text.UTF8Encoding(false), FileOps.Real);

        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal(Path.Combine("..", "data", "a.txt"), new FileInfo(link).LinkTarget);
        Assert.Equal(DiskStamp.Of(target), DiskStamp.Of(link));
    }

    [SymlinkFact]
    public void ALinkWhoseFileIsGoneGetsTheFileMadeAnewThere()
    {
        string target = Path.Combine(_data, "a.txt");
        string link = Link(_links, "a.txt", target);

        MainWindow.SafeWrite(link, "new", new System.Text.UTF8Encoding(false), FileOps.Real);

        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal(target, new FileInfo(link).LinkTarget);
    }

    [SymlinkFact]
    public void ALinkIntoAFolderThatIsGoneFailsWithASentenceAndStaysALink()
    {
        string target = Path.Combine(_dir, "gone", "a.txt");
        string link = Link(_links, "a.txt", target);

        var ex = Assert.ThrowsAny<Exception>(() => MainWindow.SafeWrite(link, "new", new System.Text.UTF8Encoding(false), FileOps.Real));

        Assert.Equal("The folder for a.txt no longer exists.", MainWindow.SaveFailure(link, ex));
        Assert.Equal(target, new FileInfo(link).LinkTarget);
        Assert.Equal([link], Directory.GetFiles(_links));
    }

    [SymlinkFact]
    public void ALinkInACircleFailsWithASentence()
    {
        string a = Path.Combine(_links, "a.txt");
        string b = Path.Combine(_links, "b.txt");
        File.CreateSymbolicLink(a, b);
        File.CreateSymbolicLink(b, a);

        var ex = Assert.ThrowsAny<Exception>(() => MainWindow.SafeWrite(a, "new", new System.Text.UTF8Encoding(false), FileOps.Real));

        Assert.Equal("a.txt leads back to itself, so it cannot be saved.", MainWindow.SaveFailure(a, ex));
        Assert.Equal(b, new FileInfo(a).LinkTarget);
        Assert.Equal(a, new FileInfo(b).LinkTarget);
    }

    [SymlinkFact]
    public void AChangeOfTheFileALinkLeadsToIsSeen()
    {
        string target = Write(_data, "a.txt", "old");
        string link = Link(_links, "a.txt", target);
        var before = DiskStamp.Of(link);
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(target).AddMinutes(-5));
        var linkTime = File.GetLastWriteTimeUtc(link);

        File.WriteAllText(target, "changed by another program");
        File.SetLastWriteTimeUtc(link, linkTime);

        Assert.Equal(DiskStamp.Of(target), DiskStamp.Of(link));
        Assert.NotEqual(before, DiskStamp.Of(link));
    }

    [SymlinkFact]
    public void AFileGoneBehindALinkIsGoneWhenItsOwnFolderIsThere()
    {
        string target = Write(_data, "a.txt", "the only copy");
        string link = Link(_links, "a.txt", target);

        StaThread.Run(() =>
        {
            var tab = Tab("the only copy", link);
            tab.IsDirty = false;
            File.Delete(target);

            var (_, look, _) = Assert.Single(MainWindow.RecheckFiles([tab]));

            Assert.Equal(DiskLook.Gone, look);
            Assert.True(tab.IsDirty);
        });
    }

    [SymlinkFact]
    public void AFileBehindALinkOnAFolderThatDoesNotAnswerIsNotGone()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_dir, "share")).FullName;
        string target = Write(folder, "a.txt", "words");
        string link = Link(_links, "a.txt", target);

        StaThread.Run(() =>
        {
            var tab = Tab("words", link);
            tab.IsDirty = false;
            Directory.Delete(folder, recursive: true);

            var (_, look, _) = Assert.Single(MainWindow.RecheckFiles([tab]));
            Assert.Equal(DiskLook.Unknown, look);
            Assert.False(tab.IsDirty);
            Assert.Throws<DirectoryNotFoundException>(() => MainWindow.WriteTab([tab], tab, link, FileOps.Real));
        });
    }

    [Fact]
    public void AFileWithASecondNameAsksBeforeItIsSaved()
    {
        string path = Write(_data, "a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Tab("new", path);

            Assert.Throws<FileHasOtherNamesException>(() => MainWindow.WriteTab([tab], tab, path, new NamedOps(2)));
            Assert.Equal("old", File.ReadAllText(path));

            MainWindow.WriteTab([tab], tab, path, new NamedOps(2), splitNames: true);
            Assert.Equal("new", File.ReadAllText(path));
        });
    }

    [Fact]
    public void AnOrdinaryFileIsSavedAsBefore()
    {
        string path = Write(_data, "a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Tab("new", path);

            MainWindow.WriteTab([tab], tab, path, new NamedOps(1));

            Assert.Equal("new", File.ReadAllText(path));
            Assert.Equal([path], Directory.GetFiles(_data));
        });
    }

    [WindowsFact]
    public void TwoHardNamesAskAndAYesLeavesTheFileOneName()
    {
        string path = Write(_data, "a.txt", "old");
        string other = Path.Combine(_links, "other.txt");
        Assert.True(CreateHardLinkW(other, path, IntPtr.Zero), "CreateHardLink failed");

        StaThread.Run(() =>
        {
            var tab = Tab("new", path);

            Assert.Throws<FileHasOtherNamesException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.Equal("old", File.ReadAllText(path));

            MainWindow.WriteTab([tab], tab, path, FileOps.Real, splitNames: true);
            Assert.Equal("new", File.ReadAllText(path));
            Assert.Equal("old", File.ReadAllText(other));
            Assert.Equal(1u, FileIdentity.Names(path));

            tab.Editor.Text = "newer";
            MainWindow.WriteTab([tab], tab, path, FileOps.Real);
            Assert.Equal("newer", File.ReadAllText(path));
        });
    }

    private static string Write(string folder, string name, string text)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static string Link(string folder, string name, string target)
    {
        string link = Path.Combine(folder, name);
        File.CreateSymbolicLink(link, target);
        return link;
    }

    private static DocumentTab Tab(string text, string path)
    {
        var tab = new DocumentTab { FilePath = path };
        tab.Editor.Text = text;
        tab.IsDirty = true;
        tab.Disk = DiskStamp.Of(path);
        return tab;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string newName, string existing, IntPtr security);

    /// <summary>Real file calls, with the count of names a test gives.</summary>
    private sealed class NamedOps(uint names) : FileOps
    {
        public override uint? Names(string path) => names;
    }
}

/// <summary>A test that makes symbolic links; skipped, never passed, where this machine does not allow that.</summary>
public sealed class SymlinkFactAttribute : FactAttribute
{
    private static readonly Lazy<bool> Allowed = new(() =>
    {
        string link = Path.Combine(Path.GetTempPath(), "jester_link_" + Guid.NewGuid().ToString("N"));
        try
        {
            File.CreateSymbolicLink(link, Path.GetTempPath());
            File.Delete(link);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    });

    public SymlinkFactAttribute()
    {
        if (!Allowed.Value)
            Skip = "This machine does not allow making symbolic links.";
    }
}

/// <summary>A test of what only Windows tells, like the number of names of a file.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Only Windows tells this.";
    }
}

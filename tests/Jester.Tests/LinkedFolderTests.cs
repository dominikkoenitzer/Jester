using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A link reached through a linked folder leads to the file the system opens: a relative target is followed
/// from the folder the link is really in, so a change of that file is seen and a save goes to it.
/// </summary>
public class LinkedFolderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public LinkedFolderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        // The folder link goes by itself first: .NET can fail on a junction inside a folder it deletes whole.
        if (Directory.Exists(In("alias", "proj")))
            Directory.Delete(In("alias", "proj"));
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [SymlinkFact]
    public void ALinkInALinkedFolderIsSeenAndSavedWhereTheSystemOpensIt()
    {
        string path = Example("old", Directory.CreateSymbolicLink);
        string real = In("real", "shared", "a.txt");

        StaThread.Run(() =>
        {
            Assert.Equal(real, FileIdentity.Target(path));
            var tab = Tab("mine", path);
            File.WriteAllText(real, "theirs, longer");

            Assert.Equal(DiskLook.Changed, MainWindow.StampLook(path, tab.Disk).Look);

            tab.Disk = DiskStamp.Of(path);
            MainWindow.WriteTab([tab], tab, path, FileOps.Real);

            Assert.Equal("mine", File.ReadAllText(real));
            Assert.Equal("mine", File.ReadAllText(path));
            Assert.Equal(DiskStamp.Of(real), tab.Disk);
            Assert.Equal(Path.Combine("..", "shared", "a.txt"), new FileInfo(In("real", "proj", "a.txt")).LinkTarget);
        });
    }

    [SymlinkFact]
    public void ASaveThroughALinkedFolderWritesNoSecondFile()
    {
        string path = Example("old", Directory.CreateSymbolicLink);
        string beside = Directory.CreateDirectory(In("alias", "shared")).FullName;

        StaThread.Run(() =>
        {
            var tab = Tab("new", path);

            MainWindow.WriteTab([tab], tab, path, FileOps.Real);

            Assert.Equal("new", File.ReadAllText(In("real", "shared", "a.txt")));
            Assert.Empty(Directory.GetFiles(beside));
        });
    }

    [SymlinkFact]
    public void ALinkInALinkedFolderWhoseFileIsMissingIsMadeWhereTheSystemWouldOpenIt()
    {
        string path = Example(null, Directory.CreateSymbolicLink);
        string real = In("real", "shared", "a.txt");

        Assert.Equal(real, FileIdentity.Target(path));
        MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), FileOps.Real);

        Assert.Equal("new", File.ReadAllText(real));
        Assert.Equal("new", File.ReadAllText(path));
    }

    [SymlinkFact]
    public void ALinkToALinkAcrossTwoLinkedFoldersLeadsToTheLastFile()
    {
        // alias/a.txt leads to deep/other/b.txt through the linked folder alias, and b.txt to far/shared/c.txt
        // through the linked folder deep/other; followed from the names, each would end in a folder that is not there.
        Directory.CreateDirectory(In("deep", "one"));
        Directory.CreateDirectory(In("far", "two"));
        Directory.CreateDirectory(In("far", "shared"));
        File.WriteAllText(In("far", "shared", "c.txt"), "old");
        Directory.CreateSymbolicLink(In("alias"), In("deep", "one"));
        Directory.CreateSymbolicLink(In("deep", "other"), In("far", "two"));
        File.CreateSymbolicLink(In("deep", "one", "a.txt"), Path.Combine("..", "other", "b.txt"));
        File.CreateSymbolicLink(In("far", "two", "b.txt"), Path.Combine("..", "shared", "c.txt"));
        string path = In("alias", "a.txt");

        Assert.Equal(In("far", "shared", "c.txt"), FileIdentity.Target(path));
        MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), FileOps.Real);

        Assert.Equal("new", File.ReadAllText(In("far", "shared", "c.txt")));
    }

    [SymlinkFact]
    public void AFolderLinkWrittenFromTheRootOfTheDriveStartsThere()
    {
        // On Windows the link names no drive; elsewhere a path from the root is a full one.
        string real = Directory.CreateDirectory(In("real")).FullName;
        Directory.CreateSymbolicLink(In("alias"), real[(Path.GetPathRoot(real)!.Length - 1)..]);
        File.CreateSymbolicLink(In("real", "a.txt"), "missing.txt");

        Assert.Equal(real, FileIdentity.RealFolder(In("alias")));
        Assert.Equal(In("real", "missing.txt"), FileIdentity.Target(In("alias", "a.txt")));
    }

    [SymlinkFact]
    public void AFileThatIsNoLinkInALinkedFolderKeepsThePathAsWritten()
    {
        Example("old", Directory.CreateSymbolicLink);
        File.WriteAllText(In("real", "proj", "b.txt"), "plain");

        Assert.Equal(In("alias", "proj", "b.txt"), FileIdentity.Target(In("alias", "proj", "b.txt")));
    }

    [Fact]
    public void TheFileTheSystemOpensDecidesWhenTheAnswerIsAnotherFile()
    {
        (ulong, ulong) one = (1, 10), other = (1, 11);
        Func<string?> unasked = () => throw new InvalidOperationException("Windows was asked for nothing here.");

        Assert.Equal("worked out", FileIdentity.Settle("worked out", one, one, unasked));
        Assert.Equal("worked out", FileIdentity.Settle("worked out", null, other, unasked));
        Assert.Equal("from windows", FileIdentity.Settle("worked out", one, other, () => "from windows"));
        Assert.Equal("from windows", FileIdentity.Settle("worked out", one, null, () => "from windows"));
        Assert.Null(FileIdentity.Settle("worked out", one, other, () => null));
    }

    [Fact]
    public void AFolderThatIsAMountedDiskLeadsToTheVolume()
    {
        Assert.Equal(@"\\?\Volume{0e5c}\", FileIdentity.Qualified(@"Volume{0e5c}\"));
        Assert.Equal(Path.Combine("..", "shared"), FileIdentity.Qualified(Path.Combine("..", "shared")));
    }

    [WindowsFact]
    public void AFinalPathKeepsItsPrefixOnlyWhereANameEndsInADotOrASpace()
    {
        Assert.Equal(@"C:\real\a.txt", FileIdentity.WithoutPrefix(@"\\?\C:\real\a.txt"));
        Assert.Equal(@"\\server\share\a.txt", FileIdentity.WithoutPrefix(@"\\?\UNC\server\share\a.txt"));
        Assert.Equal(@"\\?\C:\real\a.txt.", FileIdentity.WithoutPrefix(@"\\?\C:\real\a.txt."));
    }

    [Fact]
    public void ALinkThatCannotBeNamedIsReportedInOneSentence()
    {
        Assert.Equal("It is not clear which file a.txt leads to, so it cannot be saved.",
            MainWindow.SaveFailure(In("a.txt"), new LinkUnresolvedException()));
    }

    [WindowsLinkFact]
    public void OnWindowsALinkInALinkedFolderLeadsToTheFileTheSystemOpens() =>
        SavesTheFileTheSystemOpens(Example("old", Directory.CreateSymbolicLink));

    [WindowsLinkFact]
    public void OnWindowsALinkInAJunctionLeadsToTheFileTheSystemOpens()
    {
        // Windows follows a relative link in a junction from where the junction is, not from the folder it leads to.
        string path = Example("other", Junction);
        Directory.CreateDirectory(In("alias", "shared"));
        File.WriteAllText(In("alias", "shared", "a.txt"), "old");

        SavesTheFileTheSystemOpens(path);

        Assert.Equal("other", File.ReadAllText(In("real", "shared", "a.txt")));
    }

    [WindowsLinkFact]
    public void OnWindowsALinkInAJunctionWhoseFileIsMissingLeavesTheFileBesideTheRealFolderAlone()
    {
        string path = Example("other", Junction);
        Directory.CreateDirectory(In("alias", "shared"));

        Assert.Throws<FileNotFoundException>(() => File.ReadAllText(path));
        Assert.Null(DiskStamp.Of(path));
        MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), FileOps.Real);

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Equal("new", File.ReadAllText(In("alias", "shared", "a.txt")));
        Assert.Equal("other", File.ReadAllText(In("real", "shared", "a.txt")));
    }

    // Assumes no rule for "..": the answer is compared with what the system opens by the path.
    private static void SavesTheFileTheSystemOpens(string path)
    {
        Assert.Equal("old", File.ReadAllText(path));
        string target = FileIdentity.Target(path);
        // A look has half a second, which a busy machine can use up, so it gets more than one.
        var ids = FileIdentity.Of([path, target]);
        for (int i = 0; i < 20 && (ids[0] is null || ids[1] is null); i++)
            ids = FileIdentity.Of([path, target]);
        Assert.NotNull(ids[0]);
        Assert.Equal(ids[0], ids[1]);

        StaThread.Run(() =>
        {
            var tab = Tab("new", path);
            MainWindow.WriteTab([tab], tab, path, FileOps.Real);

            Assert.Equal("new", File.ReadAllText(path));
            Assert.Equal(DiskStamp.Of(path), tab.Disk);
        });
    }

    // The folder alias/proj leads to real/proj, and a.txt in it is a link to ../shared/a.txt.
    private string Example(string? text, Func<string, string, FileSystemInfo> folderLink)
    {
        Directory.CreateDirectory(In("real", "proj"));
        Directory.CreateDirectory(In("real", "shared"));
        Directory.CreateDirectory(In("alias"));
        if (text is not null)
            File.WriteAllText(In("real", "shared", "a.txt"), text);
        File.CreateSymbolicLink(In("real", "proj", "a.txt"), Path.Combine("..", "shared", "a.txt"));
        folderLink(In("alias", "proj"), In("real", "proj"));
        return In("alias", "proj", "a.txt");
    }

    private string In(params string[] parts) => Path.Combine([_dir, .. parts]);

    private static DirectoryInfo Junction(string link, string target)
    {
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
        return new DirectoryInfo(link);
    }

    private static DocumentTab Tab(string text, string path)
    {
        var tab = new DocumentTab { FilePath = path };
        tab.Editor.Text = text;
        tab.IsDirty = true;
        tab.Disk = DiskStamp.Of(path);
        return tab;
    }
}

/// <summary>A test of links on Windows, where folder links, junctions and the rule for ".." are the system's own.</summary>
public sealed class WindowsLinkFactAttribute : FactAttribute
{
    public WindowsLinkFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Only Windows tells this.";
        else if (new SymlinkFactAttribute().Skip is { } skip)
            Skip = skip;
    }
}

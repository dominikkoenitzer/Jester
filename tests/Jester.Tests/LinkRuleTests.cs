using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Windows follows a relative link from a name in which a folder link is replaced by where it leads, while a junction
/// stays as written unless its own target runs through a folder link. Each test first asks Windows which file it opens.
/// </summary>
public class LinkRuleTests : IDisposable
{
    private static readonly string Up = Path.Combine("..", "shared", "a.txt");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public LinkRuleTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Unlink(new DirectoryInfo(_dir));
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [WindowsLinkFact]
    public void AFolderLinkInAJunction()
    {
        FileLink("far", "sub");
        FolderLink(In("real", "sub"), In("far", "sub"));
        Junction(In("alias"), In("real"));

        OpensAndSavesOnly(In("alias", "sub", "a.txt"), In("far", "shared", "a.txt"), In("real", "shared", "a.txt"));
    }

    [WindowsLinkFact]
    public void ARelativeFolderLinkInAJunction()
    {
        FileLink("one", "far", "sub");
        FileLink("two", "far", "sub");
        FolderLink(In("two", "real", "sub"), Path.Combine("..", "far", "sub"));
        Junction(In("one", "alias"), In("two", "real"));

        OpensAndSavesOnly(In("one", "alias", "sub", "a.txt"), In("one", "far", "shared", "a.txt"), In("two", "far", "shared", "a.txt"));
    }

    [WindowsLinkFact]
    public void AJunctionInAFolderLink()
    {
        FileLink("far", "sub");
        Junction(In("real", "sub"), In("far", "sub"));
        FolderLink(In("top", "alias"), In("real"));

        OpensAndSavesOnly(In("top", "alias", "sub", "a.txt"), In("real", "shared", "a.txt"), In("far", "shared", "a.txt"), In("top", "shared", "a.txt"));
    }

    [WindowsLinkFact]
    public void AJunctionThatRunsThroughAFolderLink()
    {
        FileLink("real", "proj");
        FolderLink(In("top", "link"), In("real"));
        Junction(In("alias", "proj"), In("top", "link", "proj"));

        OpensAndSavesOnly(In("alias", "proj", "a.txt"), In("real", "shared", "a.txt"), In("alias", "shared", "a.txt"), In("top", "shared", "a.txt"));
    }

    [WindowsLinkFact]
    public void AJunctionThatRunsThroughAJunction()
    {
        FileLink("real", "proj");
        Junction(In("top", "link"), In("real"));
        Junction(In("alias", "proj"), In("top", "link", "proj"));

        OpensAndSavesOnly(In("alias", "proj", "a.txt"), In("alias", "shared", "a.txt"), In("real", "shared", "a.txt"), In("top", "shared", "a.txt"));
    }

    [WindowsLinkFact]
    public void AJunctionThatRunsThroughAJunctionAndThenAFolderLink()
    {
        FileLink("real", "proj");
        FolderLink(In("top", "link"), In("real"));
        Junction(In("mid", "proj"), In("top", "link", "proj"));
        Junction(In("alias", "proj"), In("mid", "proj"));

        OpensAndSavesOnly(In("alias", "proj", "a.txt"), In("real", "shared", "a.txt"), In("alias", "shared", "a.txt"), In("mid", "shared", "a.txt"));
    }

    [WindowsLinkFact]
    public void AJunctionThatRunsThroughAFolderLinkToAJunction()
    {
        FileLink("real", "in", "proj");
        Junction(In("mid", "jump"), In("real", "in"));
        FolderLink(In("top", "link"), In("mid", "jump"));
        Junction(In("alias", "sub"), In("top", "link"));

        OpensAndSavesOnly(In("alias", "sub", "proj", "a.txt"), In("mid", "jump", "shared", "a.txt"), In("alias", "shared", "a.txt"), In("top", "shared", "a.txt"));
    }

    [WindowsLinkFact]
    public void AJunctionThatRunsThroughARelativeFolderLink()
    {
        FileLink("real", "proj");
        FolderLink(In("top", "link"), Path.Combine("..", "real"));
        Junction(In("alias", "proj"), In("top", "link", "proj"));

        string path = In("alias", "proj", "a.txt");
        string[] places = [In("alias", "shared", "a.txt"), In("real", "shared", "a.txt"), In("top", "shared", "a.txt")];
        foreach (string place in places)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(place)!);
            File.WriteAllText(place, place);
        }
        string opened = File.ReadAllText(path);
        Assert.Equal(opened, FileIdentity.Target(path), ignoreCase: true);

        File.Delete(opened);
        Assert.Throws<LinkUnresolvedException>(() => MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), FileOps.Real));
        Assert.False(File.Exists(opened));
        Assert.All(places.Where(place => place != opened), place => Assert.Equal(place, File.ReadAllText(place)));
    }

    [WindowsLinkFact]
    public void AMissingFileBehindAShareIsNotGuessed()
    {
        // The share is this machine's own, reached through a folder link, so the path itself begins with a drive.
        FileLink("real", "proj");
        Junction(In("srv", "proj"), In("real", "proj"));
        FolderLink(In("link"), @"\\localhost\" + In("srv").Replace(':', '$'));
        Directory.CreateDirectory(In("srv", "shared"));
        Directory.CreateDirectory(In("real", "shared"));
        string path = In("link", "proj", "a.txt");
        Assert.NotNull(new FileInfo(path).LinkTarget);

        Assert.Throws<LinkUnresolvedException>(() => FileIdentity.Target(path));
        Assert.Throws<LinkUnresolvedException>(() => MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), FileOps.Real));
        Assert.False(File.Exists(In("srv", "shared", "a.txt")));
        Assert.False(File.Exists(In("real", "shared", "a.txt")));
    }

    [WindowsLinkFact]
    public void AJunctionBehindALongPath()
    {
        string deep = In([.. "abcd".Select(letter => new string(letter, 70))]);
        FileLink("real", "proj");
        Directory.CreateDirectory(deep);
        FolderJunction.Make(@"\\?\" + Path.Combine(deep, "proj"), In("real", "proj"));

        OpensAndSavesOnly(Path.Combine(deep, "proj", "a.txt"), Path.Combine(deep, "shared", "a.txt"), In("real", "shared", "a.txt"));
    }

    [WindowsLinkFact]
    public void AJunctionInAFolderThatMayNotBeListed()
    {
        FileLink("real", "proj");
        Junction(In("alias", "proj"), In("real", "proj"));
        Icacls("/deny", "*S-1-1-0:(RD)");
        try
        {
            OpensAndSavesOnly(In("alias", "proj", "a.txt"), In("alias", "shared", "a.txt"), In("real", "shared", "a.txt"));
        }
        finally
        {
            Icacls("/remove:d", "*S-1-1-0");
        }
    }

    [WindowsLinkFact]
    public void TheFolderOfAFolderLinkInAJunctionIsTheOneWindowsLeadsTo()
    {
        Directory.CreateDirectory(In("real", "proj"));
        FolderLink(In("real", "proj", "docs"), Path.Combine("..", "shared"));
        Junction(In("alias", "proj"), In("real", "proj"));
        Directory.CreateDirectory(In("real", "shared"));
        Assert.False(Directory.Exists(In("alias", "shared")));
        Assert.Throws<DirectoryNotFoundException>(() => File.WriteAllText(In("alias", "proj", "docs", "a.txt"), "x"));

        Assert.Equal(In("alias", "shared"), FileIdentity.RealFolder(In("alias", "proj", "docs")));
    }

    [Fact]
    public void ALookThatFailsOrFindsAnotherKindOfLinkIsNoAnswer()
    {
        Assert.True(FileIdentity.IsJunction(0xA0000003));
        Assert.False(FileIdentity.IsJunction(0xA000000C));
        Assert.Throws<LinkUnresolvedException>(() => FileIdentity.IsJunction(null));
        Assert.Throws<LinkUnresolvedException>(() => FileIdentity.IsJunction(0x80000017));
    }

    [WindowsFact]
    public void AShareIsKnownByItsRoot()
    {
        Assert.True(FileIdentity.OnShare(@"\\server\share\a"));
        Assert.True(FileIdentity.OnShare(@"\\?\UNC\server\share\a"));
        Assert.False(FileIdentity.OnShare(@"\\?\C:\a"));
        Assert.False(FileIdentity.OnShare(Path.GetTempPath()));
    }

    // Windows opens the file at the first place and none of the others; with that one missing, a save makes it and leaves the others alone.
    private static void OpensAndSavesOnly(string path, string opened, params string[] others)
    {
        foreach (string place in others.Prepend(opened))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(place)!);
            File.WriteAllText(place, place);
        }
        Assert.Equal(opened, File.ReadAllText(path));
        File.Delete(opened);

        Assert.Equal(opened, FileIdentity.Target(path));
        MainWindow.SafeWrite(path, "new", new UTF8Encoding(false), FileOps.Real);

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Equal("new", File.ReadAllText(opened));
        Assert.All(others, other => Assert.Equal(other, File.ReadAllText(other)));
    }

    private string In(params string[] parts) => Path.Combine([_dir, .. parts]);

    private void FileLink(params string[] folder)
    {
        Directory.CreateDirectory(In(folder));
        File.CreateSymbolicLink(Path.Combine(In(folder), "a.txt"), Up);
    }

    private static void FolderLink(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Directory.CreateSymbolicLink(link, target);
    }

    private static void Junction(string link, string target) => FolderJunction.Make(link, target);

    private void Icacls(string action, string who)
    {
        using var icacls = Process.Start(new ProcessStartInfo("icacls.exe", $"\"{In("alias")}\" {action} {who}")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        icacls.StandardOutput.ReadToEnd();
        icacls.WaitForExit();
        Assert.Equal(0, icacls.ExitCode);
    }

    // Links go one by one, so that no delete goes through one.
    private static void Unlink(DirectoryInfo folder)
    {
        foreach (var sub in folder.GetDirectories())
        {
            if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                sub.Delete();
            else
                Unlink(sub);
        }
    }
}

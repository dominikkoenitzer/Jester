using System.IO;
using Xunit;

namespace Jester.Tests;

/// <summary>Find in Files through folder links: each real folder is searched once, so a link that leads back up ends.</summary>
public class FindInFilesLinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public FindInFilesLinkTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        // A recursive delete takes a link away without going into the folder it leads to.
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [SymlinkFact]
    public void AFolderLinkThatLeadsBackUpIsSearchedOnce()
    {
        string real = Directory.CreateDirectory(Path.Combine(_dir, "real")).FullName;
        File.WriteAllText(Path.Combine(real, "f.txt"), "needle");
        Directory.CreateSymbolicLink(Path.Combine(real, "loop"), real);

        var result = Assert.Single(MainWindow.SearchFolder(_dir, "needle", ["*"], false, true));

        Assert.Equal(Path.Combine(real, "f.txt"), result.FilePath);
    }

    [SymlinkFact]
    public void AFolderLinkedTwiceIsSearchedOnce()
    {
        string real = Directory.CreateDirectory(Path.Combine(_dir, "a")).FullName;
        File.WriteAllText(Path.Combine(real, "f.txt"), "needle");
        Directory.CreateSymbolicLink(Path.Combine(_dir, "b"), real);

        Assert.Single(MainWindow.SearchFolder(_dir, "needle", ["*"], false, true));
    }

    [SymlinkFact]
    public void AFolderLinkToAnotherFolderIsStillSearched()
    {
        string other = Directory.CreateDirectory(Path.Combine(_dir, "other")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(_dir, "root")).FullName;
        File.WriteAllText(Path.Combine(other, "f.txt"), "needle");
        Directory.CreateSymbolicLink(Path.Combine(root, "link"), other);

        var result = Assert.Single(MainWindow.SearchFolder(root, "needle", ["*"], false, true));

        Assert.Equal(Path.Combine(root, "link", "f.txt"), result.FilePath);
    }
}

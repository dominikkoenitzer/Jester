using System.IO;
using Xunit;

namespace Jester.Tests;

/// <summary>Three small texts: a read-only file is called so when a save over it fails, a missing recent file gets the
/// sentence opening it would get, and the status bar counts one char and one line in the singular.</summary>
public class SmallTextTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            foreach (string file in Directory.GetFiles(_dir))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_dir, recursive: true);
        }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ASaveOverAFileMarkedReadOnlySaysItIsReadOnly()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "kept");
        File.SetAttributes(path, FileAttributes.ReadOnly);

        Assert.Equal("a.txt is read-only.", MainWindow.SaveFailure(path, new UnauthorizedAccessException("Access to the path is denied.")));
    }

    [SymlinkFact]
    public void ASaveThroughALinkToAFileMarkedReadOnlySaysItIsReadOnly()
    {
        Directory.CreateDirectory(_dir);
        string target = Path.Combine(_dir, "b.txt");
        File.WriteAllText(target, "kept");
        File.SetAttributes(target, FileAttributes.ReadOnly);
        string link = Path.Combine(_dir, "a.txt");
        File.CreateSymbolicLink(link, target);

        Assert.Equal("a.txt is read-only.", MainWindow.SaveFailure(link, new UnauthorizedAccessException("Access to the path is denied.")));
    }

    [Fact]
    public void AMissingRecentFileGetsTheSentenceOpeningItWouldGet()
    {
        string path = Path.Combine(_dir, "a.txt");

        Assert.Equal("Could not find a.txt.", MainWindow.RecentFileGone(path));
    }

    [Theory]
    [InlineData(0, 1, "0 chars  ·  1 line")]
    [InlineData(1, 1, "1 char  ·  1 line")]
    [InlineData(2, 2, "2 chars  ·  2 lines")]
    [InlineData(1, 3, "1 char  ·  3 lines")]
    public void TheStatusBarCountsOneInTheSingular(int chars, int lines, string expected)
    {
        Assert.Equal(expected, MainWindow.DocumentInfo(chars, lines));
    }

    [Fact]
    public void TheStatusBarsFirstTextSaysOneLine()
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Jester.sln")))
            dir = Path.GetDirectoryName(dir)!;

        Assert.Contains("x:Name=\"DocInfo\" HorizontalAlignment=\"Left\" Text=\"0 chars · 1 line\" ", File.ReadAllText(Path.Combine(dir, "MainWindow.xaml")));
    }
}

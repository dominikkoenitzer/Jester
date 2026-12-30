using System.IO;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A file named on the command line that does not look like text gets the question a file opened
/// later gets, once the window is up; the files of the last session are not asked about again.
/// </summary>
public class StartupFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public StartupFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AnArgumentWithADashOrASlashIsAFileToo()
    {
        Assert.Equal(["-draft.txt", "/temp/a.txt", "b.txt"],
            MainWindow.CommandLineFiles(["Jester.exe", "-draft.txt", "/temp/a.txt", "b.txt"]));
    }

    [Fact]
    public void ABinaryFileFromTheCommandLineIsAskedAbout()
    {
        string path = Path.Combine(_dir, "picture.png");
        File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47, 0x00, 0x00, 0x00, 0x0D]);

        Assert.True(MainWindow.AskAtStart(MainWindow.ReadFile(path).Text, fromSession: false));
    }

    [Fact]
    public void ABinaryFileOfTheLastSessionIsNotAskedAboutAgain()
    {
        string path = Path.Combine(_dir, "picture.png");
        File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47, 0x00, 0x00, 0x00, 0x0D]);

        Assert.False(MainWindow.AskAtStart(MainWindow.ReadFile(path).Text, fromSession: true));
    }

    [Fact]
    public void AFileNamedTwiceWaitsForTheQuestionOnce()
    {
        string path = Path.Combine(_dir, "picture.png");
        File.WriteAllBytes(path, [0x89, 0x50, 0x00]);

        Assert.True(MainWindow.Waiting([path], Path.Combine(_dir, ".", "picture.png")));
        Assert.False(MainWindow.Waiting([path], Path.Combine(_dir, "other.png")));
    }

    [Fact]
    public void WithAFileStillWaitingTheFileBeforeItGetsTheFocus()
    {
        string text = Path.Combine(_dir, "a.txt");
        string binary = Path.Combine(_dir, "b.png");

        Assert.Equal(text, MainWindow.RequestedFile([text, binary], [binary]));
        Assert.Equal(binary, MainWindow.RequestedFile([text, binary], []));
        Assert.Null(MainWindow.RequestedFile([binary], [binary]));
    }

    [Fact]
    public void ATextFileFromTheCommandLineOpensWithoutAQuestion()
    {
        string path = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(path, "notes");

        Assert.False(MainWindow.AskAtStart(MainWindow.ReadFile(path).Text, fromSession: false));
    }
}

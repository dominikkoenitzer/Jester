using System.IO;
using System.Text.Json;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// What cannot be opened at the start is named, in one text once the window is up: files given at the start and tabs of the
/// last session alike, each once, with the sessions that could not be read and the texts carried. A file of the last session
/// whose folder and drive do not answer is carried on and named the first time only; one that is truly gone is named and dropped.
/// </summary>
public class StartupMessageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AMissingSessionFileAndAFileTooLargeFromTheStartAreInOneText()
    {
        string missing = Path.Combine(_dir, "gone.txt");
        string large = Path.Combine(_dir, "large.log");

        string? text = MainWindow.StartupMessage(
            [(missing, new FileNotFoundException(null, missing)), (large, new FileTooLargeException(3L * 1024 * 1024 * 1024))], [], [], []);

        Assert.Equal("Could not find gone.txt.\nlarge.log is 3.0 GB, which is too large to open.", text);
    }

    [Fact]
    public void WhenAllWentWellThereIsNoText()
    {
        Assert.Null(MainWindow.StartupMessage([], [], [], []));
    }

    [Fact]
    public void TheSameFileFromTheSessionAndTheStartIsNamedOnce()
    {
        string missing = Path.Combine(_dir, "gone.txt");

        string? text = MainWindow.StartupMessage(
            [(missing, new FileNotFoundException(null, missing)), (missing.ToUpperInvariant(), new FileNotFoundException(null, missing))], [], [], []);

        Assert.Equal("Could not find gone.txt.", text);
    }

    [Fact]
    public void TheSessionsThatCouldNotBeReadAndTheTextsCarriedAreInTheSameText()
    {
        string unreadable = Path.Combine(_dir, "a.json.unreadable");
        var carried = new SessionTab { Path = Path.Combine(_dir, "notes.txt"), Text = "kept" };

        string? text = MainWindow.StartupMessage([], [], [new UnreadSession(unreadable, UnreadKind.Damaged)], [carried]);

        Assert.Equal($"A stored session could not be read, so it is kept as a.json.unreadable in {_dir}.\n" +
            "notes.txt could not be opened, so its text is kept for the next start.", text);
    }

    [Fact]
    public void AFileOnADriveThatDoesNotAnswerIsCarriedAndTheSecondStartSaysNothing()
    {
        string path = Path.Combine("Q:" + Path.DirectorySeparatorChar, "notes", "todo.txt");
        var stored = new SessionTab { Path = path, Caret = 4 };

        var (carried, named) = MainWindow.NotOpened(stored, missing: true, MainWindow.MissingLook(folderThere: false, rootThere: false));

        Assert.True(named);
        Assert.Equal(path, carried!.Path);
        Assert.Equal("todo.txt cannot be reached just now, so it is kept and opens again at a later start.",
            MainWindow.StartupMessage([], [carried.Path!], [], []));

        // In the next session, and from there in the start after it.
        var session = MainWindow.CaptureSession([], 0, DateTime.UtcNow, [carried]);
        var next = Assert.Single(JsonSerializer.Deserialize<SessionSnapshot>(JsonSerializer.Serialize(session))!.Tabs);
        Assert.Null(next.Text);

        var (again, namedAgain) = MainWindow.NotOpened(next, missing: true, MainWindow.MissingLook(folderThere: false, rootThere: false));

        Assert.NotNull(again);
        Assert.False(namedAgain);
    }

    [Fact]
    public void AFileWhoseFolderIsDeletedOnADriveThatAnswersIsNamedAndDropped()
    {
        var stored = new SessionTab { Path = Path.Combine(_dir, "deleted folder", "todo.txt") };

        var (carried, named) = MainWindow.NotOpened(stored, missing: true, MainWindow.MissingLook(folderThere: false, rootThere: true));

        Assert.Null(carried);
        Assert.True(named);
    }
}

using System.IO;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Open Recent drops an entry only for a file that is gone while its folder, or the drive or share it was on,
/// answers. A file on a drive that is away for the moment keeps its entry, as the session does with its tab.
/// </summary>
public class RecentDriveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public RecentDriveTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AFileOnADriveThatIsAwayKeepsItsEntry()
    {
        string path = NoDrive.File(_dir, "a.txt");

        Assert.False(MainWindow.GoneForGood(path, NoDrive.Ops));
        Assert.False(MainWindow.GoneForGood(path, NoDrive.Ops));
    }

    [Fact]
    public void AFileDeletedFromAFolderThatIsThereLosesItsEntry()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "notes");
        Assert.False(MainWindow.GoneForGood(path, FileOps.Real));

        File.Delete(path);

        Assert.True(MainWindow.GoneForGood(path, FileOps.Real));
    }

    [Fact]
    public void AFileGoneWithItsFolderWhileTheDriveAnswersLosesItsEntry()
    {
        string folder = Path.Combine(_dir, "notes");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "a.txt");
        File.WriteAllText(path, "notes");

        Directory.Delete(folder, recursive: true);

        Assert.True(MainWindow.GoneForGood(path, FileOps.Real));
    }

    [Fact]
    public void AFolderAtThePathIsNoFileButItsDriveAnswers()
    {
        string path = Path.Combine(_dir, "a.txt");
        Directory.CreateDirectory(path);

        Assert.True(MainWindow.GoneForGood(path, FileOps.Real));
    }
}

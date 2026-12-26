using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A file that went together with its folder is gone while the drive or share it was on answers: the tab
/// is unsaved, the session keeps its text, and a yes to saving it there again makes the folder anew.
/// A drive that does not answer tells nothing.
/// </summary>
public class FolderGoneTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public FolderGoneTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AFileGoneWithItsFolderIsKeptAndAYesBringsBackFolderAndFile()
    {
        string folder = Path.Combine(_dir, "notes", "week");
        string path = Write(folder, "a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            Directory.Delete(Path.Combine(_dir, "notes"), recursive: true);

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));
            Assert.Equal(DiskLook.Gone, look);
            Assert.True(tab.IsDirty);
            Assert.Equal("the only copy", Assert.Single(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow).Tabs).Text);

            var ask = MainWindow.CloseQuestion(tab, look, now);
            Assert.Equal(CloseAsk.SaveAgain, ask);
            MainWindow.WriteTab([tab], tab, path, FileOps.Real, recreate: MainWindow.TakeYes(tab, ask, now));

            Assert.Equal("the only copy", File.ReadAllText(path));
            Assert.False(tab.IsDirty);
        });
    }

    [Fact]
    public void SavingAFileGoneWithItsFolderAsksAndOnlyAYesMakesTheFolder()
    {
        string folder = Path.Combine(_dir, "notes");
        string path = Write(folder, "a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Clean("mine", path);
            tab.IsDirty = true;
            Directory.Delete(folder, recursive: true);

            var asked = Assert.Throws<FileChangedOnDiskException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
            Assert.True(asked.Deleted);
            Assert.False(Directory.Exists(folder));

            MainWindow.WriteTab([tab], tab, path, FileOps.Real, recreate: MainWindow.TakeOverwriteYes(tab, asked));

            Assert.Equal("mine", File.ReadAllText(path));
            Assert.False(tab.IsDirty);
        });
    }

    [Fact]
    public void AFolderThatCannotBeMadeKeepsTheTextUnsavedAndSaysSo()
    {
        string folder = Path.Combine(_dir, "notes");
        string path = Write(folder, "a.txt", "the only copy");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            Directory.Delete(folder, recursive: true);
            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));
            bool recreate = MainWindow.TakeYes(tab, MainWindow.CloseQuestion(tab, look, now), now);

            var ex = Assert.Throws<FolderNotMadeException>(() => MainWindow.WriteTab([tab], tab, path, new NoRightOps(), recreate: recreate));

            Assert.Equal("The folder for a.txt could not be made again, so it is not saved.", MainWindow.SaveFailure(path, ex));
            Assert.True(tab.IsDirty);
            Assert.Equal(path, tab.FilePath);
            Assert.Equal("the only copy", tab.Editor.Text);
            Assert.False(Directory.Exists(folder));
        });
    }

    [Fact]
    public void ASaveThatStopsAtAnotherQuestionLeavesNoFolderBehind()
    {
        string folder = Path.Combine(_dir, "notes", "week");
        string path = Write(folder, "a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Clean("Grüße 日本", path);
            tab.Encoding = MainWindow.ReopenEncoding("windows-1252");
            tab.IsDirty = true;
            Directory.Delete(Path.Combine(_dir, "notes"), recursive: true);

            Assert.Throws<EncoderFallbackException>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real, recreate: true));

            Assert.False(Directory.Exists(Path.Combine(_dir, "notes")));
            Assert.True(tab.IsDirty);
        });
    }

    [Fact]
    public void AFolderAnotherProgramMadeMeanwhileIsNotRemovedWhenTheSaveStops()
    {
        string folder = Path.Combine(_dir, "notes");
        string path = Write(folder, "a.txt", "old");

        StaThread.Run(() =>
        {
            var tab = Clean("Grüße \u65E5\u672C", path);
            tab.Encoding = MainWindow.ReopenEncoding("windows-1252");
            tab.IsDirty = true;
            File.Delete(path);

            Assert.Throws<EncoderFallbackException>(() => MainWindow.WriteTab([tab], tab, path, new LateFolderOps(folder), recreate: true));

            Assert.True(Directory.Exists(folder));
        });
    }

    [WindowsFact]
    public void AFolderThatLeadsToADriveThatDoesNotAnswerTellsNothing()
    {
        string far = Path.GetDirectoryName(NoDrive.File(_dir, "a.txt"))!;
        string folder = Path.Combine(_dir, "data");
        FolderJunction.Make(folder, far);
        try
        {
            Assert.Equal(far, new DirectoryInfo(folder).LinkTarget);
            string path = Path.Combine(folder, "a.txt");

            StaThread.Run(() =>
            {
                var tab = Clean("words", path);
                tab.Disk = new DiskStamp(1, 5);

                var (_, look, _) = Assert.Single(MainWindow.RecheckFiles([tab]));

                Assert.Equal(DiskLook.Unknown, look);
                Assert.False(tab.IsDirty);
            });
        }
        finally
        {
            // Only the link goes: a delete that is not recursive does not follow it.
            Directory.Delete(folder);
        }
    }

    [Fact]
    public void AFolderRenamedAndNamedBackWithTheSameBytesIsSavedAgain()
    {
        string folder = Path.Combine(_dir, "notes");
        string path = Write(folder, "a.txt", "words");

        StaThread.Run(() =>
        {
            var tab = Clean("words", path);
            Directory.Move(folder, folder + " old");
            var (_, away, _) = Assert.Single(MainWindow.RecheckFiles([tab]));
            Assert.Equal(DiskLook.Gone, away);
            Assert.True(tab.IsDirty);
            Assert.Equal("words", Assert.Single(MainWindow.CaptureSession([tab], 0, DateTime.UtcNow).Tabs).Text);

            Directory.Move(folder + " old", folder);
            var (_, back, _) = Assert.Single(MainWindow.RecheckFiles([tab]));

            Assert.Equal(DiskLook.Same, back);
            Assert.False(tab.IsDirty);
            Assert.False(tab.FileGone);
        });
    }

    [Fact]
    public void ADriveThatDoesNotAnswerTellsNothing()
    {
        Assert.Equal(DiskLook.Unknown, MainWindow.MissingLook(folderThere: false, rootThere: false));
        Assert.Equal(DiskLook.Gone, MainWindow.MissingLook(folderThere: false, rootThere: true));
        Assert.Equal(DiskLook.Gone, MainWindow.MissingLook(folderThere: true, rootThere: true));

        string path = NoDrive.File(_dir, "a.txt");
        StaThread.Run(() =>
        {
            var tab = Clean("words", path);
            tab.Disk = new DiskStamp(1, 5);

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab], NoDrive.Ops));

            Assert.Equal(DiskLook.Unknown, look);
            Assert.False(tab.IsDirty);
            Assert.Equal(CloseAsk.Nothing, MainWindow.CloseQuestion(tab, look, now));
            tab.IsDirty = true;
            Assert.Throws<DirectoryNotFoundException>(() => MainWindow.WriteTab([tab], tab, path, NoDrive.Ops));
        });
    }

    [SymlinkFact]
    public void AFileBehindALinkGoneWithItsFolderIsKeptAndSavedThereAgain()
    {
        string folder = Path.Combine(_dir, "data");
        string target = Write(folder, "a.txt", "the only copy");
        string link = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "links")).FullName, "a.txt");
        File.CreateSymbolicLink(link, target);

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", link);
            Directory.Delete(folder, recursive: true);

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));
            Assert.Equal(DiskLook.Gone, look);
            Assert.True(tab.IsDirty);

            var ask = MainWindow.CloseQuestion(tab, look, now);
            Assert.Equal(CloseAsk.SaveAgain, ask);
            MainWindow.WriteTab([tab], tab, link, FileOps.Real, recreate: MainWindow.TakeYes(tab, ask, now));

            Assert.Equal("the only copy", File.ReadAllText(target));
            Assert.Equal(target, new FileInfo(link).LinkTarget);
        });
    }

    [SymlinkFact]
    public void AFolderLinkWhoseFolderIsGoneGetsThatFolderMadeAnewAndStaysALink()
    {
        string data = Path.Combine(_dir, "data", "week");
        Write(data, "a.txt", "the only copy");
        string alias = Path.Combine(_dir, "alias");
        Directory.CreateSymbolicLink(alias, data);
        string path = Path.Combine(alias, "a.txt");

        StaThread.Run(() =>
        {
            var tab = Clean("the only copy", path);
            Directory.Delete(Path.Combine(_dir, "data"), recursive: true);

            var (_, look, now) = Assert.Single(MainWindow.RecheckFiles([tab]));
            Assert.Equal(DiskLook.Gone, look);
            Assert.True(tab.IsDirty);
            MainWindow.WriteTab([tab], tab, path, FileOps.Real, recreate: MainWindow.TakeYes(tab, MainWindow.CloseQuestion(tab, look, now), now));

            Assert.Equal("the only copy", File.ReadAllText(Path.Combine(data, "a.txt")));
            Assert.Equal(data, new DirectoryInfo(alias).LinkTarget);
            Assert.False(tab.IsDirty);
        });
    }

    private static string Write(string folder, string name, string text)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static DocumentTab Clean(string text, string path)
    {
        var tab = new DocumentTab { FilePath = path, Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) };
        tab.Editor.Text = text;
        tab.Disk = DiskStamp.Of(path);
        return tab;
    }

    /// <summary>Real file calls that first see the folder missing, as before another program made it again.</summary>
    private sealed class LateFolderOps(string folder) : FileOps
    {
        private bool _seen;

        public override bool FolderExists(string path)
        {
            if (path != folder || _seen)
                return base.FolderExists(path);
            _seen = true;
            return false;
        }
    }

    /// <summary>Real file calls, without the right to make a folder.</summary>
    private sealed class NoRightOps : FileOps
    {
        public override void CreateFolder(string path) =>
            throw new UnauthorizedAccessException("Access to the path is denied.");
    }
}

/// <summary>A drive or share that does not answer. On Windows a drive letter that no drive has; elsewhere every
/// path has a root that answers, so there the file calls are handed that neither folder nor root answers.</summary>
internal static class NoDrive
{
    // Not one Windows lists at all, so no card reader slot, locked disk or remembered network drive.
    private static readonly char? Letter = OperatingSystem.IsWindows()
        ? "QRSTUVWXYZJKLMNOP".Cast<char?>().FirstOrDefault(letter =>
            !Environment.GetLogicalDrives().Contains(letter + @":\", StringComparer.OrdinalIgnoreCase) && !Directory.Exists(letter + @":\"))
        : null;

    public static string File(string dir, string name) =>
        Letter is { } letter ? Path.Combine(letter + @":\", "jester share", name) : Path.Combine(dir, "share", name);

    public static FileOps Ops => Letter is null ? new Silent() : FileOps.Real;

    private sealed class Silent : FileOps
    {
        public override bool FolderExists(string path) => false;
    }
}

/// <summary>Makes a new folder a junction, as mklink /J does, but also to a drive that is not there, which mklink
/// refuses. Needs no right that making the folder does not need.</summary>
internal static class FolderJunction
{
    public static void Make(string folder, string target)
    {
        byte[] data = ReparseData(target);
        Directory.CreateDirectory(folder);
        using var handle = CreateFileW(folder, GenericWrite, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open,
            BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new Win32Exception();
        if (!DeviceIoControl(handle, SetReparsePoint, data, data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new Win32Exception();
    }

    // A REPARSE_DATA_BUFFER for a mount point: the target as the system opens it, then as it is shown, each ending in a null
    // character that its length does not count.
    private static byte[] ReparseData(string target)
    {
        byte[] opened = Encoding.Unicode.GetBytes(@"\??\" + target + "\0");
        byte[] shown = Encoding.Unicode.GetBytes(target + "\0");
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(MountPointTag);
        writer.Write((ushort)(4 * sizeof(ushort) + opened.Length + shown.Length));
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)(opened.Length - sizeof(char)));
        writer.Write((ushort)opened.Length);
        writer.Write((ushort)(shown.Length - sizeof(char)));
        writer.Write(opened);
        writer.Write(shown);
        writer.Flush();
        return data.ToArray();
    }

    private const uint MountPointTag = 0xA0000003;
    private const uint SetReparsePoint = 0x000900A4;
    private const uint GenericWrite = 0x40000000;
    // The two flags without which a folder, and a link itself, cannot be opened.
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security, FileMode mode,
        uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputLength, IntPtr output,
        int outputLength, out uint returned, IntPtr overlapped);
}

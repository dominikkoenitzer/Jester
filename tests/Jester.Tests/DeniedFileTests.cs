using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A file that is there but may not be looked at or read is not a missing one: its tab stays as it is,
/// no save makes it anew, and the settings another window wrote are not written over.
/// </summary>
public class DeniedFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public DeniedFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AFileThatMayNotBeLookedAtIsNotGone()
    {
        if (!OperatingSystem.IsWindows())
            return;
        string path = Hidden(out string folder);

        StaThread.Run(() =>
        {
            var tab = new DocumentTab { FilePath = path, Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) };
            tab.Editor.Text = "words";
            tab.Disk = DiskStamp.Of(path);
            tab.IsDirty = false;
            Deny(folder, path, () =>
            {
                var (_, look, _) = Assert.Single(MainWindow.RecheckFiles([tab]));

                Assert.Equal(DiskLook.Unknown, look);
                Assert.False(tab.IsDirty);
                Assert.False(tab.FileGone);
                var ex = Assert.ThrowsAny<Exception>(() => MainWindow.WriteTab([tab], tab, path, FileOps.Real));
                Assert.IsNotType<FileChangedOnDiskException>(ex);
            });
        });

        Assert.Equal("words", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(folder));
    }

    [Fact]
    public void OnlyAFileThatIsNotThereIsMissing()
    {
        if (!OperatingSystem.IsWindows())
            return;
        string path = Hidden(out string folder);

        Assert.False(FileIdentity.IsMissing(path));
        Assert.True(FileIdentity.IsMissing(folder));
        Assert.True(FileIdentity.IsMissing(Path.Combine(folder, "b.txt")));
        Assert.True(FileIdentity.IsMissing(Path.Combine(folder, "none", "a.txt")));
        Deny(folder, path, () => Assert.False(FileIdentity.IsMissing(path)));
    }

    [Fact]
    public void SettingsThatMayNotBeReadAnyMoreAreNotWrittenOver()
    {
        if (!OperatingSystem.IsWindows())
            return;
        string path = Path.Combine(_dir, "settings.json");
        new AppSettings { Zoom = 1 }.SaveTo(path);
        var mine = AppSettings.LoadFrom(path);
        var theirs = AppSettings.LoadFrom(path);
        theirs.WordWrap = !theirs.WordWrap;
        theirs.SaveTo(path);
        byte[] kept = File.ReadAllBytes(path);

        mine.Zoom = 3;
        WithDenied(path, FileSystemRights.ReadData, () => mine.SaveTo(path));

        Assert.Equal(kept, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(_dir));

        // Readable again, the next save has both windows' changes.
        mine.SaveTo(path);
        var both = AppSettings.LoadFrom(path);
        Assert.Equal(3, both.Zoom);
        Assert.Equal(theirs.WordWrap, both.WordWrap);
    }

    [Fact]
    public void SettingsHeldForAMomentAreSavedOnceTheyAreFree()
    {
        if (!OperatingSystem.IsWindows())
            return;
        string path = Path.Combine(_dir, "settings.json");
        new AppSettings { Zoom = 1 }.SaveTo(path);
        var mine = AppSettings.LoadFrom(path);
        var theirs = AppSettings.LoadFrom(path);
        theirs.WordWrap = !theirs.WordWrap;
        theirs.SaveTo(path);

        mine.Zoom = 3;
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = new Thread(() =>
        {
            Thread.Sleep(100);
            held.Dispose();
        });
        release.Start();
        mine.SaveTo(path);
        release.Join();

        var both = AppSettings.LoadFrom(path);
        Assert.Equal(3, both.Zoom);
        Assert.Equal(theirs.WordWrap, both.WordWrap);
    }

    private string Hidden(out string folder)
    {
        folder = Path.Combine(_dir, "closed");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "a.txt");
        File.WriteAllText(path, "words");
        return path;
    }

    // Whoever may list the folder may also see the file's attributes, so both are taken away.
    private static void Deny(string folder, string path, Action act) =>
        WithDenied(path, FileSystemRights.ReadAttributes, () =>
        {
            Icacls(folder, "/deny", "*S-1-1-0:(RD)");
            try
            {
                act();
            }
            finally
            {
                Icacls(folder, "/remove:d", "*S-1-1-0");
            }
        });

    private static void Icacls(string folder, string action, string who)
    {
        using var run = Process.Start(new ProcessStartInfo("icacls.exe", $"\"{folder}\" {action} {who}")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        run.StandardOutput.ReadToEnd();
        run.WaitForExit();
        Assert.Equal(0, run.ExitCode);
    }

    private static void WithDenied(string path, FileSystemRights rights, Action act)
    {
        var info = new FileInfo(path);
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, rights,
            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
        var security = info.GetAccessControl();
        security.AddAccessRule(rule);
        info.SetAccessControl(security);
        try
        {
            act();
        }
        finally
        {
            security.RemoveAccessRule(rule);
            info.SetAccessControl(security);
        }
    }
}

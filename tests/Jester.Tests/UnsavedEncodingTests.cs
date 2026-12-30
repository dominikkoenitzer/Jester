using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Unsaved edits that come back after a restart are saved in the encoding of their file, with its byte-order mark,
/// and not in the UTF-8 of a new tab.
/// </summary>
public class UnsavedEncodingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    private string Sessions => Path.Combine(_dir, "sessions");

    public UnsavedEncodingTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData("windows-1252")]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    public void RestoredEditsAreSavedInTheEncodingOfTheirFile(string kind)
    {
        var encoding = MainWindow.ReopenEncoding(kind);
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Grüße", encoding);
        MainWindow.ReadFile(path, encoding, out byte[] hash);
        using (var store = new SessionStore(Sessions))
        {
            var edited = SessionState.Capture(path, "Grüße, Bär", isDirty: true, 0, encoding, DiskStamp.Of(path), hash)!;
            Assert.True(store.Write(new SessionSnapshot { Tabs = [edited] }, store.NextSequence()));
        }

        StaThread.Run(() =>
        {
            using var next = new SessionStore(Sessions);
            var stored = Assert.Single(SessionState.Merge(next.ClaimOrphans()).Tabs);
            var tab = new DocumentTab();
            bool loading = false;
            Assert.True(MainWindow.RestoreUnsaved(tab, stored, [], ref loading));
            MainWindow.WriteTab([tab], tab, path, FileOps.Real);
        });

        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes("Grüße, Bär")], File.ReadAllBytes(path));
    }
}

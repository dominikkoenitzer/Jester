using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Nothing Jester keeps tells when someone did something: no date and no clock time in the session, the crash log or a PDF,
/// and none as a file time of its own files. What hung on a time still works: the newest session still comes last, and a
/// file changed on disk is still noticed after a restart, also with a session an older Jester wrote.
/// </summary>
public class NoActionTimeTests : IDisposable
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    private string Sessions => Path.Combine(_dir, "sessions");

    public NoActionTimeTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    // ---------------------------------------------------------------- sessions

    [Fact]
    public void ASessionHoldsNoDateAndNoClockTime()
    {
        string path = Text("a.txt", "words");
        var stamp = DiskStamp.Of(path)!;
        // As the window goes on with a tab of an older session it could not open.
        var carried = new SessionTab { Path = path, Text = "older edits", Disk = stamp };
        using var store = new SessionStore(Sessions);
        Assert.True(store.Write(Session(Kept(path, "edits"), Kept(path, null), carried), store.NextSequence()));

        string json = File.ReadAllText(store.Path);

        Assert.DoesNotContain("Utc", json);
        Assert.DoesNotContain(stamp.LastWriteUtcTicks.ToString(), json);
        Assert.DoesNotMatch(@"\d{4}-\d\d-\d\d|\d\d:\d\d", json);
    }

    [Fact]
    public void ATextKeptInAFileOfItsOwnHasNoTimeEither()
    {
        string path = Text("a.txt", "words");
        var stamp = DiskStamp.Of(path)!;
        object key = new();
        using var store = new SessionStore(Sessions, FileOps.Real, snapshot =>
            snapshot.Tabs.Any(t => t.Text?.Length > 10) ? throw new ArgumentException("Too large.") : JsonSerializer.Serialize(snapshot));
        store.Stored(key, new SessionTab { Path = path, Text = "older", Disk = stamp }, default);

        Assert.Same(key, Assert.Single(store.Write(Session(Kept(path, "too large to keep")), store.NextSequence(), [key]).LeftOut));

        string own = File.ReadAllText(Assert.Single(Directory.GetFiles(Sessions, "*.json"), file => file != store.Path));
        Assert.Contains("older", own);
        Assert.DoesNotContain("Utc", own);
        Assert.DoesNotContain(stamp.LastWriteUtcTicks.ToString(), own);
    }

    [Fact]
    public void TheLastEditsToAFileKeepItsNameWhicheverWindowMadeThem()
    {
        string path = Path.Combine(_dir, "notes.txt");
        for (int round = 0; round < 17; round++)
        {
            string folder = Path.Combine(_dir, "round" + round);
            using (var first = new SessionStore(folder))
            using (var second = new SessionStore(folder))
            {
                var last = round % 2 == 0 ? first : second;
                var other = round % 2 == 0 ? second : first;
                Assert.True(last.Write(Session(Edited(path, "one")), last.NextSequence()));
                Assert.True(other.Write(Session(Edited(path, "two")), other.NextSequence()));
                Assert.True(last.Write(Session(Edited(path, "three")), last.NextSequence()));
            }

            using var next = new SessionStore(folder);
            var merged = SessionState.Merge(next.ClaimOrphans());

            Assert.Equal("three", Assert.Single(merged.Tabs, t => t.Path == path).Text);
            Assert.Equal("two", Assert.Single(merged.Tabs, t => t.Path is null).Text);
            Assert.Equal("three", merged.Tabs[merged.ActiveTab].Text);
        }
    }

    [Fact]
    public void SessionsOfAnOlderJesterComeFirstInTheOrderOfTheirTimes()
    {
        Directory.CreateDirectory(Sessions);
        string path = Path.Combine(_dir, "notes.txt");
        Old("2026-11-02T10:00:00Z", path, "old, second");
        Old("2026-11-01T10:00:00Z", path, "old, first");
        using (var store = new SessionStore(Sessions))
            Assert.True(store.Write(Session(Edited(path, "new")), store.NextSequence()));

        using var next = new SessionStore(Sessions);
        var merged = SessionState.Merge(next.ClaimOrphans());

        Assert.Equal(["old, first", "old, second", "new"], merged.Tabs.Select(t => t.Text));
        Assert.Equal(path, merged.Tabs[2].Path);
        Assert.Equal(2, merged.ActiveTab);
    }

    [Fact]
    public void ASessionWrittenAfterTheCountIsLostStillComesLast()
    {
        string path = Path.Combine(_dir, "notes.txt");
        using (var first = new SessionStore(Sessions))
            for (int i = 0; i < 5; i++)
                Assert.True(first.Write(Session(Edited(path, "older")), first.NextSequence()));
        foreach (string file in Directory.GetFiles(Sessions).Where(f => !f.EndsWith(".json", StringComparison.Ordinal)))
            File.Delete(file);

        using var second = new SessionStore(Sessions, new KeepsFiles());
        Assert.Single(second.ClaimOrphans());
        Assert.True(second.Write(Session(Edited(path, "newer")), second.NextSequence()));

        var stored = Directory.GetFiles(Sessions, "*.json").Select(f => JsonSerializer.Deserialize<SessionSnapshot>(File.ReadAllText(f))!);
        Assert.Equal("newer", Assert.Single(SessionState.Merge(stored).Tabs, t => t.Path == path).Text);
    }

    // --------------------------------------------- the notice of a changed file

    [Theory]
    [InlineData("nothing", false)]
    [InlineData("the time alone", false)]
    [InlineData("the content, as long as before", true)]
    [InlineData("the length", true)]
    [InlineData("it is gone", true)]
    public void AFileChangedBetweenTwoStartsIsStillNoticed(string change, bool noticed)
    {
        string path = Text("a.txt", "words");
        using (var store = new SessionStore(Sessions))
            Assert.True(store.Write(Session(Kept(path, "my edits")), store.NextSequence()));
        var time = File.GetLastWriteTimeUtc(path);
        switch (change)
        {
            case "the time alone":
                File.SetLastWriteTimeUtc(path, time.AddMinutes(3));
                break;
            case "the content, as long as before":
                File.WriteAllText(path, "wordz");
                // Not even its time tells.
                File.SetLastWriteTimeUtc(path, time);
                break;
            case "the length":
                File.WriteAllText(path, "more words");
                break;
            case "it is gone":
                File.Delete(path);
                break;
        }

        StaThread.Run(() => Assert.Equal(noticed, Restart(path).ChangedOnDisk));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditsOfAnOlderSessionWithoutAHashKeepTheNoticeOverTheNextStarts(bool changed)
    {
        Directory.CreateDirectory(Sessions);
        string path = Text("a.txt", "words");
        var stamp = DiskStamp.Of(path)!;
        File.WriteAllText(Path.Combine(Sessions, Guid.NewGuid().ToString("N") + ".json"), $$"""
            { "SavedUtc": "2026-11-01T10:00:00Z", "ActiveTab": 0, "Tabs": [{ "Path": {{JsonSerializer.Serialize(path)}}, "Text": "my edits",
              "Caret": 0, "CodePage": 65001, "Bom": false, "Disk": { "LastWriteUtcTicks": {{stamp.LastWriteUtcTicks}}, "Length": {{stamp.Length}} } }] }
            """);

        StaThread.Run(() =>
        {
            var tab = Restart(path);
            Assert.Equal("my edits", tab.Editor.Text);
            Assert.False(tab.ChangedOnDisk);
            using (var store = new SessionStore(Sessions))
            {
                store.ClaimOrphans();
                Assert.True(store.Write(Session(Capture(tab)), store.NextSequence()));
            }
            if (changed)
                File.WriteAllText(path, "wordz");

            Assert.Equal(changed, Restart(path).ChangedOnDisk);
        });
    }

    [Theory]
    [InlineData("words", 1252)]
    [InlineData("wordz", 65001)]
    public void ASavedFileKeepsItsChosenEncodingWhileItsContentStays(string now, int codePage)
    {
        string path = Text("a.txt", "words");
        MainWindow.ReadFile(path, MainWindow.ReopenEncoding("windows-1252"), out byte[] hash);
        using (var store = new SessionStore(Sessions))
            Assert.True(store.Write(Session(SessionState.Capture(path, "", false, 0, MainWindow.ReopenEncoding("windows-1252"), DiskStamp.Of(path), hash)!), store.NextSequence()));
        File.WriteAllText(path, now);

        using var next = new SessionStore(Sessions);
        var stored = Assert.Single(Assert.Single(next.ClaimOrphans()).Tabs);

        Assert.Equal(codePage, MainWindow.ReadStored(path, stored, out _).Encoding.CodePage);
    }

    // -------------------------------------------------------------- crash log

    [Fact]
    public void ACrashIsLoggedWithoutItsTime()
    {
        string log = Path.Combine(_dir, "crash.log");

        CrashLog.Append(log, "Dispatcher", new InvalidOperationException("made up"));
        CrashLog.Append(log, "AppDomain", new InvalidOperationException("made up, second"));

        string text = File.ReadAllText(log);
        Assert.StartsWith("(Dispatcher)\n", text);
        Assert.Contains("\n(AppDomain)\n", text);
        Assert.DoesNotMatch(@"\d{4}-\d\d-\d\d|\d\d:\d\d", text);
    }

    [Fact]
    public void TheTimesInTheLogOfAnOlderJesterGoAndItsWordsStay()
    {
        string log = Path.Combine(_dir, "crash.log");
        File.WriteAllText(log, "[2026-10-10T14:00:00.0000000+02:00] (Dispatcher)\nSystem.Exception: at [2026-10-10T14:00] in a text\n\n"
            + "[2026-10-11T09:30:01.1234567+02:00] (AppDomain)\nSystem.Exception: second\n\n");

        CrashLog.DropTimes(log);

        Assert.Equal("(Dispatcher)\nSystem.Exception: at [2026-10-10T14:00] in a text\n\n(AppDomain)\nSystem.Exception: second\n\n", File.ReadAllText(log));
    }

    // -------------------------------------------------------------- own files

    [Fact]
    public void TheSessionFilesAndTheirFolderShowTheFixedTime()
    {
        using (var store = new SessionStore(Sessions))
        {
            Assert.True(store.Write(Session(Edited(null, "words")), store.NextSequence()));

            foreach (string file in Directory.GetFiles(Sessions))
                AssertFixed(file);
            Assert.Contains(Directory.GetFiles(Sessions), file => file.EndsWith(".lock", StringComparison.Ordinal));
            AssertFixed(Sessions);
        }
        // Closing the window takes the lock file out of it.
        AssertFixed(Sessions);
    }

    [Fact]
    public void TheSettingsTheCrashLogAndTheirFolderShowTheFixedTime()
    {
        string folder = Path.Combine(_dir, "Jester");
        string settings = Path.Combine(folder, "settings.json");
        string log = Path.Combine(folder, "crash.log");

        new AppSettings { Zoom = 2 }.SaveTo(settings);
        AssertFixed(settings);
        AssertFixed(folder);
        CrashLog.Append(log, "Dispatcher", new InvalidOperationException("made up"));
        AssertFixed(log);
        AssertFixed(folder);

        File.WriteAllText(settings, "{ broken");
        AppSettings.LoadFrom(settings);
        AssertFixed(settings + ".unreadable");
    }

    [Fact]
    public void ATextFileKeepsTheTimeOfItsOwn()
    {
        string path = Text("a.txt", "words");
        var before = DateTime.UtcNow.AddMinutes(-1);

        MainWindow.SafeWrite(path, "new words", Utf8, FileOps.Real);

        Assert.True(File.GetLastWriteTimeUtc(path) > before);
    }

    // -------------------------------------------------------------------- PDF

    [Fact]
    public void APdfDoesNotSayWhenItWasExported()
    {
        string path = Path.Combine(_dir, "a.pdf");

        PdfExporter.Export(path, "words", "a.txt", "Consolas", 11);

        var dates = Regex.Matches(Encoding.Latin1.GetString(File.ReadAllBytes(path)), @"D:(\d{8})").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(dates);
        Assert.All(dates, date => Assert.Equal("20000101", date));
    }

    // ---------------------------------------------------------------- helpers

    private string Text(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static void AssertFixed(string path)
    {
        bool folder = Directory.Exists(path);
        Assert.Equal(OwnFiles.Fixed, folder ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path));
        Assert.Equal(OwnFiles.Fixed, folder ? Directory.GetCreationTimeUtc(path) : File.GetCreationTimeUtc(path));
    }

    private void Old(string savedUtc, string path, string text) =>
        File.WriteAllText(Path.Combine(Sessions, Guid.NewGuid().ToString("N") + ".json"),
            $$"""{ "SavedUtc": "{{savedUtc}}", "ActiveTab": 0, "Tabs": [{ "Path": {{JsonSerializer.Serialize(path)}}, "Text": "{{text}}" }] }""");

    private static SessionTab Edited(string? path, string text) => new() { Path = path, Text = text };

    private static SessionSnapshot Session(params SessionTab[] tabs) => new() { Tabs = tabs.ToList() };

    /// <summary>What the window keeps of a tab on the file as it is now: with these edits, or none.</summary>
    private static SessionTab Kept(string path, string? edits)
    {
        MainWindow.ReadFile(path, out byte[] hash);
        return SessionState.Capture(path, edits ?? "", isDirty: edits is not null, 0, Utf8, DiskStamp.Of(path), hash)!;
    }

    private static SessionTab Capture(DocumentTab tab) =>
        SessionState.Capture(tab.FilePath, tab.Editor.Text, tab.IsDirty, 0, tab.Encoding, tab.Disk, tab.Hash)!;

    // The tab on the file as a window that starts now restores it; the session stays for the next one.
    private DocumentTab Restart(string path)
    {
        using var store = new SessionStore(Sessions);
        var stored = Assert.Single(SessionState.Merge(store.ClaimOrphans()).Tabs, t => t.Path == path);
        bool loading = false;
        var tab = new DocumentTab();
        Assert.True(MainWindow.RestoreUnsaved(tab, stored, [], ref loading));
        return tab;
    }

    /// <summary>A disk that deletes nothing, so that a session taken over stays beside the one written.</summary>
    private sealed class KeepsFiles : FileOps
    {
        public override void Delete(string path) => throw new IOException("The file is in use.");
    }
}

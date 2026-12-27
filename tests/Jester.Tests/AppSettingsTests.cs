using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Settings persistence. The contract that matters is the one in the class's own
/// summary: loading and saving never throw, so a missing or corrupt file can
/// never stop Jester from starting.
/// </summary>
public class AppSettingsTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public AppSettingsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));
        _path = Path.Combine(_dir, "settings.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AFreshInstallGetsTheDocumentedDefaults()
    {
        var settings = new AppSettings();

        Assert.Equal(950, settings.WindowWidth);
        Assert.Equal(640, settings.WindowHeight);
        Assert.Equal("Cascadia Mono", settings.FontFamily);
        Assert.Equal(11, settings.FontSize);
        Assert.Equal(1.0, settings.Zoom);
        Assert.True(settings.ShowLineNumbers);
        Assert.True(settings.AutoIndent);
        Assert.True(settings.StatusBarVisible);
        Assert.False(settings.WordWrap);
        Assert.False(settings.Bold);
        Assert.Empty(settings.RecentFiles);
        Assert.Empty(settings.OpenFiles);
    }

    [Fact]
    public void SettingsSurviveASaveAndLoadRoundTrip()
    {
        var saved = new AppSettings
        {
            WindowLeft = 120,
            WindowTop = 80,
            WindowWidth = 1280,
            WindowHeight = 800,
            WindowMaximized = true,
            FontFamily = "Cascadia Code",
            FontSize = 13.5,
            Bold = true,
            Italic = true,
            Zoom = 1.25,
            WordWrap = true,
            ShowLineNumbers = false,
            AutoIndent = false,
            StatusBarVisible = false,
            ActiveTab = 2,
            RecentFiles = { @"C:\a.txt", @"C:\b.txt" },
            OpenFiles = { @"C:\a.txt" },
        };

        saved.SaveTo(_path);
        var loaded = AppSettings.LoadFrom(_path);

        Assert.Equal(120, loaded.WindowLeft);
        Assert.Equal(80, loaded.WindowTop);
        Assert.Equal(1280, loaded.WindowWidth);
        Assert.Equal(800, loaded.WindowHeight);
        Assert.True(loaded.WindowMaximized);
        Assert.Equal("Cascadia Code", loaded.FontFamily);
        Assert.Equal(13.5, loaded.FontSize);
        Assert.True(loaded.Bold);
        Assert.True(loaded.Italic);
        Assert.Equal(1.25, loaded.Zoom);
        Assert.True(loaded.WordWrap);
        Assert.False(loaded.ShowLineNumbers);
        Assert.False(loaded.AutoIndent);
        Assert.False(loaded.StatusBarVisible);
        Assert.Equal(2, loaded.ActiveTab);
        Assert.Equal(new[] { @"C:\a.txt", @"C:\b.txt" }, loaded.RecentFiles);
        Assert.Equal(new[] { @"C:\a.txt" }, loaded.OpenFiles);
    }

    [Fact]
    public void SavingCreatesTheDirectoryItNeeds()
    {
        Assert.False(Directory.Exists(_dir));

        new AppSettings().SaveTo(_path);

        Assert.True(File.Exists(_path));
    }

    [Fact]
    public void AFirstSaveLeavesOnlyTheSettingsFile()
    {
        new AppSettings().SaveTo(_path);

        Assert.Equal(new[] { _path }, Directory.GetFiles(_dir));
    }

    [Fact]
    public void SavingReplacesTheOldFileWithNoTempFileLeft()
    {
        new AppSettings { FontFamily = "Consolas", Zoom = 1.0 }.SaveTo(_path);
        new AppSettings { FontFamily = "Cascadia Code", Zoom = 1.5 }.SaveTo(_path);

        var loaded = AppSettings.LoadFrom(_path);
        Assert.Equal("Cascadia Code", loaded.FontFamily);
        Assert.Equal(1.5, loaded.Zoom);
        Assert.Equal(new[] { _path }, Directory.GetFiles(_dir));
    }

    [Fact]
    public void AMissingFileFallsBackToDefaults()
    {
        var loaded = AppSettings.LoadFrom(Path.Combine(_dir, "not_written_yet.json"));
        Assert.Equal(950, loaded.WindowWidth);
        Assert.Equal("Cascadia Mono", loaded.FontFamily);
    }

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1, 2, 3]")]
    [InlineData("{\"WindowWidth\": \"not a number\"}")]
    public void ACorruptFileFallsBackToDefaultsInsteadOfThrowing(string contents)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, contents);

        var loaded = AppSettings.LoadFrom(_path);

        Assert.Equal(950, loaded.WindowWidth);
        Assert.Equal("Cascadia Mono", loaded.FontFamily);
    }

    [Fact]
    public void UnknownKeysFromANewerBuildAreIgnored()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, """
            { "WindowWidth": 1024, "SomeFutureSetting": true }
            """);

        var loaded = AppSettings.LoadFrom(_path);

        Assert.Equal(1024, loaded.WindowWidth);
        Assert.Equal(640, loaded.WindowHeight);  // absent, so the default stands
    }

    [Fact]
    public void NullListsAreReadAsEmpty()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, """
            { "WindowWidth": 1024, "RecentFiles": null, "OpenFiles": null }
            """);

        var loaded = AppSettings.LoadFrom(_path);

        Assert.Empty(loaded.RecentFiles);
        Assert.Empty(loaded.OpenFiles);
        Assert.Equal(1024, loaded.WindowWidth);
    }

    [Fact]
    public void NullEntriesAreDroppedAndTheActiveTabKeepsItsFile()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, """
            {
              "RecentFiles": [null, "C:\\notes\\a.txt", null],
              "OpenFiles": [null, "C:\\notes\\b.txt", null, "C:\\notes\\c.txt"],
              "ActiveTab": 3
            }
            """);

        var loaded = AppSettings.LoadFrom(_path);

        Assert.Equal(new[] { @"C:\notes\a.txt" }, loaded.RecentFiles);
        Assert.Equal(new[] { @"C:\notes\b.txt", @"C:\notes\c.txt" }, loaded.OpenFiles);
        Assert.Equal(1, loaded.ActiveTab);
    }

    [Fact]
    public void ANullFontNameStillGivesTheEditorAFont()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, """
            { "FontFamily": null }
            """);

        var loaded = AppSettings.LoadFrom(_path);

        Assert.Equal("Consolas", MainWindow.InstalledFont(loaded.FontFamily).Source);
    }

    [Fact]
    public void SavingToAnUnwritablePathDoesNotThrow()
    {
        // Shutdown calls Save(). A locked or read-only profile must not turn
        // closing the app into a crash.
        var settings = new AppSettings();
        var exception = Record.Exception(() => settings.SaveTo(@"Z:\no_such_drive\settings.json"));
        Assert.Null(exception);
    }

    [Fact]
    public void TheWrittenFileIsReadableJson()
    {
        new AppSettings { FontFamily = "Consolas" }.SaveTo(_path);

        using var document = JsonDocument.Parse(File.ReadAllText(_path));
        Assert.Equal("Consolas", document.RootElement.GetProperty("FontFamily").GetString());
    }

    // Every field away from its default, so a field that fell back shows.
    private static AppSettings Changed() => new()
    {
        WindowLeft = 120,
        WindowTop = 80,
        WindowWidth = 1280,
        WindowHeight = 800,
        WindowMaximized = true,
        FontFamily = "Cascadia Code",
        FontSize = 13.5,
        Bold = true,
        Italic = true,
        Zoom = 1.25,
        WordWrap = true,
        ShowLineNumbers = false,
        AutoIndent = false,
        StatusBarVisible = false,
        ActiveTab = 1,
        RecentFiles = { @"C:\a.txt", @"C:\b.txt" },
        OpenFiles = { @"C:\a.txt", @"C:\b.txt" },
    };

    // The changed settings as a file, with one field written as given.
    private void WriteChangedWith(string field, string value)
    {
        var fields = JsonNode.Parse(JsonSerializer.Serialize(Changed()))!.AsObject();
        fields[field] = JsonNode.Parse(value);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, fields.ToJsonString());
    }

    // The changed settings with one field at its default.
    private static string ChangedExcept(string field)
    {
        var fields = JsonNode.Parse(JsonSerializer.Serialize(Changed()))!.AsObject();
        fields[field] = JsonNode.Parse(JsonSerializer.Serialize(new AppSettings()))![field]?.DeepClone();
        return fields.ToJsonString();
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    public void AFileWithAByteOrderMarkIsReadInItsEncoding(string encoding)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, JsonSerializer.Serialize(Changed()), Encoding.GetEncoding(encoding));
        Assert.NotEqual((byte)'{', File.ReadAllBytes(_path)[0]);

        var loaded = AppSettings.LoadFrom(_path);

        Assert.Equal(JsonSerializer.Serialize(Changed()), JsonSerializer.Serialize(loaded));
    }

    [Fact]
    public void AFailedSaveLeavesTheOldSettingsAndNoTempFile()
    {
        Changed().SaveTo(_path);

        new AppSettings().SaveTo(_path, new NoMoveOps());

        Assert.Equal(JsonSerializer.Serialize(Changed()), JsonSerializer.Serialize(AppSettings.LoadFrom(_path)));
        Assert.Equal(new[] { _path }, Directory.GetFiles(_dir));
    }

    [Fact]
    public void AReadOnlyFileDoesNotStopASaveAndLeavesNoTempFile()
    {
        Changed().SaveTo(_path);
        File.SetAttributes(_path, FileAttributes.ReadOnly);
        try
        {
            var exception = Record.Exception(() => new AppSettings().SaveTo(_path));

            Assert.Null(exception);
            Assert.Equal(new[] { _path }, Directory.GetFiles(_dir));
        }
        finally
        {
            File.SetAttributes(_path, FileAttributes.Normal);
        }
    }

    [Fact]
    public void AFileAnotherProgramHoldsStopsNeitherLoadingNorSaving()
    {
        Changed().SaveTo(_path);
        using (new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var exception = Record.Exception(() => AppSettings.LoadFrom(_path).SaveTo(_path));

            Assert.Null(exception);
        }
        Assert.Equal(new[] { _path }, Directory.GetFiles(_dir));
    }

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("<settings><zoom>2</zoom></settings>")]
    [InlineData("{\"Zoom\": 2, \"RecentFiles\": [\"C:\\\\a.txt\"")]
    [InlineData("[1, 2, 3]")]
    [InlineData("{\"Zoom\": \"2\", \"Bold\": true}")]
    public void AFileThatCannotBeReadWholeIsKeptBesideTheNewSettings(string contents)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, contents);

        AppSettings.LoadFrom(_path).SaveTo(_path);

        Assert.Equal(contents, File.ReadAllText(_path + ".unreadable"));
        using var written = JsonDocument.Parse(File.ReadAllText(_path));
        Assert.Equal(JsonValueKind.Object, written.RootElement.ValueKind);
    }

    [Fact]
    public void AUtf16FileWithoutAByteOrderMarkIsKeptByteForByte()
    {
        byte[] bytes = Encoding.Unicode.GetBytes(JsonSerializer.Serialize(Changed()));
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(_path, bytes);

        AppSettings.LoadFrom(_path).SaveTo(_path);

        Assert.Equal(bytes, File.ReadAllBytes(_path + ".unreadable"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n")]
    [InlineData("null")]
    [InlineData("{ \"WindowWidth\": 1024, \"SomeFutureSetting\": true }")]
    public void AFileWithNothingLostLeavesNoCopy(string contents)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, contents);

        AppSettings.LoadFrom(_path).SaveTo(_path);

        Assert.Equal(new[] { _path }, Directory.GetFiles(_dir));
    }

    [Theory]
    [InlineData("WindowLeft", "\"120\"")]
    [InlineData("WindowTop", "true")]
    [InlineData("WindowWidth", "\"wide\"")]
    [InlineData("WindowHeight", "null")]
    [InlineData("WindowMaximized", "1")]
    [InlineData("FontFamily", "5")]
    [InlineData("FontSize", "\"13.5\"")]
    [InlineData("Bold", "null")]
    [InlineData("Italic", "\"yes\"")]
    [InlineData("Zoom", "{}")]
    [InlineData("WordWrap", "0")]
    [InlineData("ShowLineNumbers", "\"false\"")]
    [InlineData("AutoIndent", "[]")]
    [InlineData("StatusBarVisible", "1.5")]
    [InlineData("RecentFiles", "\"C:\\\\a.txt\"")]
    [InlineData("RecentFiles", "[\"C:\\\\a.txt\", 5]")]
    [InlineData("OpenFiles", "{}")]
    [InlineData("ActiveTab", "1.5")]
    [InlineData("ActiveTab", "\"1\"")]
    [InlineData("ActiveTab", "2147483648")]
    public void AWrongTypeInOneFieldCostsOnlyThatField(string field, string value)
    {
        WriteChangedWith(field, value);

        var loaded = AppSettings.LoadFrom(_path);

        Assert.Equal(ChangedExcept(field), JsonSerializer.Serialize(loaded));
    }

    [Theory]
    [InlineData("WindowLeft", "1e999")]
    [InlineData("WindowTop", "-1e999")]
    [InlineData("WindowWidth", "1e999")]
    [InlineData("WindowHeight", "1e999")]
    [InlineData("FontSize", "1e999")]
    [InlineData("Zoom", "-1e999")]
    public void ANumberTooLargeToHoldCostsOnlyThatField(string field, string value)
    {
        WriteChangedWith(field, value);

        var loaded = AppSettings.LoadFrom(_path);

        Assert.Equal(ChangedExcept(field), JsonSerializer.Serialize(loaded));
    }

    [Fact]
    public void SettingsFromAFileWithANumberTooLargeToHoldCanBeSavedAgain()
    {
        WriteChangedWith("WindowWidth", "1e999");

        var loaded = AppSettings.LoadFrom(_path);
        loaded.Zoom = 3;
        loaded.SaveTo(_path);

        Assert.Equal(3, AppSettings.LoadFrom(_path).Zoom);
    }

    [Fact]
    public void AFileThatCouldNotBeOpenedAtStartIsNotReplacedByTheNextSave()
    {
        Changed().SaveTo(_path);
        byte[] kept = File.ReadAllBytes(_path);
        AppSettings loaded;
        using (new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            loaded = AppSettings.LoadFrom(_path);
        Assert.Equal(JsonSerializer.Serialize(new AppSettings()), JsonSerializer.Serialize(loaded));

        loaded.Zoom = 3;
        loaded.SaveTo(_path);
        loaded.SaveTo(_path);

        Assert.Equal(kept, File.ReadAllBytes(_path));
        Assert.Equal(new[] { _path }, Directory.GetFiles(_dir));
    }

    [Fact]
    public void TheStartAfterOneThatCouldNotOpenTheFileReadsAndSavesItAsBefore()
    {
        Changed().SaveTo(_path);
        using (new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            AppSettings.LoadFrom(_path).SaveTo(_path);

        var loaded = AppSettings.LoadFrom(_path);
        Assert.Equal(JsonSerializer.Serialize(Changed()), JsonSerializer.Serialize(loaded));
        loaded.Zoom = 3;
        loaded.SaveTo(_path);

        Assert.Equal(3, AppSettings.LoadFrom(_path).Zoom);
    }

    private sealed class NoMoveOps : FileOps
    {
        public override void Move(string source, string target, bool overwrite) =>
            throw new IOException("The process cannot access the file because it is being used by another process.");
    }

    [Fact]
    public void APlaceAWindowNeverReportedDoesNotCostTheSettings()
    {
        string path = Path.Combine(_dir, "settings.json");
        var settings = new AppSettings { WindowLeft = double.NaN, WindowTop = double.NaN, FontSize = 17, WordWrap = true };
        settings.RecentFiles.Add(@"C:\notes.txt");

        settings.SaveTo(path);

        var read = AppSettings.LoadFrom(path);
        Assert.Null(read.WindowLeft);
        Assert.Null(read.WindowTop);
        Assert.Equal(17, read.FontSize);
        Assert.True(read.WordWrap);
        Assert.Equal(@"C:\notes.txt", read.RecentFiles.Single());
    }

    [Fact]
    public void ASizeNoWindowCanTakeFallsBackToTheDefault()
    {
        string path = Path.Combine(_dir, "settings.json");

        new AppSettings { WindowWidth = double.PositiveInfinity, WindowHeight = double.NaN, FontSize = 13 }.SaveTo(path);

        var read = AppSettings.LoadFrom(path);
        Assert.Equal(950, read.WindowWidth);
        Assert.Equal(640, read.WindowHeight);
        Assert.Equal(13, read.FontSize);
    }

    // Two windows: both read settings.json at start and both write it whole when they
    // close, so the one that closes last used to put its own copy over everything the
    // other had changed in between.

    [Fact]
    public void ASecondWindowDoesNotWipeWhatTheFirstChanged()
    {
        Directory.CreateDirectory(_dir);
        new AppSettings { FontSize = 11, Zoom = 1 }.SaveTo(_path);

        var first = AppSettings.LoadFrom(_path);
        var second = AppSettings.LoadFrom(_path);

        first.FontSize = 18;
        first.SaveTo(_path);
        second.SaveTo(_path);

        Assert.Equal(18, AppSettings.LoadFrom(_path).FontSize);
    }

    [Fact]
    public void ASecondWindowDoesNotWipeTheFirstsRecentFile()
    {
        Directory.CreateDirectory(_dir);
        var start = new AppSettings();
        start.RecentFiles.Add(@"C:\old.txt");
        start.SaveTo(_path);

        var first = AppSettings.LoadFrom(_path);
        var second = AppSettings.LoadFrom(_path);

        first.RecentFiles = new List<string> { @"C:\new.txt", @"C:\old.txt" };
        first.SaveTo(_path);
        second.SaveTo(_path);

        Assert.Equal(new[] { @"C:\new.txt", @"C:\old.txt" }, AppSettings.LoadFrom(_path).RecentFiles);
    }

    [Fact]
    public void BothWindowsRecentFilesAreKept()
    {
        Directory.CreateDirectory(_dir);
        var start = new AppSettings();
        start.RecentFiles.Add(@"C:\old.txt");
        start.SaveTo(_path);

        var first = AppSettings.LoadFrom(_path);
        var second = AppSettings.LoadFrom(_path);

        first.RecentFiles = new List<string> { @"C:\first.txt", @"C:\old.txt" };
        second.RecentFiles = new List<string> { @"C:\second.txt", @"C:\old.txt" };
        first.SaveTo(_path);
        second.SaveTo(_path);

        var read = AppSettings.LoadFrom(_path).RecentFiles;
        Assert.Contains(@"C:\first.txt", read);
        Assert.Contains(@"C:\second.txt", read);
        Assert.Contains(@"C:\old.txt", read);
        Assert.Equal(@"C:\second.txt", read[0]);
    }

    [Fact]
    public void ASecondWindowDoesNotWipeTheFirstsOpenFiles()
    {
        Directory.CreateDirectory(_dir);
        new AppSettings().SaveTo(_path);

        var first = AppSettings.LoadFrom(_path);
        var second = AppSettings.LoadFrom(_path);

        first.OpenFiles = new List<string> { @"C:\a.txt" };
        first.SaveTo(_path);
        second.SaveTo(_path);

        Assert.Equal(new[] { @"C:\a.txt" }, AppSettings.LoadFrom(_path).OpenFiles);
    }

    [Fact]
    public void AWindowsOwnChangeStillWins()
    {
        Directory.CreateDirectory(_dir);
        new AppSettings { FontSize = 11 }.SaveTo(_path);

        var first = AppSettings.LoadFrom(_path);
        var second = AppSettings.LoadFrom(_path);

        first.FontSize = 18;
        first.SaveTo(_path);
        second.FontSize = 20;
        second.SaveTo(_path);

        Assert.Equal(20, AppSettings.LoadFrom(_path).FontSize);
    }

    [Fact]
    public void SettingsNobodyCanReadAreWrittenWhole()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, "{ this is not json");

        var settings = new AppSettings { FontSize = 15 };
        settings.SaveTo(_path);

        Assert.Equal(15, AppSettings.LoadFrom(_path).FontSize);
    }

    // A first run has no settings file to read, so neither window read anything:
    // without that, every field of both counted as its own change again.

    [Fact]
    public void TwoWindowsOnAFirstRunKeepEachOthersChanges()
    {
        Directory.CreateDirectory(_dir);

        var first = AppSettings.LoadFrom(_path);
        var second = AppSettings.LoadFrom(_path);

        first.FontSize = 18;
        first.SaveTo(_path);
        second.SaveTo(_path);

        Assert.Equal(18, AppSettings.LoadFrom(_path).FontSize);
    }

    [Fact]
    public void TwoWindowsOnAFirstRunKeepEachOthersOpenFiles()
    {
        Directory.CreateDirectory(_dir);

        var first = AppSettings.LoadFrom(_path);
        var second = AppSettings.LoadFrom(_path);

        first.OpenFiles = new List<string> { @"C:\\a.txt" };
        first.SaveTo(_path);
        second.SaveTo(_path);

        Assert.Equal(new[] { @"C:\\a.txt" }, AppSettings.LoadFrom(_path).OpenFiles);
    }

    [Fact]
    public void TwoWindowsThatCouldNotReadTheFileKeepEachOthersChanges()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, "{ this is not json");

        var first = AppSettings.LoadFrom(_path);
        var second = AppSettings.LoadFrom(_path);

        first.FontSize = 18;
        first.SaveTo(_path);
        second.SaveTo(_path);

        Assert.Equal(18, AppSettings.LoadFrom(_path).FontSize);
    }

    // One window saves many times: each save compares with what it wrote last, not with what it read at its start.

    private static void Set(AppSettings settings, string field, string value) =>
        typeof(AppSettings).GetProperty(field)!.SetValue(settings,
            JsonSerializer.Deserialize(value, typeof(AppSettings).GetProperty(field)!.PropertyType));

    private string Written(string field) =>
        JsonNode.Parse(File.ReadAllText(_path))![field]!.ToJsonString();

    [Theory]
    [InlineData("WordWrap", "true", "false")]
    [InlineData("Zoom", "1.5", "1")]
    [InlineData("FontFamily", "\"Consolas\"", "\"Cascadia Mono\"")]
    [InlineData("FontSize", "18", "11")]
    [InlineData("ShowLineNumbers", "false", "true")]
    [InlineData("OpenFiles", "[\"a.txt\",\"b.txt\"]", "[\"a.txt\"]")]
    public void AFieldChangedSavedAndChangedBackIsSavedAsItWas(string field, string changed, string start)
    {
        new AppSettings { OpenFiles = { "a.txt" } }.SaveTo(_path);
        var window = AppSettings.LoadFrom(_path);

        Set(window, field, changed);
        window.SaveTo(_path);
        Assert.Equal(changed, Written(field));
        Set(window, field, start);
        window.SaveTo(_path);

        Assert.Equal(start, Written(field));
    }

    [Fact]
    public void ClearedRecentFilesStayCleared()
    {
        new AppSettings { RecentFiles = { "a.txt", "b.txt" } }.SaveTo(_path);
        var window = AppSettings.LoadFrom(_path);

        window.RecentFiles = new List<string>();
        window.SaveTo(_path);
        Assert.Empty(AppSettings.LoadFrom(_path).RecentFiles);
        window.SaveTo(_path);

        Assert.Empty(AppSettings.LoadFrom(_path).RecentFiles);
    }

    [Fact]
    public void AFileOpenedAndThenClearedIsNotBroughtBack()
    {
        var window = AppSettings.LoadFrom(_path);

        window.RecentFiles = new List<string> { "new.txt" };
        window.SaveTo(_path);
        window.RecentFiles = new List<string>();
        window.SaveTo(_path);

        Assert.Empty(AppSettings.LoadFrom(_path).RecentFiles);
    }

    [Fact]
    public void ClearingKeepsWhatTheOtherWindowAdded()
    {
        new AppSettings { RecentFiles = { "old.txt" } }.SaveTo(_path);
        var first = AppSettings.LoadFrom(_path);
        var second = AppSettings.LoadFrom(_path);

        second.RecentFiles = new List<string> { "added.txt", "old.txt" };
        second.SaveTo(_path);
        first.RecentFiles = new List<string>();
        first.SaveTo(_path);
        Assert.Equal(new[] { "added.txt" }, AppSettings.LoadFrom(_path).RecentFiles);
        first.SaveTo(_path);

        Assert.Equal(new[] { "added.txt" }, AppSettings.LoadFrom(_path).RecentFiles);
    }

    [Fact]
    public void AFailedSaveIsNotTakenForWritten()
    {
        new AppSettings { RecentFiles = { "a.txt" } }.SaveTo(_path);
        var window = AppSettings.LoadFrom(_path);

        window.WordWrap = true;
        window.SaveTo(_path);
        window.WordWrap = false;
        window.RecentFiles = new List<string>();
        window.SaveTo(_path, new NoMoveOps());
        Assert.True(AppSettings.LoadFrom(_path).WordWrap);
        window.SaveTo(_path);

        Assert.False(AppSettings.LoadFrom(_path).WordWrap);
        Assert.Empty(AppSettings.LoadFrom(_path).RecentFiles);
    }

    [Fact]
    public void AFileThatNamesOneFieldTwiceDoesNotStopTheNextSaves()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, "{ \"Zoom\": 2, \"Bold\": true, \"Zoom\": 3 }");
        var window = AppSettings.LoadFrom(_path);
        Assert.Equal(3, window.Zoom);

        window.FontSize = 18;
        window.SaveTo(_path);
        Assert.Equal(18, AppSettings.LoadFrom(_path).FontSize);
        window.WordWrap = true;
        window.SaveTo(_path);

        var read = AppSettings.LoadFrom(_path);
        Assert.Equal(18, read.FontSize);
        Assert.True(read.WordWrap);
        Assert.True(read.Bold);
        Assert.Equal(3, read.Zoom);
    }

    // Clearing holds: a window that still has the old names does not write them back.

    private (AppSettings Clearing, AppSettings Other) TwoWindows(params string[] recent)
    {
        new AppSettings { RecentFiles = recent.ToList() }.SaveTo(_path);
        return (AppSettings.LoadFrom(_path), AppSettings.LoadFrom(_path));
    }

    private static void Open(AppSettings window, string file)
    {
        window.RecentFiles = window.RecentFiles.Where(name => name != file).Prepend(file).ToList();
        window.FileOpened(file);
    }

    private void ClearAndSave(AppSettings window)
    {
        window.RecentFiles = new List<string>();
        window.SaveTo(_path);
    }

    private List<string> Recent() => AppSettings.LoadFrom(_path).RecentFiles;

    [Fact]
    public void ClearedNamesStayOutWhenTheOtherWindowOpensAFileAndSaves()
    {
        var (clearing, other) = TwoWindows("a.txt", "b.txt");

        ClearAndSave(clearing);
        Open(other, "new.txt");
        other.SaveTo(_path);
        Assert.Equal(new[] { "new.txt" }, Recent());
        other.SaveTo(_path);
        clearing.SaveTo(_path);

        Assert.Equal(new[] { "new.txt" }, Recent());
    }

    [Fact]
    public void ClearedNamesStayOutWhenTheOtherWindowOpenedItsFileFirst()
    {
        var (clearing, other) = TwoWindows("a.txt", "b.txt");

        Open(other, "new.txt");
        ClearAndSave(clearing);
        other.SaveTo(_path);

        Assert.Equal(new[] { "new.txt" }, Recent());
    }

    [Fact]
    public void ANameTheOtherWindowSavedItselfStaysOutOnceItIsCleared()
    {
        var (_, other) = TwoWindows("a.txt");
        Open(other, "b.txt");
        other.SaveTo(_path);

        ClearAndSave(AppSettings.LoadFrom(_path));
        Open(other, "c.txt");
        other.SaveTo(_path);

        Assert.Equal(new[] { "c.txt" }, Recent());
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("b.txt")]
    [InlineData("A.TXT")]
    public void AClearedFileOpenedAgainIsAdded(string file)
    {
        var (clearing, other) = TwoWindows("a.txt", "b.txt");

        ClearAndSave(clearing);
        // The first file of the list opened again leaves the list as it was.
        other.RecentFiles = other.RecentFiles.Where(name => !name.Equals(file, StringComparison.OrdinalIgnoreCase)).Prepend(file).ToList();
        other.FileOpened(file);
        other.SaveTo(_path);
        Assert.Equal(new[] { file }, Recent());
        clearing.SaveTo(_path);

        Assert.Equal(new[] { file }, Recent());
    }

    [Fact]
    public void BothWindowsCanClearInTurn()
    {
        var (first, second) = TwoWindows("a.txt", "b.txt");

        ClearAndSave(first);
        Open(second, "c.txt");
        second.SaveTo(_path);
        Open(first, "d.txt");
        first.SaveTo(_path);
        Assert.Equal(new[] { "d.txt", "c.txt" }, Recent());
        ClearAndSave(AppSettings.LoadFrom(_path));
        first.SaveTo(_path);
        second.SaveTo(_path);
        Assert.Empty(Recent());
        Open(first, "e.txt");
        first.SaveTo(_path);
        Open(second, "f.txt");
        second.SaveTo(_path);

        Assert.Equal(new[] { "f.txt", "e.txt" }, Recent());
    }

    [Fact]
    public void AFileOpenedBeforeAFailedSaveIsStillAddedByTheNextOne()
    {
        var (clearing, other) = TwoWindows("a.txt", "b.txt");

        ClearAndSave(clearing);
        Open(other, "a.txt");
        other.SaveTo(_path, new NoMoveOps());
        Assert.Empty(Recent());
        other.SaveTo(_path);

        Assert.Equal(new[] { "a.txt" }, Recent());
    }

    [Fact]
    public void AClearWhoseSaveFailedHoldsFromTheNextSaveOn()
    {
        var (clearing, other) = TwoWindows("a.txt", "b.txt");

        clearing.RecentFiles = new List<string>();
        clearing.SaveTo(_path, new NoMoveOps());
        Assert.Equal(new[] { "a.txt", "b.txt" }, Recent());
        clearing.SaveTo(_path);
        Open(other, "new.txt");
        other.SaveTo(_path);

        Assert.Equal(new[] { "new.txt" }, Recent());
    }

    [Fact]
    public void AFileOpenedAndSavedLongAgoDoesNotOutliveAClear()
    {
        var (clearing, other) = TwoWindows("a.txt", "b.txt");
        Open(other, "a.txt");
        other.SaveTo(_path);

        ClearAndSave(clearing);
        Open(other, "new.txt");
        other.SaveTo(_path);

        Assert.Equal(new[] { "new.txt" }, Recent());
    }

    // An older version wrote the list too, but not every field of today; no new field may appear.
    [Fact]
    public void ClearingHoldsWithAFileFromAnOlderVersion()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, "{ \"FontSize\": 14, \"RecentFiles\": [\"a.txt\", \"b.txt\"] }");
        var clearing = AppSettings.LoadFrom(_path);
        var other = AppSettings.LoadFrom(_path);

        ClearAndSave(clearing);
        Open(other, "new.txt");
        other.SaveTo(_path);

        Assert.Equal(new[] { "new.txt" }, Recent());
        Assert.Equal(14, AppSettings.LoadFrom(_path).FontSize);
        var fields = JsonNode.Parse(File.ReadAllText(_path))!.AsObject().Select(field => field.Key);
        Assert.Equal(JsonNode.Parse(JsonSerializer.Serialize(new AppSettings()))!.AsObject().Select(field => field.Key).Order(), fields.Order());
    }

    // A guard, green before the fix too: only this window's own values may become what it compares with.
    [Fact]
    public void SavingTwiceStillKeepsTheOtherWindowsChange()
    {
        new AppSettings().SaveTo(_path);
        var first = AppSettings.LoadFrom(_path);
        var second = AppSettings.LoadFrom(_path);

        second.FontSize = 18;
        second.SaveTo(_path);
        first.SaveTo(_path);
        first.SaveTo(_path);

        Assert.Equal(18, AppSettings.LoadFrom(_path).FontSize);
    }

    // A field left out at start must not be kept from the file by the merge, or every start reads it again and fails.
    [Theory]
    [InlineData("Zoom", "\"2\"")]
    [InlineData("WindowWidth", "1e999")]
    public void AFieldThatCouldNotBeReadIsNotWrittenBack(string field, string value)
    {
        WriteChangedWith(field, value);
        AppSettings.LoadFrom(_path).SaveTo(_path);
        File.Delete(_path + ".unreadable");

        var again = AppSettings.LoadFrom(_path);

        Assert.False(File.Exists(_path + ".unreadable"));
        Assert.Equal(ChangedExcept(field), JsonSerializer.Serialize(again));
    }

    [Fact]
    public void ANameGivenTwiceBesideAWrongTypeCostsOnlyThatField()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_path, "{ \"Zoom\": \"2\", \"FontSize\": 13, \"Bold\": true, \"FontSize\": 15 }");

        var loaded = AppSettings.LoadFrom(_path);

        Assert.Equal(15, loaded.FontSize);
        Assert.True(loaded.Bold);
        Assert.Equal(1, loaded.Zoom);
    }

    [Fact]
    public void BothWindowsNewFilesAreKeptWhenTheListIsFull()
    {
        var start = new AppSettings();
        for (int i = 1; i <= 10; i++)
            start.RecentFiles.Add($"k{i}.txt");
        start.SaveTo(_path);
        var first = AppSettings.LoadFrom(_path);
        var second = AppSettings.LoadFrom(_path);

        second.RecentFiles = new[] { "second.txt" }.Concat(second.RecentFiles.Take(9)).ToList();
        second.FileOpened("second.txt");
        second.SaveTo(_path);
        first.RecentFiles = new[] { "first.txt" }.Concat(first.RecentFiles.Take(9)).ToList();
        first.FileOpened("first.txt");
        first.SaveTo(_path);

        var expected = new[] { "first.txt", "second.txt" }.Concat(Enumerable.Range(1, 8).Select(i => $"k{i}.txt"));
        Assert.Equal(expected, AppSettings.LoadFrom(_path).RecentFiles);
    }

    [Fact]
    public void TheSkillShowsTheDefaultsAFreshInstallGets()
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Jester.sln")))
            dir = Path.GetDirectoryName(dir)!;
        string doc = File.ReadAllText(Path.Combine(dir, "site", "skill", "jester", "references", "files.md"));
        int start = doc.IndexOf("```json", StringComparison.Ordinal) + "```json".Length;
        string block = doc[start..doc.IndexOf("```", start, StringComparison.Ordinal)];

        var documented = JsonSerializer.Deserialize<AppSettings>(block)!;

        Assert.Equal(JsonSerializer.Serialize(new AppSettings()), JsonSerializer.Serialize(documented));
    }
}

using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Jester;

/// <summary>
/// User preferences and last session, persisted as JSON under
/// <c>%AppData%\Jester\settings.json</c>. Loading and saving never throw; a missing
/// or corrupt file falls back to defaults so the app always starts.
/// </summary>
internal sealed class AppSettings
{
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = DefaultWidth;
    public double WindowHeight { get; set; } = DefaultHeight;
    public bool WindowMaximized { get; set; }

    public string FontFamily { get; set; } = "Cascadia Mono";
    public double FontSize { get; set; } = 11;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public double Zoom { get; set; } = 1.0;

    public bool WordWrap { get; set; }
    public bool ShowLineNumbers { get; set; } = true;
    public bool AutoIndent { get; set; } = true;
    public bool StatusBarVisible { get; set; } = true;

    public List<string> RecentFiles { get; set; } = new();
    public List<string> OpenFiles { get; set; } = new();
    public int ActiveTab { get; set; }

    private const double DefaultWidth = 950;
    private const double DefaultHeight = 640;

    // A number too large for a double reads as infinity, which no window size takes and no save can write.
    private static readonly JsonSerializerOptions Reading = new() { Converters = { new FiniteNumber() } };

    // Set when the settings file was there at start and could not be opened: a save would replace it with the defaults.
    private bool _keepsFile;

    // The settings as this window last read or wrote them, so a save can tell which fields it changed itself.
    private JsonObject? _lastKnown;

    // The files opened in this window since it last read or wrote the settings.
    private readonly HashSet<string> _opened = new();

    // What the recent files menu keeps; a merge never makes the list longer than that.
    private const int MaxRecentFiles = 10;

    private static string SettingsPath => Path.Combine(AppPaths.DataDirectory, "settings.json");

    /// <summary>Notes a file opened in this window, so the next save adds it even when another window cleared it.</summary>
    internal void FileOpened(string file) => _opened.Add(file);

    public static AppSettings Load()
    {
        var settings = LoadFrom(SettingsPath);
        // Reading a file can move its access time.
        if (!settings._keepsFile)
            OwnFiles.HideTimes(SettingsPath);
        return settings;
    }

    public void Save() => SaveTo(SettingsPath);

    /// <summary>
    /// Reads settings from an explicit path. Split out from <see cref="Load"/> so
    /// tests can exercise the fallback behaviour without touching the real
    /// <c>%AppData%</c> file.
    /// </summary>
    internal static AppSettings LoadFrom(string path)
    {
        try
        {
            if (!FileIdentity.IsMissing(path))
            {
                string json;
                try
                {
                    json = File.ReadAllText(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // The file is there and could not be opened: this run uses the defaults and leaves the file alone.
                    return new AppSettings { _keepsFile = true };
                }
                AppSettings? loaded;
                try
                {
                    loaded = JsonSerializer.Deserialize<AppSettings>(json, Reading);
                }
                catch (JsonException) when (!string.IsNullOrWhiteSpace(json))
                {
                    // The next save writes over what could not be read, so the file is kept beside it first.
                    File.Copy(path, path + ".unreadable", overwrite: true);
                    OwnFiles.HideTimes(path + ".unreadable");
                    loaded = ReadableFields(json);
                }
                if (loaded is not null)
                {
                    var ready = loaded.WithoutNulls();
                    ready._lastKnown = JsonSerializer.SerializeToNode(ready)?.AsObject();
                    return ready;
                }
            }
        }
        catch
        {
            // Corrupt or unreadable settings: start clean rather than failing to launch.
        }
        // A window that read nothing still read something: the defaults. Without
        // that, every field of a first run counts as this window's own change and
        // a second window writes its defaults over what the first one chose.
        var clean = new AppSettings();
        clean._lastKnown = JsonSerializer.SerializeToNode(clean)?.AsObject();
        return clean;
    }

    // One value of the wrong type must not cost the settings beside it; a field that cannot be read alone is left out.
    private static AppSettings? ReadableFields(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return null;
        // A name given twice keeps its last value, as the whole-file read does; a parsed JsonObject throws on it.
        var fields = new JsonObject();
        foreach (var property in document.RootElement.EnumerateObject())
            fields[property.Name] = JsonNode.Parse(property.Value.GetRawText());
        foreach (string name in fields.Select(field => field.Key).ToList())
        {
            if (!Readable(name, fields[name]))
                fields.Remove(name);
        }
        return fields.Deserialize<AppSettings>(Reading);
    }

    // Whether this one field reads alone as this version reads it.
    private static bool Readable(string name, JsonNode? value)
    {
        try { new JsonObject { [name] = value?.DeepClone() }.Deserialize<AppSettings>(Reading); }
        catch (JsonException) { return false; }
        return true;
    }

    // A hand-edited file can hold null for a list or an entry; read those as missing.
    private AppSettings WithoutNulls()
    {
        // The active tab is a position in OpenFiles, so it moves back past each dropped entry.
        if (OpenFiles is not null)
            ActiveTab -= OpenFiles.Take(Math.Max(0, ActiveTab)).Count(p => p is null);
        RecentFiles = RecentFiles?.Where(p => p is not null).ToList() ?? new();
        OpenFiles = OpenFiles?.Where(p => p is not null).ToList() ?? new();
        return this;
    }

    /// <summary>Writes settings to an explicit path. See <see cref="LoadFrom"/>. The JSON
    /// goes to a temp file beside it that then replaces the old file, so a crash mid-write
    /// leaves the previous settings whole.</summary>
    internal void SaveTo(string path) => SaveTo(path, FileOps.Real);

    internal void SaveTo(string path, FileOps files)
    {
        if (_keepsFile)
            return;
        // A window never shown reports its place as NaN, which cannot be written: one such number must not cost the whole file.
        if (WindowLeft is { } left && !double.IsFinite(left))
            WindowLeft = null;
        if (WindowTop is { } top && !double.IsFinite(top))
            WindowTop = null;
        if (!double.IsFinite(WindowWidth))
            WindowWidth = DefaultWidth;
        if (!double.IsFinite(WindowHeight))
            WindowHeight = DefaultHeight;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var mine = JsonSerializer.SerializeToNode(this)!.AsObject();
            files.WriteText(temp, TextFor(path, mine));
            files.Move(temp, path, overwrite: true);
            OwnFiles.HideTimes(path);
            // This window's own values, not the merged ones: a field the other window changed is still not ours.
            _lastKnown = mine;
            _opened.Clear();
        }
        catch
        {
            // Best-effort: never let a failed settings write crash a close/shutdown.
            try { File.Delete(temp); }
            catch { /* best-effort cleanup of the temp file */ }
        }
        // Last, as every file made, moved or deleted in it moves the time of the folder.
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
            OwnFiles.HideTimes(folder);
    }

    /// <summary>
    /// What to write. A second window read the same file at its own start and writes it
    /// whole as well, so this keeps every field this window did not change since it last
    /// read or wrote it, and the recent files of both. A file that is missing or is not an object is written over.
    /// </summary>
    private string TextFor(string path, JsonObject mine)
    {
        var writing = new JsonSerializerOptions { WriteIndented = true };
        if (OnDisk(path) is not { } merged)
            return mine.ToJsonString(writing);
        var theirRecent = merged[nameof(RecentFiles)] as JsonArray;
        foreach (var field in mine.ToList())
        {
            bool changedHere = _lastKnown is null || !JsonNode.DeepEquals(_lastKnown[field.Key], field.Value)
                || (field.Key == nameof(RecentFiles) && _opened.Count > 0);
            // A value on disk this version cannot read is left out at every start, so keeping it would never heal the file.
            if (changedHere || !merged.ContainsKey(field.Key) || !Readable(field.Key, merged[field.Key]))
                merged[field.Key] = field.Value?.DeepClone();
        }
        if (theirRecent is not null && merged[nameof(RecentFiles)] is JsonArray ourRecent)
            merged[nameof(RecentFiles)] = BothRecent(ourRecent, theirRecent, _lastKnown?[nameof(RecentFiles)] as JsonArray ?? new());
        return merged.ToJsonString(writing);
    }

    // The settings file as it stands now, or none when it is missing or no object. One that is there but cannot be opened
    // throws, so that the save stops and leaves it as it is.
    private static JsonObject? OnDisk(string path)
    {
        if (FileIdentity.IsMissing(path) || ReadPatiently(path) is not { } json)
            return null;
        try
        {
            var fields = JsonNode.Parse(json) as JsonObject;
            // The fields are only read when first asked for, and one named twice throws then.
            _ = fields?.Count;
            return fields;
        }
        catch { return null; }
    }

    // Another window or a scanner may hold the file for a moment, and the save as the window closes has no next one, so
    // the read is tried again for about 300 ms before it throws. Null when the file went meanwhile.
    private static string? ReadPatiently(string path)
    {
        for (int tries = 1; ; tries++)
        {
            try { return File.ReadAllText(path); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (Exception ex) when (tries < 7 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    // This window's list first, then what only the other one added. A file this window knew stays out once
    // either of them dropped it, unless it was opened here since.
    private JsonArray BothRecent(JsonArray ours, JsonArray theirs, JsonArray known)
    {
        var added = Names(theirs).Except(Names(known), StringComparer.OrdinalIgnoreCase);
        var dropped = Names(known).Except(Names(theirs), StringComparer.OrdinalIgnoreCase).Except(_opened, StringComparer.OrdinalIgnoreCase);
        // What either window opened since is newer than the rest, so the limit cuts the older names first.
        var knownNames = Names(known).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newHere = Names(ours).Where(file => !knownNames.Contains(file) || _opened.Contains(file, StringComparer.OrdinalIgnoreCase));
        var kept = newHere.Union(added, StringComparer.OrdinalIgnoreCase)
            .Union(Names(ours).Except(dropped, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var list = new JsonArray();
        foreach (string file in kept.Take(Math.Max(MaxRecentFiles, Math.Max(ours.Count, theirs.Count))))
            list.Add(file);
        return list;
    }

    private static IEnumerable<string> Names(JsonArray list) =>
        list.OfType<JsonValue>().Select(value => value.TryGetValue(out string? file) ? file : null).OfType<string>();

    private sealed class FiniteNumber : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            double number = reader.GetDouble();
            return double.IsFinite(number) ? number : throw new JsonException();
        }

        public override void Write(Utf8JsonWriter writer, double number, JsonSerializerOptions options) =>
            writer.WriteNumberValue(number);
    }
}

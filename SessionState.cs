using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Jester;

/// <summary>When and how big a file was on disk, to tell later whether it changed. The time is kept in memory only: a session
/// holds the length and a hash of the content instead, and one with a time is from an older Jester. 0 stands for no time.</summary>
internal sealed record DiskStamp(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long LastWriteUtcTicks, long Length)
{
    /// <summary>The stamp as a session keeps it. It equals no stamp taken from a file, so the content is compared.</summary>
    public DiskStamp WithoutTime() => this with { LastWriteUtcTicks = 0 };

    /// <summary>The file's stamp now, or null when it is missing or unreadable. A symbolic link gives
    /// the stamp of the file it leads to, so that a change of that file is seen.</summary>
    public static DiskStamp? Of(string path)
    {
        try
        {
            var info = new FileInfo(FileIdentity.Target(path));
            return info.Exists ? new DiskStamp(info.LastWriteTimeUtc.Ticks, info.Length) : null;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// One tab as the session keeps it. A saved file is only its path, read back from
/// disk on start. A tab with unsaved edits keeps its text, so nothing typed is lost
/// between runs. Both keep the length and a hash of the file as it was last read or saved.
/// </summary>
internal sealed class SessionTab
{
    [JsonConverter(typeof(ExactTextConverter))]
    public string? Path { get; set; }

    /// <summary>The unsaved text, or null for a saved file that is read from disk.</summary>
    [JsonConverter(typeof(ExactTextConverter))]
    public string? Text { get; set; }

    public int Caret { get; set; }
    /// <summary>The code page of the file or text; null in a tab of an older session that kept none, whose file is then detected afresh.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CodePage { get; set; }
    public bool Bom { get; set; }
    public DiskStamp? Disk { get; set; }

    /// <summary>A hash of the file's bytes last read or saved, which any edits were made against; missing in older sessions.</summary>
    public byte[]? Hash { get; set; }

    /// <summary>A saved file that was missing at a start while its folder and drive did not answer, carried on since and named
    /// then; written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unreached { get; set; }

    public bool IsDirty => Text is not null;

    /// <summary>The tab as it is written: one carried on from an older session loses the time that one held.</summary>
    public SessionTab WithoutTime()
    {
        if (Disk is null || Disk.LastWriteUtcTicks == 0)
            return this;
        return new SessionTab
        {
            Path = Path,
            Text = Text,
            Caret = Caret,
            CodePage = CodePage,
            Bom = Bom,
            Disk = Disk.WithoutTime(),
            Hash = Hash,
            Unreached = Unreached,
        };
    }
}

/// <summary>Every tab of one window, in order, and which one was active.</summary>
internal sealed class SessionSnapshot : IJsonOnDeserialized
{
    /// <summary>The form of the session file this Jester writes and reads; one without a number is of the first.</summary>
    public const int CurrentFormat = 1;

    /// <summary>The form of the session file, written first, so that it is read before the rest.</summary>
    public int Format { get; set; } = CurrentFormat;

    /// <summary>When an older Jester wrote the session; read to put such sessions in order, and never written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DateTime SavedUtc { get; set; }

    /// <summary>The place of this write among those of all windows: the session with the highest was written last. 0 in an
    /// older session, which comes before any with a place.</summary>
    public long Order { get; set; }

    /// <summary>The number of the write that made this file; of two files of one id the higher is the newer. 0 in an older session.</summary>
    public long Sequence { get; set; }

    /// <summary>The tabs this write left out, each with the id of its own file where it has one; null in an older session.</summary>
    public List<LeftOutTab>? LeftOut { get; set; }

    /// <summary>The ids of session files whose texts this session holds or that were answered for, that were still on the disk
    /// when it was written: a start that reads this session whole, and the own files it names, does not take their tabs again.
    /// Null in an older session.</summary>
    public List<string>? Superseded { get; set; }

    public int ActiveTab { get; set; }
    public List<SessionTab> Tabs { get; set; } = new();

    // A hand-edited or damaged session file can hold null for the tab list or a tab; read those as missing.
    void IJsonOnDeserialized.OnDeserialized()
    {
        // The active tab is a position in Tabs, so it moves back past each dropped tab; a dropped last tab passes it to the one before.
        if (Tabs is not null && ActiveTab >= 0 && ActiveTab < Tabs.Count)
        {
            int kept = Tabs.Count(t => t is not null);
            ActiveTab = Math.Clamp(ActiveTab - Tabs.Take(ActiveTab).Count(t => t is null), 0, Math.Max(0, kept - 1));
        }
        Tabs = Tabs?.Where(t => t is not null).ToList() ?? new();
        LeftOut = LeftOut?.Where(l => l is not null).ToList();
        Superseded = Superseded?.Where(id => id is not null).ToList();
    }
}

/// <summary>The rules for what the session keeps and how stored sessions come back.</summary>
internal static class SessionState
{
    /// <summary>What to keep of a tab, or null for a blank Untitled tab that holds nothing.</summary>
    public static SessionTab? Capture(string? path, string text, bool isDirty, int caret, Encoding encoding, DiskStamp? disk,
        byte[]? hash = null)
    {
        if (path is null && text.Length == 0)
            return null;

        var (codePage, bom) = Describe(encoding);
        bool keepText = isDirty || path is null;
        return new SessionTab
        {
            Path = path,
            Text = keepText ? text : null,
            Caret = keepText ? Math.Clamp(caret, 0, text.Length) : caret,
            CodePage = codePage,
            Bom = bom,
            Disk = path is null ? null : disk?.WithoutTime(),
            Hash = path is null ? null : hash,
        };
    }

    /// <summary>A snapshot of the given tabs; the active index counts only the tabs kept. Carried stored tabs stand first, so
    /// that Merge gives a file's name to the edits typed since, and are not the active tab while the window has one.</summary>
    public static SessionSnapshot Snapshot(IReadOnlyList<SessionTab?> tabs, int selectedIndex,
        IReadOnlyList<SessionTab>? carried = null)
    {
        var kept = new List<SessionTab>();
        int active = 0;
        for (int i = 0; i < tabs.Count; i++)
        {
            if (i == selectedIndex)
                active = kept.Count;
            if (tabs[i] is { } tab)
                kept.Add(tab);
        }
        int lead = kept.Count > 0 ? carried?.Count ?? 0 : 0;
        return new SessionSnapshot
        {
            Format = SessionSnapshot.CurrentFormat,
            ActiveTab = lead + Math.Clamp(active, 0, Math.Max(0, kept.Count - 1)),
            Tabs = [.. carried ?? [], .. kept],
        };
    }

    /// <summary>
    /// Several stored sessions (windows that were closed, or crashed, while another was
    /// open) become one tab list: oldest first, each in its own order, and the newest
    /// session's active tab stays active. A saved file open in more than one comes back
    /// once. Two sets of unsaved edits to the same file both come back: the newest stays
    /// on the file, the older ones as Untitled tabs, so neither is lost.
    /// </summary>
    public static SessionSnapshot Merge(IEnumerable<SessionSnapshot> snapshots)
    {
        var ordered = snapshots.OrderBy(s => s.Order).ThenBy(s => s.SavedUtc).ToList();
        var newest = ordered.Count > 0 ? ordered[^1] : null;

        // The newest unsaved edits for each file, which keep the file's path.
        var newestEdit = new Dictionary<string, SessionTab>(StringComparer.OrdinalIgnoreCase);
        foreach (var tab in ordered.SelectMany(s => s.Tabs))
            if (tab.Path is not null && tab.IsDirty)
                newestEdit[tab.Path] = tab;

        var merged = new SessionSnapshot { Order = newest?.Order ?? 0, SavedUtc = newest?.SavedUtc ?? default };
        var byPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var snapshot in ordered)
        {
            for (int i = 0; i < snapshot.Tabs.Count; i++)
            {
                var tab = snapshot.Tabs[i];
                int index = Add(tab);
                if (ReferenceEquals(snapshot, newest) && i == snapshot.ActiveTab)
                    merged.ActiveTab = index;
            }
        }
        return merged;

        int Add(SessionTab tab)
        {
            if (tab.Path is null)
            {
                merged.Tabs.Add(tab);
                return merged.Tabs.Count - 1;
            }

            if (tab.IsDirty && !ReferenceEquals(newestEdit[tab.Path], tab))
            {
                // Older edits to a file that has newer ones elsewhere: keep the words.
                merged.Tabs.Add(new SessionTab { Text = tab.Text, Caret = tab.Caret, CodePage = tab.CodePage, Bom = tab.Bom });
                return merged.Tabs.Count - 1;
            }

            if (byPath.TryGetValue(tab.Path, out int existing))
            {
                // Already listed; unsaved edits win over the saved copy.
                if (tab.IsDirty)
                    merged.Tabs[existing] = tab;
                return existing;
            }

            byPath[tab.Path] = merged.Tabs.Count;
            merged.Tabs.Add(tab);
            return merged.Tabs.Count - 1;
        }
    }

    /// <summary>
    /// Whether a file with unsaved edits was changed (or deleted) on disk after the edits
    /// began, so saving them would overwrite someone else's version.
    /// </summary>
    public static bool ChangedOnDisk(SessionTab tab, DiskStamp? now) =>
        tab.Path is not null && tab.IsDirty && tab.Disk != now;

    /// <summary>The encoding to read a saved file in on start, or null to detect it afresh. A
    /// file reopened in another encoding keeps it for as long as the file is unchanged on disk. Without a time, the
    /// length only says that it may be: the hash of the content has the last word once it is read.</summary>
    public static Encoding? KeptEncoding(SessionTab tab, DiskStamp? now) =>
        tab.Path is not null && !tab.IsDirty && tab.CodePage is { } codePage && tab.Disk is { } kept && now is not null
            && (kept == now || (kept.LastWriteUtcTicks == 0 && kept.Length == now.Length && tab.Hash is not null))
            ? ToEncoding(codePage, tab.Bom)
            : null;

    /// <summary>The tab to select once the restored tabs are open, given which of the
    /// stored tabs could be opened. A tab that failed passes the focus to the next one.</summary>
    public static int RestoredActive(IReadOnlyList<bool> opened, int active)
    {
        int count = opened.Count(o => o);
        if (count == 0)
            return 0;
        int before = opened.Take(Math.Clamp(active, 0, opened.Count)).Count(o => o);
        return Math.Min(before, count - 1);
    }

    /// <summary>An encoding as code page and byte-order mark, which is all a text editor
    /// needs to write the file the same way again.</summary>
    public static (int CodePage, bool Bom) Describe(Encoding encoding) =>
        (encoding.CodePage, encoding.GetPreamble().Length > 0);

    /// <summary>The encoding for a stored code page. An unknown one falls back to UTF-8.</summary>
    public static Encoding ToEncoding(int codePage, bool bom)
    {
        try
        {
            return codePage switch
            {
                65001 => new UTF8Encoding(encoderShouldEmitUTF8Identifier: bom),
                1200 => new UnicodeEncoding(bigEndian: false, byteOrderMark: bom),
                1201 => new UnicodeEncoding(bigEndian: true, byteOrderMark: bom),
                12000 => new UTF32Encoding(bigEndian: false, byteOrderMark: bom),
                12001 => new UTF32Encoding(bigEndian: true, byteOrderMark: bom),
                _ => CodePage(codePage),
            };
        }
        catch
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }

        static Encoding CodePage(int codePage)
        {
            // .NET only ships UTF and ASCII encodings; the Windows code pages need this provider.
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(codePage);
        }
    }
}

/// <summary>Keeps half a surrogate pair in a text, for which the serializer writes U+FFFD and whose escape it cannot read back.</summary>
internal sealed class ExactTextConverter : JsonConverter<string>
{
    // The longest text WriteStringValue takes, so that a longer one with half a pair is left out as too large all the same.
    private const int MaxLength = 166_666_666;

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        try
        {
            return reader.GetString();
        }
        catch (InvalidOperationException) when (reader.TokenType == JsonTokenType.String)
        {
            byte[] raw = reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan.ToArray();
            // Bytes that are not UTF-8 are damage, as before; only the escape of half a pair is read here.
            if (!Utf8.IsValid(raw))
                throw;
            return Unescape(raw);
        }
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        if (!HasHalfPair(value))
        {
            writer.WriteStringValue(value);
            return;
        }
        if (value.Length > MaxLength)
            throw new ArgumentException("The text is too long for one JSON string.", nameof(value));
        // Escaped as the serializer escapes any text, but for each half pair, whose own escape stands where it would write U+FFFD.
        var json = new StringBuilder(value.Length + 16).Append('"');
        int start = 0;
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                i++;
            else if (char.IsSurrogate(value[i]))
            {
                json.Append(JsonEncodedText.Encode(value.AsSpan(start, i - start)).Value);
                json.Append(CultureInfo.InvariantCulture, $"\\u{(int)value[i]:X4}");
                start = i + 1;
            }
        }
        json.Append(JsonEncodedText.Encode(value.AsSpan(start)).Value);
        writer.WriteRawValue(json.Append('"').ToString(), skipInputValidation: true);
    }

    private static bool HasHalfPair(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                i++;
            else if (char.IsSurrogate(text[i]))
                return true;
        }
        return false;
    }

    // The reader has checked the escapes already; a backslash is never inside a UTF-8 sequence.
    private static string Unescape(ReadOnlySpan<byte> raw)
    {
        var text = new StringBuilder(raw.Length);
        int start = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] != (byte)'\\')
                continue;
            text.Append(Encoding.UTF8.GetString(raw[start..i]));
            char escaped = (char)raw[++i];
            if (escaped == 'u')
            {
                text.Append((char)int.Parse(raw.Slice(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                i += 4;
            }
            else
            {
                text.Append(escaped switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => escaped });
            }
            start = i + 1;
        }
        return text.Append(Encoding.UTF8.GetString(raw[start..])).ToString();
    }
}

/// <summary>A tab a session write left out: its file, null for an Untitled tab, and the id of the session file of its own
/// that holds its last stored version, null when there is none.</summary>
internal sealed class LeftOutTab
{
    public string? Path { get; set; }
    public string? Own { get; set; }
}

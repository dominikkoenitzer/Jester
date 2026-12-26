using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Jester;

/// <summary>Opening, saving, exporting and the recent-files list.</summary>
public partial class MainWindow
{
    // ---------------------------------------------------------------- File ops

    private void OpenViaDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open",
            Filter = "Text Documents (*.txt)|*.txt|All Files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true,
        };

        if (dialog.ShowDialog(this) == true)
            foreach (string file in dialog.FileNames)
                OpenFile(file);
    }

    /// <summary>Opens a file in a tab (focusing an existing tab if already open), reusing
    /// a lone blank document. Safe to call from the command line, the Open dialog, drag
    /// &amp; drop, recent files, and search results.</summary>
    public void OpenFile(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch { full = path; }

        var existing = TabsOnFile(_docs, full).FirstOrDefault();
        if (existing is not null)
        {
            Tabs.SelectedItem = existing;
            AddRecentFile(full);
            return;
        }

        string text;
        Encoding encoding;
        var stamp = DiskStamp.Of(full);
        try
        {
            (text, encoding) = ReadFile(full);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, OpenFailure(full, ex),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (LooksBinary(text) && MessageBox.Show(this, $"{DisplayName(full)} does not look like a text file.\n\nOpen it anyway?",
                AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        DocumentTab target = _docs.Count == 1 && IsPristineEmpty(_docs[0])
            ? _docs[0]
            : CreateEmptyTab(select: false);

        LoadInto(target, text, full, encoding, stamp);
        Tabs.SelectedItem = target;
        AddRecentFile(full);
    }

    private static bool IsPristineEmpty(DocumentTab tab) =>
        tab.FilePath is null && !tab.IsDirty && tab.Editor.Document.TextLength == 0;

    private bool Save(DocumentTab tab) => tab.FilePath is null ? SaveAs(tab) : WriteToFile(tab, tab.FilePath);

    private bool SaveAs(DocumentTab tab)
    {
        var dialog = SaveAsDialog(tab);
        return dialog.ShowDialog(this) == true && WriteToFile(tab, dialog.FileName);
    }

    internal static SaveFileDialog SaveAsDialog(DocumentTab tab) => new()
    {
        Title = "Save As",
        Filter = "Text Documents (*.txt)|*.txt|All Files (*.*)|*.*",
        FileName = tab.FilePath is null ? tab.UntitledName + ".txt" : Path.GetFileName(tab.FilePath),
        // Empty for a new tab, which leaves the dialog in the folder it last used.
        InitialDirectory = tab.FilePath is null ? "" : Path.GetDirectoryName(tab.FilePath) ?? "",
        DefaultExt = ".txt",
        AddExtension = true,
    };

    private void SaveAll()
    {
        foreach (var tab in _docs.ToList())
            if (tab.IsDirty && !Save(tab))
                break;
    }

    private bool WriteToFile(DocumentTab tab, string path)
    {
        try
        {
            List<DocumentTab> others;
            bool replaceUnmappable = false, overwriteChanged = false;
            while (true)
            {
                try
                {
                    others = WriteTab(_docs, tab, path, FileOps.Real, replaceUnmappable, overwriteChanged);
                    break;
                }
                catch (EncoderFallbackException)
                {
                    if (MessageBox.Show(this,
                            $"Some characters in {tab.Name} do not exist in {DescribeEncoding(tab.Encoding)}, so saving replaces them.\n\nSave it anyway?",
                            AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                        return false;
                    replaceUnmappable = true;
                }
                catch (FileChangedOnDiskException changed)
                {
                    if (!ConfirmOverwrite(tab, path, changed.Deleted))
                        return false;
                    overwriteChanged = true;
                }
            }

            foreach (var other in others)
                CloseTab(other);
            AddRecentFile(path);
            if (ReferenceEquals(tab, Active))
                UpdateTitle();
            return true;
        }
        catch (Exception ex)
        {
            // The file is gone and only a temp file holds the text, so the tab must not close without asking.
            if (ex is TextLeftInTempException)
            {
                tab.IsDirty = true;
                UpdateTitle();
            }
            MessageBox.Show(this, SaveFailure(path, ex),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>Writes the tab's text to the path and makes it the one tab on that file, as
    /// <see cref="OpenFile"/> expects. Another tab on the file is returned to be closed, or,
    /// when it has unsaved edits, keeps them as an untitled tab.</summary>
    internal static List<DocumentTab> WriteTab(IEnumerable<DocumentTab> docs, DocumentTab tab, string path, FileOps files,
        bool replaceUnmappable = false, bool overwriteChanged = false)
    {
        // Another program changed or deleted the tab's file since the tab read or saved it: the caller asks first.
        // A folder that cannot be reached is no sign of a deleted file; the save then fails with its own message.
        if (!overwriteChanged && tab.Disk is { } read && TabsOnFile([tab], path).Count > 0 && DiskStamp.Of(path) is var now && now != read
            && (now is not null || Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(path)))))
            throw new FileChangedOnDiskException(deleted: now is null);

        SafeWrite(path, tab.Editor.Text, tab.Encoding, files, replaceUnmappable);
        tab.FilePath = path;
        tab.Disk = DiskStamp.Of(path);
        tab.ChangedOnDisk = false;
        tab.IsDirty = false;

        var others = TabsOnFile(docs.Where(d => !ReferenceEquals(d, tab)), path);
        foreach (var other in others.Where(d => d.IsDirty))
        {
            other.FilePath = null;
            other.Disk = null;
            other.ChangedOnDisk = false;
        }
        return others.Where(d => !d.IsDirty).ToList();
    }

    /// <summary>Asks before a save goes over a file another program changed or deleted. A reload
    /// keeps the tab's unsaved text in a new tab, so neither version is lost.</summary>
    private bool ConfirmOverwrite(DocumentTab tab, string path, bool deleted)
    {
        _askingAboutDisk = true;
        try
        {
            Tabs.SelectedItem = tab;
            bool save;
            if (deleted)
            {
                save = MessageBox.Show(this, $"{tab.Name} is no longer in {Path.GetDirectoryName(Path.GetFullPath(path))}.\n\nSave it there again?",
                    AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
            }
            else
            {
                var answer = MessageBox.Show(this,
                    $"{tab.Name} was changed by another program.\n\nSave your text over it? No reloads it" +
                    (tab.IsDirty ? " and moves your unsaved text to a new tab." : "."),
                    AppName, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
                if (answer == MessageBoxResult.No && Reload(tab))
                    return false;
                save = answer == MessageBoxResult.Yes;
            }
            // Not saved and not reloaded: the tab says so and counts as unsaved, as its text is no longer what is on disk.
            if (!save)
            {
                tab.ChangedOnDisk = true;
                tab.IsDirty = true;
                UpdateTitle();
            }
            return save;
        }
        finally
        {
            _askingAboutDisk = false;
        }
    }

    // Set while a question about a file on disk is open, so the focus coming back does not ask again.
    private bool _askingAboutDisk;

    /// <summary>When the window gets the focus, asks about each file another program changed since
    /// its tab read it: reload it, or keep the tab's text and mark the tab.</summary>
    private void CheckFilesOnDisk()
    {
        // Also run for a dialog of Jester's own that just closed, so only when the window itself is up and active.
        if (_askingAboutDisk || _sessionClosed || !IsActive)
            return;

        var tabs = _docs.Where(d => d.FilePath is not null && d.Disk is not null && !d.ChangedOnDisk).ToList();
        if (tabs.Count == 0)
            return;
        // Stamps come side by side and are not waited for long, so a share that does not answer never holds the window.
        var stamps = tabs.Select(d => d.FilePath!).Select(path => Task.Run(() => DiskStamp.Of(path))).ToArray();
        Task.WaitAll(stamps, TimeSpan.FromMilliseconds(500));

        _askingAboutDisk = true;
        try
        {
            for (int i = 0; i < tabs.Count; i++)
            {
                var tab = tabs[i];
                // A deleted file is said before it is saved again; a file still being looked up is asked about next time.
                if (!stamps[i].IsCompletedSuccessfully || stamps[i].Result is not { } now || now == tab.Disk || !_docs.Contains(tab))
                    continue;

                Tabs.SelectedItem = tab;
                string question = $"{tab.Name} was changed by another program.\n\nReload it?" +
                    (tab.IsDirty ? " Your unsaved text moves to a new tab." : "");
                if (MessageBox.Show(this, question, AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes
                    || !Reload(tab))
                {
                    // The text in the tab is now not what is on disk, so it is kept as unsaved.
                    tab.ChangedOnDisk = true;
                    tab.IsDirty = true;
                    UpdateTitle();
                }
            }
        }
        finally
        {
            _askingAboutDisk = false;
        }
    }

    /// <summary>Reads the tab's file again. Unsaved text first moves to a new tab beside it, so it is
    /// not lost. False when the file could not be read, and the tab is left as it was.</summary>
    private bool Reload(DocumentTab tab)
    {
        string path = tab.FilePath!;
        string text;
        Encoding encoding;
        var stamp = DiskStamp.Of(path);
        try
        {
            (text, encoding) = ReadFile(path);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, OpenFailure(path, ex),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (tab.IsDirty)
        {
            var copy = CreateEmptyTab(select: false);
            LoadInto(copy, tab.Editor.Text, null, tab.Encoding);
            copy.IsDirty = true;
            _docs.Move(_docs.IndexOf(copy), _docs.IndexOf(tab) + 1);
        }

        LoadInto(tab, text, path, encoding, stamp);
        Tabs.SelectedItem = tab;
        ScheduleSessionSave();
        RefreshStatus();
        UpdateTitle();
        SyncFormatMenus();
        return true;
    }

    /// <summary>The tabs on the file at the path, found by the file's identity, so another name for
    /// the same file finds them and a name that differs only in capitals does not; by the path
    /// only when the file is missing.</summary>
    internal static List<DocumentTab> TabsOnFile(IEnumerable<DocumentTab> docs, string path)
    {
        var withFiles = docs.Where(d => d.FilePath is not null).ToList();
        if (withFiles.Count == 0)
            return withFiles;
        var ids = FileIdentity.Of([path, .. withFiles.Select(d => d.FilePath!)]);
        return withFiles.Where((d, i) => FileIdentity.Same(path, ids[0], d.FilePath!, ids[i + 1])).ToList();
    }

    /// <summary>Writes to a temp file in the same directory then atomically swaps it in,
    /// so an interrupted or failed write can never truncate the existing file. A code page
    /// that cannot hold a character throws <see cref="EncoderFallbackException"/> and leaves
    /// the file as it was, unless the caller allows the replacement.</summary>
    internal static void SafeWrite(string path, string text, Encoding encoding, FileOps files,
        bool replaceUnmappable = false) =>
        SafeWrite(path, temp => files.WriteText(temp, text, replaceUnmappable ? encoding : Strict(encoding)), files);

    /// <summary>Has <paramref name="write"/> fill a temp file in the same directory, then swaps
    /// it in, so a write that fails part way leaves the existing file as it was.</summary>
    internal static void SafeWrite(string path, Action<string> write, FileOps files)
    {
        string full = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(full) ?? Directory.GetCurrentDirectory();
        // Not named after the file: a name near the 255-character limit would leave no room for the rest.
        string temp = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");

        bool onlyCopy = false;
        try
        {
            try
            {
                write(temp);
            }
            catch (UnauthorizedAccessException ex) when (!File.Exists(temp) && (!File.Exists(full) || CanWrite(full)))
            {
                // No temp file could be made: the folder does not let new files in, though the file itself may be written.
                throw new FolderDeniesNewFilesException(ex);
            }
            if (!File.Exists(full))
            {
                files.Move(temp, full, overwrite: false);
            }
            else
            {
                try
                {
                    files.Replace(temp, full);
                }
                catch when (!File.Exists(full) && File.Exists(temp))
                {
                    // ReplaceFile can fail after it took the file away (ERROR_UNABLE_TO_MOVE_REPLACEMENT).
                    onlyCopy = true;
                    try
                    {
                        files.Move(temp, full, overwrite: false);
                    }
                    catch (Exception ex) when (!File.Exists(full))
                    {
                        // The file is gone and the text is only in the temp file, so the message has to say where.
                        throw new TextLeftInTempException(temp, ex);
                    }
                }
            }
        }
        finally
        {
            if (!onlyCopy && File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch { /* best-effort cleanup of the temp file */ }
            }
        }
    }

    // Opening for writing changes nothing in the file; it only asks whether the user may write it.
    private static bool CanWrite(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Encoding Strict(Encoding encoding)
    {
        // A UTF encoding holds every character; a code page would write "?" or a look-alike instead.
        if (encoding is UTF8Encoding or UnicodeEncoding or UTF32Encoding)
            return encoding;

        var strict = (Encoding)encoding.Clone();
        strict.EncoderFallback = EncoderFallback.ExceptionFallback;
        return strict;
    }

    /// <summary>Reads a text file, honouring a byte-order mark if present. With a UTF-8 mark or
    /// none, the bytes are UTF-8 only if they are valid UTF-8; otherwise they are read in the
    /// ANSI code page. The detected encoding is returned so the file round-trips faithfully.</summary>
    internal static (string Text, Encoding Encoding) ReadFile(string path)
    {
        byte[] bytes = ReadAllBytes(path);
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            // The reader would swap in a UTF-8 decoder that does not throw at a UTF-8 mark, so decode past the mark here.
            ReadOnlySpan<byte> mark = Encoding.UTF8.Preamble;
            if (bytes.AsSpan().StartsWith(mark))
                return (strictUtf8.GetString(bytes, mark.Length, bytes.Length - mark.Length), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            using var reader = new StreamReader(new MemoryStream(bytes), strictUtf8, detectEncodingFromByteOrderMarks: true);
            string text = reader.ReadToEnd();
            // Save with a UTF-8 encoder that does not throw, as before; the strict one is only for reading.
            Encoding encoding = ReferenceEquals(reader.CurrentEncoding, strictUtf8)
                ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
                : reader.CurrentEncoding;
            // The UTF-16 and UTF-32 decoders put U+FFFD where the bytes are not whole, and saving would write it over them.
            if (ReferenceEquals(reader.CurrentEncoding, strictUtf8) || Keeps(encoding, text, bytes.AsSpan(encoding.Preamble.Length)))
                return (text, encoding);
        }
        catch (DecoderFallbackException)
        {
            // Not UTF-8. Decoding it as UTF-8 anyway turned every invalid byte into U+FFFD,
            // and saving then wrote EF BF BD over the original character.
        }

        Encoding ansi = AnsiEncoding();
        string ansiText = ansi.GetString(bytes);
        // A double-byte code page has bytes it cannot give back; Windows-1252 keeps every byte.
        if (!Keeps(ansi, ansiText, bytes))
        {
            ansi = Windows1252();
            ansiText = ansi.GetString(bytes);
        }
        return (ansiText, ansi);
    }

    // The longest byte array .NET can hold (Array.MaxLength); a longer file cannot be read at all.
    private const long MaxFileBytes = 0x7FFFFFC7;

    /// <summary>Every byte of the file. Writing and deleting stay shared, so a file another program
    /// keeps open for writing, like a live log, still opens; it is read as far as it was long.</summary>
    internal static byte[] ReadAllBytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.SequentialScan);
        long length = stream.CanSeek ? stream.Length : 0;
        // Checked before reading: a longer file does not fit in one array, so it cannot be held at all.
        if (length > MaxFileBytes)
            throw new FileTooLargeException(length);
        if (length == 0)
        {
            // A file that tells no length, like a device, is read to its end, as File.ReadAllBytes did.
            using var rest = new MemoryStream();
            stream.CopyTo(rest);
            return rest.ToArray();
        }
        var bytes = new byte[length];
        int read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return read == bytes.Length ? bytes : bytes[..read];
    }

    /// <summary>Whether the text read from a file holds a NUL character, which text files do not and most binary files do.</summary>
    internal static bool LooksBinary(string text) => text.Contains('\0');

    /// <summary>Whether saving the text in the encoding gives these bytes back.</summary>
    private static bool Keeps(Encoding encoding, string text, ReadOnlySpan<byte> bytes) =>
        encoding.GetBytes(text).AsSpan().SequenceEqual(bytes);

    /// <summary>Reads a text file in the encoding the user chose rather than the detected one. Bytes the
    /// encoding cannot read would turn into U+FFFD and be written over on the next save, so a file whose
    /// text does not encode back to the bytes after its mark throws <see cref="DecoderFallbackException"/>.</summary>
    internal static (string Text, Encoding Encoding) ReadFile(string path, Encoding encoding)
    {
        byte[] bytes = ReadAllBytes(path);
        string text = Decode(bytes, encoding);
        if (!Keeps(encoding, text, bytes.AsSpan(MarkLength(bytes, encoding))))
            throw new DecoderFallbackException($"The file does not fit {encoding.WebName}.");
        return (text, encoding);
    }

    /// <summary>Decodes the bytes, leaving out a byte-order mark that belongs to the encoding.</summary>
    internal static string Decode(byte[] bytes, Encoding encoding)
    {
        int skip = MarkLength(bytes, encoding);
        return encoding.GetString(bytes, skip, bytes.Length - skip);
    }

    private static int MarkLength(byte[] bytes, Encoding encoding)
    {
        // Any UTF-8 drops the UTF-8 mark, so UTF-8 without one does not show it as a character.
        ReadOnlySpan<byte> bom = encoding is UTF8Encoding ? Encoding.UTF8.Preamble : encoding.Preamble;
        return !bom.IsEmpty && bytes.AsSpan().StartsWith(bom) ? bom.Length : 0;
    }

    internal static Encoding ReopenEncoding(string kind) => kind switch
    {
        "utf-8-bom" => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
        "utf-16le" => Encoding.Unicode,
        "utf-16be" => Encoding.BigEndianUnicode,
        "windows-1252" => Windows1252(),
        "ansi" => AnsiEncoding(),
        _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
    };

    private static Encoding Windows1252()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }

    private void FileMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        // Only a file on disk can be read again.
        ReopenMenu.IsEnabled = Active?.FilePath is not null;
        AnsiReopenMenuItem.Header = $"ANSI (Windows-{AnsiEncoding().CodePage})";
    }

    private void ReopenWithEncoding_Click(object sender, RoutedEventArgs e)
    {
        if (Active is not { FilePath: { } path } tab || sender is not MenuItem { Tag: string kind } item)
            return;

        if (tab.IsDirty && MessageBox.Show(this,
                $"Reopening {tab.Name} discards your unsaved changes to it.\n\nReopen it anyway?",
                AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        string text;
        Encoding encoding = ReopenEncoding(kind);
        var stamp = DiskStamp.Of(path);
        try
        {
            (text, encoding) = ReadFile(path, encoding);
        }
        catch (DecoderFallbackException)
        {
            MessageBox.Show(this, $"{tab.Name} does not fit {item.Header}, so it stays as it was.",
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, OpenFailure(path, ex),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        LoadInto(tab, text, path, encoding, stamp);
        ScheduleSessionSave();
        RefreshStatus();
        UpdateTitle();
        SyncFormatMenus();
    }

    private static Encoding AnsiEncoding()
    {
        // .NET only ships UTF and ASCII encodings; the Windows code pages need this provider.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage); }
        catch { return Encoding.GetEncoding(1252); }
    }

    /// <summary>One plain sentence for a file that could not be read; the exception's own text stays out.</summary>
    internal static string OpenFailure(string path, Exception ex)
    {
        string name = DisplayName(path);
        // Reading a folder fails as access denied, which would send the user looking for a permission problem.
        if (Directory.Exists(path))
            return $"{name} is a folder, not a file.";

        return ex switch
        {
            FileTooLargeException large => $"{name} is {large.Length / (1024.0 * 1024 * 1024):0.0} GB, which is too large to open.",
            FileNotFoundException or DirectoryNotFoundException => $"Could not find {name}.",
            UnauthorizedAccessException => $"You do not have permission to open {name}.",
            IOException io when IsInUse(io) => $"{name} is in use by another program.",
            _ => $"Could not open {name}.",
        };
    }

    internal static string SaveFailure(string path, Exception ex) =>
        WriteFailure(path, ex) ?? $"Could not save {DisplayName(path)}.";

    internal static string ExportFailure(string path, Exception ex) =>
        WriteFailure(path, ex) ?? $"Could not export {DisplayName(path)}.";

    private static string? WriteFailure(string path, Exception ex)
    {
        string name = DisplayName(path);
        return ex switch
        {
            TextLeftInTempException kept => $"{name} is missing, and the new version is in {kept.Temp}.",
            FolderDeniesNewFilesException => $"The folder of {name} does not allow new files, so save it in another place.",
            DirectoryNotFoundException => $"The folder for {name} no longer exists.",
            UnauthorizedAccessException => $"You do not have permission to save {name} there.",
            IOException io when IsInUse(io) => $"{name} is in use by another program.",
            IOException io when (io.HResult & 0xFFFF) is 39 or 112 => $"There is not enough disk space to save {name}.",
            _ => null,
        };
    }

    // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION.
    private static bool IsInUse(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    private static string DisplayName(string path)
    {
        string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return name.Length > 0 ? name : path;
    }

    /// <summary>Returns true if it is safe to discard the given document.</summary>
    private bool ConfirmClose(DocumentTab tab)
    {
        if (!tab.IsDirty)
            return true;

        Tabs.SelectedItem = tab;
        var result = MessageBox.Show(this, $"Do you want to save changes to {tab.Name}?",
            AppName, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);

        return result switch
        {
            MessageBoxResult.Yes => Save(tab),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private void ExportToPdf()
    {
        if (Active is not { } tab)
            return;

        string suggested = (tab.FilePath is null
            ? tab.UntitledName
            : Path.GetFileNameWithoutExtension(tab.FilePath)) + ".pdf";

        var dialog = new SaveFileDialog
        {
            Title = "Export to PDF",
            Filter = "PDF Document (*.pdf)|*.pdf",
            FileName = suggested,
            DefaultExt = ".pdf",
            AddExtension = true,
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            string title = tab.FilePath is null ? tab.UntitledName : Path.GetFileName(tab.FilePath);
            PdfExporter.Export(dialog.FileName, tab.Editor.Text, title, _fontFamily.Source, _baseFontSizePoints);

            var open = MessageBox.Show(this, "PDF exported successfully.\n\nOpen it now?",
                AppName, MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (open == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ExportFailure(dialog.FileName, ex),
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ------------------------------------------------------------ Recent files

    private void AddRecentFile(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch { return; }

        _recentFiles.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        _recentFiles.Insert(0, full);
        _settings.FileOpened(full);
        if (_recentFiles.Count > MaxRecentFiles)
            _recentFiles.RemoveRange(MaxRecentFiles, _recentFiles.Count - MaxRecentFiles);

        RebuildRecentMenu();
        ScheduleSettingsSave();
    }

    private void RebuildRecentMenu()
    {
        RecentFilesMenu.Items.Clear();

        if (_recentFiles.Count == 0)
        {
            RecentFilesMenu.Items.Add(new MenuItem { Header = "(no recent files)", IsEnabled = false });
            return;
        }

        int n = 1;
        foreach (string path in _recentFiles)
        {
            var item = new MenuItem { Header = $"_{n} {Path.GetFileName(path)}", ToolTip = path, Tag = path };
            item.Click += RecentFile_Click;
            RecentFilesMenu.Items.Add(item);
            n++;
        }

        RecentFilesMenu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "_Clear Recent Files" };
        clear.Click += (_, _) => { _recentFiles.Clear(); RebuildRecentMenu(); ScheduleSettingsSave(); };
        RecentFilesMenu.Items.Add(clear);
    }

    private void RecentFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string path })
            return;

        if (File.Exists(path))
        {
            OpenFile(path);
        }
        else
        {
            MessageBox.Show(this, $"The file no longer exists:\n\n{path}",
                AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            _recentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            RebuildRecentMenu();
            ScheduleSettingsSave();
        }
    }
}

/// <summary>The file changed or went away on disk since the tab read or saved it, so a save asks first.</summary>
internal sealed class FileChangedOnDiskException(bool deleted)
    : IOException(deleted ? "The file was deleted." : "The file was changed by another program.")
{
    public bool Deleted { get; } = deleted;
}

/// <summary>A save took the file away and could not put the new text in its place, which is left in <see cref="Temp"/>.</summary>
internal sealed class TextLeftInTempException(string temp, Exception inner)
    : IOException("The file was removed and the new text is in " + temp + ".", inner)
{
    public string Temp { get; } = temp;
}

/// <summary>A save could not make its temp file beside the file, because the folder does not allow new files.</summary>
internal sealed class FolderDeniesNewFilesException(Exception inner)
    : UnauthorizedAccessException("The folder does not allow new files.", inner)
{
}

/// <summary>The file is longer than any text Jester can hold, so it is not read at all.</summary>
internal sealed class FileTooLargeException(long length) : IOException("The file is too large to open.")
{
    public long Length { get; } = length;
}

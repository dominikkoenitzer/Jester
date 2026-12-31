using System.ComponentModel;
using System.IO;
using System.Text;
using ICSharpCode.AvalonEdit;

namespace Jester;

/// <summary>
/// Model for one open document/tab: its editor view plus the per-file state (path,
/// encoding, dirty flag). The tab header binds to <see cref="Header"/>, <see cref="IsDirty"/>
/// and <see cref="ToolTip"/>, which update automatically as the file is saved or edited.
/// </summary>
internal sealed class DocumentTab : INotifyPropertyChanged
{
    private static int _untitledCounter;

    private string? _filePath;
    private bool _isDirty;
    private bool _changedOnDisk;
    private Encoding _encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public EditorView View { get; } = new();

    public TextEditor Editor => View.Editor;

    public string UntitledName { get; }

    public DocumentTab()
    {
        int n = ++_untitledCounter;
        UntitledName = n == 1 ? "Untitled" : $"Untitled {n}";
    }

    public string? FilePath
    {
        get => _filePath;
        set
        {
            _filePath = value;
            Notify(nameof(Header));
            Notify(nameof(AutomationName));
            Notify(nameof(ToolTip));
            Notify(nameof(Name));
        }
    }

    // Told like the other changes, so that an answer given at closing no longer holds once the encoding is changed.
    public Encoding Encoding
    {
        get => _encoding;
        set
        {
            _encoding = value;
            Notify(nameof(Encoding));
        }
    }

    /// <summary>The file on disk as it was last read or saved, to tell whether it changed since.</summary>
    public DiskStamp? Disk { get; set; }

    /// <summary>A hash of the bytes last read or saved, to tell a change of the content from one of the time alone.</summary>
    public byte[]? Hash { get; set; }

    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            if (_isDirty == value)
                return;
            _isDirty = value;
            Notify(nameof(IsDirty));
            Notify(nameof(AutomationName));
        }
    }

    /// <summary>
    /// Unsaved text that another version of the file on disk, or its deletion, has overtaken: restored from
    /// the last session, or kept when a reload or a save over it was turned down. Saving asks first, so the tab says so until then.
    /// </summary>
    public bool ChangedOnDisk
    {
        get => _changedOnDisk;
        set
        {
            if (!value)
                OtherVersionSeen = false;
            if (_changedOnDisk == value)
                return;
            _changedOnDisk = value;
            Notify(nameof(Header));
            Notify(nameof(AutomationName));
            Notify(nameof(ToolTip));
        }
    }

    /// <summary>The mark came from another version of the file, or its deletion, seen since the tab read or saved it, so it goes
    /// again once the file holds the bytes of <see cref="Hash"/> once more.</summary>
    public bool OtherVersionSeen { get; set; }

    /// <summary>Unsaved only because its file went missing: the text is still what was last read or saved.</summary>
    public bool FileGone { get; set; }

    /// <summary>The encoding was chosen through Reopen with Encoding, so a reload tries it first.</summary>
    public bool EncodingChosen { get; set; }

    /// <summary>A yes to saving over another version whose save is still under way.</summary>
    public SaveYes? PendingYes { get; set; }

    /// <summary>File name (or the assigned "Untitled" name) with no dirty marker.</summary>
    public string Name => FilePath is null ? UntitledName : Path.GetFileName(FilePath);

    /// <summary>Tab caption: the name. Unsaved edits show as a dot beside it.</summary>
    public string Header => Name + (ChangedOnDisk ? " (changed on disk)" : "");

    /// <summary>What a screen reader announces for the tab: the caption, prefixed with "*"
    /// while there are unsaved edits, as the title bar shows it.</summary>
    public string AutomationName => (IsDirty ? "*" : "") + Header;

    /// <summary>Hover tooltip: the full path, or the placeholder name for new buffers.</summary>
    public string ToolTip => (FilePath ?? UntitledName) +
        (ChangedOnDisk ? "\nChanged on disk since these unsaved edits. Saving asks first." : "");

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

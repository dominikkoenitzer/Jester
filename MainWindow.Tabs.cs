using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Jester;

/// <summary>Creating, switching and closing document tabs.</summary>
public partial class MainWindow
{
    // --------------------------------------------------------- Tab lifecycle

    private DocumentTab CreateEmptyTab(bool select)
    {
        var tab = new DocumentTab();
        ApplyFormattingTo(tab);
        tab.PropertyChanged += (_, _) => ScheduleSessionSave();

        var ed = tab.Editor;
        ed.TextChanged += (_, _) => OnEditorTextChanged(tab);
        ed.TextArea.SelectionChanged += (_, _) => OnEditorSelectionChanged(tab);
        ed.TextArea.Caret.PositionChanged += (_, _) => OnEditorSelectionChanged(tab);
        ed.PreviewKeyDown += (_, e) => Editor_PreviewKeyDown(tab, e);
        ed.PreviewMouseWheel += Editor_PreviewMouseWheel;
        ed.PreviewDragEnter += Editor_PreviewDragOver;
        ed.PreviewDragOver += Editor_PreviewDragOver;
        ed.PreviewDrop += Editor_PreviewDrop;

        _docs.Add(tab);
        if (select)
            Tabs.SelectedItem = tab;
        return tab;
    }

    /// <summary>Puts the text in the tab. <paramref name="read"/> is the file's stamp from before it was
    /// read, so a change made while it was read still counts as a change, and <paramref name="hash"/> that of the bytes read.
    /// A text that cannot be put in, as when memory runs out on a big file, leaves the tab's text, file, encoding, stamp,
    /// hash and marks as they were; when its old text cannot be put back, the tab never looks saved.</summary>
    internal static Filled Fill(DocumentTab tab, string text, string? path, Encoding encoding, DiskStamp? read, byte[]? hash,
        ref bool loading, out Exception? failure)
    {
        failure = null;
        string? old = null;
        int caret = tab.Editor.CaretOffset;
        loading = true;
        try
        {
            old = tab.Editor.Text;
            // Also puts the caret at the start and begins a new undo history.
            tab.Editor.Text = text;
        }
        catch (Exception ex)
        {
            failure = ex;
            if (old is null || PutBack(tab, old, caret))
                return Filled.OldKept;
            NeverSaved(tab);
            return Filled.OldLost;
        }
        finally
        {
            loading = false;
        }

        tab.FilePath = path;
        tab.Encoding = encoding;
        tab.Disk = path is null ? null : read ?? DiskStamp.Of(path);
        tab.Hash = path is null ? null : hash;
        tab.ChangedOnDisk = false;
        tab.FileGone = false;
        tab.EncodingChosen = false;
        tab.IsDirty = false;
        return Filled.Done;
    }

    // Whether the tab holds its old text again, put back when the failed fill changed it.
    private static bool PutBack(DocumentTab tab, string old, int caret)
    {
        if (Holds(tab, old))
            return true;
        try
        {
            tab.Editor.Text = old;
            tab.Editor.CaretOffset = Math.Min(caret, old.Length);
        }
        catch
        {
            // Whether it is back all the same is seen below.
        }
        return Holds(tab, old);
    }

    // Whether the editor holds the text, compared a piece at a time, so that no second copy of a big text is needed.
    private static bool Holds(DocumentTab tab, string text)
    {
        const int Piece = 1 << 16;
        try
        {
            var document = tab.Editor.Document;
            if (document.TextLength != text.Length)
                return false;
            for (int at = 0; at < text.Length; at += Piece)
            {
                int length = Math.Min(Piece, text.Length - at);
                if (!text.AsSpan(at, length).SequenceEqual(document.GetText(at, length)))
                    return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>A tab whose old text could not be put back: unsaved, and on a file marked changed on disk without a stamp
    /// or hash, which the session keeps too, so that a save asks first, also after the next start.</summary>
    internal static void NeverSaved(DocumentTab tab)
    {
        tab.IsDirty = true;
        tab.FileGone = false;
        if (tab.FilePath is null)
            return;
        tab.ChangedOnDisk = true;
        tab.Disk = null;
        tab.Hash = null;
    }

    // What the editor needs once a file is in the tab; a reload or a reopen keeps the view where it was.
    private static void AfterFill(DocumentTab tab, bool toStart = true)
    {
        tab.View.Lines.Chosen = null; // A choice made in the empty tab is not the file's.
        if (toStart)
            tab.Editor.ScrollToHome();
    }

    /// <summary>Puts a file in a tab: the lone blank tab when <paramref name="reuseBlank"/> allows it, else a new one from
    /// <paramref name="create"/>. Null when it could not be put in: a new tab goes again, a blank one stays blank and without a file.</summary>
    internal static DocumentTab? OpenInto(ObservableCollection<DocumentTab> docs, bool reuseBlank, string text, string path, Encoding encoding,
        DiskStamp? stamp, byte[] hash, Func<DocumentTab> create, ref bool loading, out Exception? failure)
    {
        bool reuse = reuseBlank && docs.Count == 1 && IsPristineEmpty(docs[0]);
        var target = reuse ? docs[0] : create();
        if (Fill(target, text, path, encoding, stamp, hash, ref loading, out failure) == Filled.Done)
            return target;
        if (!reuse)
            docs.Remove(target);
        return null;
    }

    private void NewFile()
    {
        CreateEmptyTab(select: true);
        Active?.Editor.Focus();
    }

    private void CycleTab(int direction)
    {
        if (_docs.Count < 2)
            return;
        int next = (Tabs.SelectedIndex + direction + _docs.Count) % _docs.Count;
        Tabs.SelectedIndex = next;
    }

    private void CloseTab(DocumentTab tab)
    {
        // Remember what the user was actually working on; ConfirmClose may briefly
        // select `tab` to show its save prompt.
        var previouslyActive = Active;

        if (!ConfirmClose(tab))
            return;
        // Its own session file, if it was left out of the session, goes once the window closes.
        _session.Answered([tab]);

        int index = _docs.IndexOf(tab);
        if (ReferenceEquals(_lastActive, tab))
            _lastActive = null;
        _docs.Remove(tab);

        if (_docs.Count == 0)
        {
            CreateEmptyTab(select: true);
        }
        else if (previouslyActive is not null && !ReferenceEquals(previouslyActive, tab) && _docs.Contains(previouslyActive))
        {
            // Closing a background tab must not move the user off their active document.
            Tabs.SelectedItem = previouslyActive;
        }
        else
        {
            Tabs.SelectedIndex = Math.Min(index, _docs.Count - 1);
        }
    }

    private void CloseTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DocumentTab tab })
            CloseTab(tab);
    }

    private void Tabs_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle)
            return;
        if (FindAncestor<TabItem>(e.OriginalSource as DependencyObject)?.DataContext is DocumentTab tab)
        {
            e.Handled = true;
            CloseTab(tab);
        }
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Active is null || ReferenceEquals(Active, _lastActive))
            return;
        _lastActive = Active;
        ScheduleSessionSave();

        RefreshStatus();
        UpdateTitle();
        SyncFormatMenus();

        var ed = Active.Editor;
        Dispatcher.BeginInvoke(new Action(() => ed.Focus()), DispatcherPriority.Input);
    }

    private static T? FindAncestor<T>(DependencyObject? start) where T : DependencyObject
    {
        for (var node = start; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is T match)
                return match;
        return null;
    }
}

/// <summary>How putting a text in a tab went: done, or not done with the tab's old text kept, or not done and its old text lost.</summary>
internal enum Filled
{
    Done,
    OldKept,
    OldLost,
}

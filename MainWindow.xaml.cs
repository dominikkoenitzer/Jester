using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

namespace Jester;

public partial class MainWindow : ThemedWindow
{
    private const string AppName = "Jester";
    private const double PointsToDip = 96.0 / 72.0;
    private const int MaxRecentFiles = 10;
    private const int MaxFindResults = 5000;
    // A Find in Files preview keeps this much of a long line, so a minified file does not lay out megabytes per row.
    private const int MaxPreviewLength = 500;
    private const int PreviewLead = 100;
    private static readonly TimeSpan SettingsSaveDelay = TimeSpan.FromMilliseconds(750);

    private readonly ObservableCollection<DocumentTab> _docs = new();
    private readonly AppSettings _settings;
    private readonly List<string> _recentFiles = new();

    private bool _isLoadingFile;
    private DocumentTab? _lastActive;
    private DispatcherTimer? _settingsTimer;
    // The state a minimized window comes back to.
    private WindowState _shownState = WindowState.Normal;

    // Global formatting, shared by every tab so the editor feels like one app.
    private FontFamily _fontFamily = new("Consolas");
    private double _baseFontSizePoints = 11;
    private double _zoom = 1.0;
    private bool _bold;
    private bool _italic;
    private bool _wordWrap;
    private bool _showLineNumbers = true;
    private bool _autoIndent = true;

    // Last-used search settings, shared between the find panel and F3.
    private string _searchText = "";
    private bool _matchCase;
    private bool _wrapAround = true;

    private FindInFilesWindow? _findInFilesWindow;

    public MainWindow()
    {
        InitializeComponent();
        _settings = AppSettings.Load();
        Tabs.ItemsSource = _docs;

        RegisterCommands();
        BindFindResults(FindResultsPanel, FindResultsList, CopyText);
        ApplySettingsToGlobals();
        RestoreWindowBounds();
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized)
                _shownState = WindowState;
        };
        RestoreSession();
        // Now holds the tabs of every session taken over, so those files can go.
        SaveSession();
        // What is changed after an answer at the end of the Windows session is kept and asked about like any text.
        _answers.Lapsed += _session.Unanswered;
        _docs.CollectionChanged += (_, _) => ScheduleSessionSave();
        // After whatever made the window active has finished, so never in the middle of a save or a close.
        Activated += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, CheckFilesOnDisk);
        Closed += (_, _) =>
        {
            _settingsTimer?.Stop();
            CloseSession();
        };

        FindBar.Owner = this;
        // Esc in the text closes the find panel too; in the Find in Files results it closes those.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape
                && EscapeClosesFindPanel(FindBar.IsVisible, FindResultsPanel.IsKeyboardFocusWithin, e.OriginalSource as DependencyObject))
            {
                e.Handled = true;
                CloseFindPanel();
            }
        };
        Loaded += (_, _) =>
        {
            Active?.Editor.Focus();
            KeepFindPanelBelowTheTabs();
            // Hooked once the window is up, so restoring its bounds is not a change.
            LocationChanged += (_, _) => ScheduleSettingsSave();
            SizeChanged += (_, _) => ScheduleSettingsSave();
            StateChanged += (_, _) => ScheduleSettingsSave();
        };
    }

    /// <summary>Whether Esc, pressed with the keyboard focus on <paramref name="focused"/>, closes the find panel.</summary>
    internal static bool EscapeClosesFindPanel(bool panelVisible, bool resultsHaveFocus, DependencyObject? focused)
        => panelVisible && !resultsHaveFocus && !IsInMenu(focused);

    // A menu with the keyboard keeps Esc; logical parents come first, since a submenu's visual tree stops at its popup.
    private static bool IsInMenu(DependencyObject? element)
    {
        for (var node = element; node is not null; node = LogicalTreeHelper.GetParent(node) ?? (node is Visual ? VisualTreeHelper.GetParent(node) : null))
        {
            if (node is MenuBase)
                return true;
        }
        return false;
    }

    private DocumentTab? Active => Tabs.SelectedItem as DocumentTab;
    private TextEditor? ActiveEditor => Active?.Editor;

    // ------------------------------------------------------------- Commands

    private void RegisterCommands()
    {
        void Bind(ICommand command, ExecutedRoutedEventHandler handler, CanExecuteRoutedEventHandler? canExecute = null)
            => CommandBindings.Add(new CommandBinding(command, handler, canExecute));

        Bind(ApplicationCommands.New, (_, e) => { e.Handled = true; NewFile(); });
        Bind(ApplicationCommands.Open, (_, e) => { e.Handled = true; OpenViaDialog(); });
        Bind(ApplicationCommands.Save, (_, e) => { e.Handled = true; if (Active is { } t) Save(t); });
        Bind(JesterCommands.SaveAs, (_, e) => { e.Handled = true; if (Active is { } t) SaveAs(t); });
        Bind(JesterCommands.SaveAll, (_, e) => { e.Handled = true; SaveAll(); });
        Bind(JesterCommands.CloseTab, (_, e) => { e.Handled = true; if (Active is { } t) CloseTab(t); });
        Bind(JesterCommands.Exit, (_, e) => { e.Handled = true; Close(); });

        Bind(JesterCommands.NextTab, (_, e) => { e.Handled = true; CycleTab(+1); });
        Bind(JesterCommands.PreviousTab, (_, e) => { e.Handled = true; CycleTab(-1); });

        Bind(ApplicationCommands.Find, (_, e) => { e.Handled = true; ShowFindReplace(replaceMode: false); });
        Bind(ApplicationCommands.Replace, (_, e) => { e.Handled = true; ShowFindReplace(replaceMode: true); });
        Bind(JesterCommands.FindNext, (_, e) => { e.Handled = true; FindNextFromMenu(searchDown: true); });
        Bind(JesterCommands.FindPrevious, (_, e) => { e.Handled = true; FindNextFromMenu(searchDown: false); });
        Bind(JesterCommands.FindInFiles, (_, e) => { e.Handled = true; ShowFindInFiles(); });
        Bind(JesterCommands.GoTo, (_, e) => { e.Handled = true; ShowGoTo(); });
        Bind(JesterCommands.InsertDateTime, (_, e) => { e.Handled = true; InsertDateTime(); });

        Bind(JesterCommands.ExportPdf, (_, e) => { e.Handled = true; ExportToPdf(); });
        Bind(JesterCommands.ChooseFont, (_, e) => { e.Handled = true; ChooseFont(); });
        Bind(JesterCommands.ZoomIn, (_, e) => { e.Handled = true; StepZoom(+0.1); });
        Bind(JesterCommands.ZoomOut, (_, e) => { e.Handled = true; StepZoom(-0.1); });
        Bind(JesterCommands.RestoreZoom, (_, e) => { e.Handled = true; ApplyZoom(1.0); });

        // Editing commands are routed to the active tab's editor, so they work both
        // from the menu (which steals focus) and via keyboard while editing.
        Bind(ApplicationCommands.Undo, (_, e) => { e.Handled = true; ActiveEditor?.Undo(); },
            (_, e) => e.CanExecute = ActiveEditor?.CanUndo == true);
        Bind(ApplicationCommands.Redo, (_, e) => { e.Handled = true; ActiveEditor?.Redo(); },
            (_, e) => e.CanExecute = ActiveEditor?.CanRedo == true);
        Bind(ApplicationCommands.Cut, (_, e) => { e.Handled = true; ActiveEditor?.Cut(); },
            (_, e) => e.CanExecute = ActiveEditor?.SelectionLength > 0);
        Bind(ApplicationCommands.Copy, (_, e) => { e.Handled = true; ActiveEditor?.Copy(); },
            (_, e) => e.CanExecute = ActiveEditor?.SelectionLength > 0);
        Bind(ApplicationCommands.Paste, (_, e) => { e.Handled = true; ActiveEditor?.Paste(); },
            (_, e) => e.CanExecute = ActiveEditor is not null && ClipboardAccess.HasText);
        Bind(ApplicationCommands.Delete, (_, e) => { e.Handled = true; DeleteSelectionOrChar(); },
            (_, e) => e.CanExecute = Active is { } tab &&
                (tab.Editor.SelectionLength > 0 || tab.Editor.CaretOffset < tab.View.Lines.Length));
        Bind(ApplicationCommands.SelectAll, (_, e) => { e.Handled = true; ActiveEditor?.SelectAll(); },
            (_, e) => e.CanExecute = Active?.View.Lines.Length > 0);
    }

    internal void ShowNotice(string message) => Active?.View.ShowNotice(message);

    private void DeleteSelectionOrChar()
    {
        if (ActiveEditor is not { } ed)
            return;

        if (ed.SelectionLength > 0)
            ed.SelectedText = "";
        else
            DeleteNextChar(ed.Document, ed.CaretOffset);
    }

    /// <summary>Removes the character after <paramref name="caret"/>, if there is one.</summary>
    internal static void DeleteNextChar(TextDocument document, int caret)
    {
        if (caret < 0 || caret >= document.TextLength)
            return;
        string next = document.GetText(caret, Math.Min(2, document.TextLength - caret));
        document.Remove(caret, DeleteLengthAt(next, 0));
    }

    // A CRLF pair and a surrogate pair are each one character to the reader, and
    // removing half of either leaves a stray newline or an unpaired code unit.
    private static int DeleteLengthAt(string text, int index)
    {
        if (index + 1 >= text.Length)
            return 1;

        if (text[index] == '\r' && text[index + 1] == '\n')
            return 2;

        return char.IsHighSurrogate(text[index]) && char.IsLowSurrogate(text[index + 1]) ? 2 : 1;
    }

    // ----------------------------------------------------- Settings / session

    private void ApplySettingsToGlobals()
    {
        _fontFamily = InstalledFont(_settings.FontFamily);

        _baseFontSizePoints = Math.Clamp(_settings.FontSize, 1, 512);
        _bold = _settings.Bold;
        _italic = _settings.Italic;
        _zoom = Math.Clamp(_settings.Zoom, 0.2, 5.0);
        _wordWrap = _settings.WordWrap;
        _showLineNumbers = _settings.ShowLineNumbers;
        _autoIndent = _settings.AutoIndent;

        WordWrapMenuItem.IsChecked = _wordWrap;
        AutoIndentMenuItem.IsChecked = _autoIndent;
        LineNumbersMenuItem.IsChecked = _showLineNumbers;
        StatusBarMenuItem.IsChecked = _settings.StatusBarVisible;
        StatusBarControl.Visibility = _settings.StatusBarVisible ? Visibility.Visible : Visibility.Collapsed;
        ZoomInfo.Text = $"{Math.Round(_zoom * 100)}%";

        _recentFiles.Clear();
        _recentFiles.AddRange(_settings.RecentFiles);
        RebuildRecentMenu();
    }

    /// <summary>The named font, or Consolas when this PC does not have it: Windows 10 has
    /// no Cascadia Mono, and WPF would otherwise draw the text in a proportional font.</summary>
    internal static FontFamily InstalledFont(string name)
    {
        bool installed = Fonts.SystemFontFamilies.Any(f => string.Equals(f.Source, name, StringComparison.OrdinalIgnoreCase));
        try { return new FontFamily(installed ? name : "Consolas"); }
        catch { return new FontFamily("Consolas"); }
    }

    private void RestoreWindowBounds()
    {
        Width = Math.Max(MinWidth, _settings.WindowWidth);
        Height = Math.Max(MinHeight, _settings.WindowHeight);

        if (_settings.WindowLeft is double left && _settings.WindowTop is double top && IsOnScreen(left, top))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }

        if (_settings.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
            _shownState = WindowState.Maximized;
        }
    }

    private static bool IsOnScreen(double left, double top) => WindowPlace.IsOnScreen(left, top, Screens());

    // Each screen in the units of SystemParameters, or the rectangle around all of them when they cannot be listed.
    private static List<WindowPlace.Screen> Screens()
    {
        double left = SystemParameters.VirtualScreenLeft, top = SystemParameters.VirtualScreenTop;
        double width = SystemParameters.VirtualScreenWidth, height = SystemParameters.VirtualScreenHeight;
        var screens = new List<WindowPlace.Screen>();
        try
        {
            int pixelLeft = GetSystemMetrics(SM_XVIRTUALSCREEN), pixelTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int pixelWidth = GetSystemMetrics(SM_CXVIRTUALSCREEN), pixelHeight = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (pixelWidth > 0 && pixelHeight > 0)
            {
                double scaleX = width / pixelWidth, scaleY = height / pixelHeight;
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr dc, ref MonitorRect r, IntPtr data) =>
                {
                    screens.Add(new WindowPlace.Screen(left + (r.Left - pixelLeft) * scaleX, top + (r.Top - pixelTop) * scaleY,
                        left + (r.Right - pixelLeft) * scaleX, top + (r.Bottom - pixelTop) * scaleY));
                    return true;
                }, IntPtr.Zero);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            screens.Clear();
        }
        return screens.Count > 0 ? screens : [new WindowPlace.Screen(left, top, left + width, top + height)];
    }

    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorRect { public int Left; public int Top; public int Right; public int Bottom; }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, ref MonitorRect rect, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private void RestoreSession()
    {
        var commandLineFiles = CommandLineFiles(Environment.GetCommandLineArgs());

        // The stored session has every tab, unsaved ones included. Until one was ever
        // written, the saved files listed in settings.json are the session.
        var claimed = _session.HadSessions ? _session.ClaimOrphans() : [];
        int active = OpensSavedFiles(_session.HadSessions, claimed.Count, _session.Unread.Count, _session.Running) ? RestoreSavedFiles() : RestoreStoredTabs(claimed);

        var openFiles = _docs.Where(d => d.FilePath is not null).Select(d => d.FilePath!).ToList();
        foreach (string path in StartupFiles(openFiles, commandLineFiles).Skip(openFiles.Count))
            if (TabsOnFile(_docs, path).Count == 0)
                OpenStartupFile(path, fromSession: false);
        // The questions of the start come once the window is up, one after the other.
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, StartupQuestions);

        if (_docs.Count == 0)
            CreateEmptyTab(select: false);

        // A command-line file is what the user just asked for, so it gets the focus. Look
        // it up by path: it may have been in the session already, or failed to open.
        string? requestedPath = RequestedFile(commandLineFiles, _askAtStart.Select(file => file.Path).ToList());
        var requested = requestedPath is null ? null : TabsOnFile(_docs, requestedPath).FirstOrDefault();

        Tabs.SelectedIndex = requested is not null ? _docs.IndexOf(requested) : active;
    }

    /// <summary>The questions and the one box of the start, in turn: edits whose file changed on disk, the files that do not look
    /// like text, then what could not be opened, so that no box comes on top of another.</summary>
    private void StartupQuestions()
    {
        try
        {
            if (_changedAtStart is { } changed)
                MessageBox.Show(this, changed, AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            // A file that does not look like text gets the question a file opened later gets.
            if (_askAtStart.Count > 0)
                AskAboutStartupFiles();
            if (StartupMessage(_startFailures, _unreachedNamed, _session.Unread, _carried) is { } failed)
                MessageBox.Show(this, failed, AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            // Files changed on disk meanwhile are asked about only now, so that no question comes on top of these.
            _startAsked = true;
        }
        CheckFilesOnDisk();
    }

    private bool _startAsked;

    /// <summary>Opens the saved files of the last session; returns the tab to select.</summary>
    private int RestoreSavedFiles()
    {
        foreach (string path in StartupFiles(_settings.OpenFiles, Array.Empty<string>()))
            if (OpenStartupFile(path) is null)
                CarryIfUnreached(new SessionTab { Path = path });
        return RestoredActiveTab(_docs.Select(d => d.FilePath).ToList(), _settings.OpenFiles, _settings.ActiveTab);
    }

    /// <summary>Opens a file in a new tab, or skips it if it has gone or cannot be read, which the start then names. Without
    /// a <paramref name="stored"/> tab, its encoding is detected. A file named on the command line that does not look
    /// like text waits for the question until the window is up.</summary>
    private DocumentTab? OpenStartupFile(string path, SessionTab? stored = null, bool fromSession = true)
    {
        if (!File.Exists(path))
        {
            _startFailures.Add((path, FileIdentity.IsMissing(path) ? new FileNotFoundException(null, path) : new IOException()));
            return null;
        }
        try
        {
            var stamp = DiskStamp.Of(path);
            byte[] hash;
            var (text, encoding) = stored is null ? ReadFile(path, out hash) : ReadStored(path, stored, out hash);
            if (AskAtStart(text, fromSession))
            {
                // The same file named twice, say also by its short name, is asked about once.
                if (!Waiting(_askAtStart.Select(file => file.Path), path))
                    _askAtStart.Add((Path.GetFullPath(path), text, encoding, stamp, hash));
                return null;
            }
            // A tab whose text cannot be put in goes again.
            var tab = OpenInto(_docs, reuseBlank: false, text, Path.GetFullPath(path), encoding, stamp, hash, () => CreateEmptyTab(select: false),
                ref _isLoadingFile, out var failure);
            if (tab is null)
                _startFailures.Add((path, failure!));
            return tab;
        }
        catch (Exception ex)
        {
            // Files that vanished or became unreadable since last session are skipped, and named.
            _startFailures.Add((path, ex));
            return null;
        }
    }

    // Files named on the command line that do not look like text, read and waiting for the question.
    private readonly List<(string Path, string Text, Encoding Encoding, DiskStamp? Stamp, byte[] Hash)> _askAtStart = new();

    /// <summary>Whether a file opened at the start waits for the question <see cref="OpenFile"/> asks: it does
    /// not look like text. The files of the last session are not asked about again.</summary>
    internal static bool AskAtStart(string text, bool fromSession) => !fromSession && LooksBinary(text);

    /// <summary>Whether the file at the path is one of those waiting for the question, under any of its names.</summary>
    internal static bool Waiting(IEnumerable<string> waiting, string path) =>
        waiting.Any(file => FileIdentity.Of([file, path]) is var ids && FileIdentity.Same(file, ids[0], path, ids[1]));

    /// <summary>The files named on the command line: every argument after the program, as Jester has no flags; a name
    /// may start with a dash, and a path with a slash is one from the root of the current drive.</summary>
    internal static List<string> CommandLineFiles(IReadOnlyList<string> args) => args.Skip(1).ToList();

    /// <summary>The command-line file that gets the focus: the last one, or before it the last one not still
    /// waiting for its question, so that a no leaves the tab that was active. Null for an invalid path.</summary>
    internal static string? RequestedFile(IReadOnlyList<string> commandLine, IReadOnlyList<string> waiting)
    {
        for (int i = commandLine.Count - 1; i >= 0; i--)
        {
            string full;
            try { full = Path.GetFullPath(commandLine[i]); }
            catch { return null; } // an invalid path was skipped above as well
            if (!Waiting(waiting, full))
                return full;
        }
        return null;
    }

    /// <summary>Asks about each file named on the command line that does not look like text, and only then
    /// opens its tab. With a no, the tab that was active stays active.</summary>
    private void AskAboutStartupFiles()
    {
        foreach (var file in _askAtStart)
        {
            if (TabsOnFile(_docs, file.Path).Count > 0
                || MessageBox.Show(this, $"{DisplayName(file.Path)} does not look like a text file.\n\nOpen it anyway?",
                    AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                continue;
            var target = OpenInto(_docs, reuseBlank: true, file.Text, file.Path, file.Encoding, file.Stamp, file.Hash,
                () => CreateEmptyTab(select: false), ref _isLoadingFile, out var failure);
            // One that cannot be put in a tab is said, and the files after it are still asked about.
            if (target is null)
            {
                MessageBox.Show(this, OpenFailure(file.Path, failure!), AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
                continue;
            }
            AfterFill(target);
            Tabs.SelectedItem = target;
        }
        _askAtStart.Clear();
    }

    /// <summary>Reads a saved file of the last session: in the encoding it was kept in while it is unchanged, else as detected.</summary>
    internal static (string Text, Encoding Encoding) ReadStored(string path, SessionTab stored, out byte[] hash) =>
        SessionState.KeptEncoding(stored, DiskStamp.Of(path)) is { } kept ? ReadKept(path, kept, stored.Hash, out hash) : ReadFile(path, out hash);

    /// <summary>Reads a file of the last session in the encoding it kept. One the file does not fit gives
    /// way to the detected one, which keeps every byte, and so does one whose content is not that of the
    /// <paramref name="expected"/> hash; an older session has none.</summary>
    internal static (string Text, Encoding Encoding) ReadKept(string path, Encoding kept, byte[]? expected, out byte[] hash)
    {
        try
        {
            var read = ReadFile(path, kept, out hash);
            if (expected is null || hash.AsSpan().SequenceEqual(expected))
                return read;
        }
        catch (DecoderFallbackException) { /* detected afresh */ }
        return ReadFile(path, out hash);
    }

    /// <summary>The tab to select for the saved active tab, an index into the session's
    /// files. Found by path, since a file that has gone missing shifts every tab after it.</summary>
    internal static int RestoredActiveTab(IReadOnlyList<string?> tabPaths, IReadOnlyList<string> sessionFiles, int activeTab)
    {
        if (activeTab >= 0 && activeTab < sessionFiles.Count)
        {
            for (int i = 0; i < tabPaths.Count; i++)
                if (string.Equals(tabPaths[i], sessionFiles[activeTab], StringComparison.OrdinalIgnoreCase))
                    return i;
        }
        return Math.Clamp(activeTab, 0, Math.Max(0, tabPaths.Count - 1));
    }

    /// <summary>The active tab as saved: a position among the tabs that have a file, since
    /// only those are saved. An Untitled tab counts as the next file along it.</summary>
    internal static int SessionActiveTab(IReadOnlyList<string?> tabPaths, int selectedIndex) =>
        tabPaths.Take(Math.Max(0, selectedIndex)).Count(p => p is not null);

    /// <summary>Whether the window is saved as maximized. A minimized window is saved in
    /// the state it comes back to, <paramref name="shownState"/>.</summary>
    internal static bool SavedMaximized(WindowState state, WindowState shownState) =>
        (state == WindowState.Minimized ? shownState : state) == WindowState.Maximized;

    /// <summary>The files to open at startup: the previous session, then any command-line
    /// files that are not already part of it. Opening only the command-line files would
    /// drop the session tabs, and closing would then save that smaller list over it.</summary>
    internal static List<string> StartupFiles(IReadOnlyList<string> session, IReadOnlyList<string> commandLine)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in session.Concat(commandLine))
        {
            string full;
            try { full = Path.GetFullPath(path); }
            catch { continue; }
            if (seen.Add(full))
                files.Add(full);
        }
        return files;
    }

    /// <summary>Writes the settings a moment after the last change, so a crash keeps them
    /// and a burst of changes, like dragging the window, is one write.</summary>
    private void ScheduleSettingsSave()
    {
        if (_settingsTimer is null)
        {
            _settingsTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = SettingsSaveDelay };
            _settingsTimer.Tick += (_, _) => SaveSettings();
        }
        _settingsTimer.Stop();
        _settingsTimer.Start();
    }

    private void SaveSettings()
    {
        _settingsTimer?.Stop();
        if (WindowState == WindowState.Normal)
        {
            _settings.WindowLeft = Left;
            _settings.WindowTop = Top;
            _settings.WindowWidth = Width;
            _settings.WindowHeight = Height;
        }
        else if (!RestoreBounds.IsEmpty)
        {
            _settings.WindowLeft = RestoreBounds.Left;
            _settings.WindowTop = RestoreBounds.Top;
            _settings.WindowWidth = RestoreBounds.Width;
            _settings.WindowHeight = RestoreBounds.Height;
        }
        _settings.WindowMaximized = SavedMaximized(WindowState, _shownState);

        _settings.FontFamily = _fontFamily.Source;
        _settings.FontSize = _baseFontSizePoints;
        _settings.Bold = _bold;
        _settings.Italic = _italic;
        _settings.Zoom = _zoom;
        _settings.WordWrap = _wordWrap;
        _settings.ShowLineNumbers = _showLineNumbers;
        _settings.AutoIndent = _autoIndent;
        _settings.StatusBarVisible = StatusBarMenuItem.IsChecked;

        _settings.RecentFiles = new List<string>(_recentFiles);
        _settings.OpenFiles = _docs.Where(d => d.FilePath is not null).Select(d => d.FilePath!).ToList();
        _settings.ActiveTab = SessionActiveTab(_docs.Select(d => d.FilePath).ToList(), Tabs.SelectedIndex);

        _settings.Save();
    }

    // ------------------------------------------------------------------ Window

    /// <summary>Invoked during OS session end: returns false when the user cancels
    /// (or a save fails), signalling that the shutdown should be blocked. Once the
    /// session is written every unsaved tab it holds is kept, so only those left out are asked about.</summary>
    public bool PromptToSaveBeforeShutdown()
    {
        RecheckBeforeSessionEnds(_docs);
        return ConfirmNotKept(SaveSession());
    }

    /// <summary>Asks about each tab the session does not keep. Only once every one is answered do their own session files count as
    /// answered for, and once a question was asked the session is written once more.</summary>
    private bool ConfirmNotKept(SessionWrite write)
    {
        bool closing = ConfirmNotKept(_session, _docs.ToList(), Tabs.SelectedIndex, [.. _carried, .. _unreached], write, AskClose, _answers, out var again);
        if (again is { } written)
            TakeWrite(written.Sequence, written.Write);
        return closing;
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        // Unsaved and Untitled tabs come back next start with their text, as in any modern
        // editor, so closing does not ask about them. Only when the session cannot be
        // written would closing lose them, and then the user decides as before.
        RecheckBeforeSessionEnds(_docs);
        if (!ConfirmNotKept(SaveSession()))
        {
            e.Cancel = true;
            return;
        }

        SaveSettings();
        _findInFilesWindow?.Close();
    }
}

/// <summary>Where a window may come back, without a window.</summary>
internal static class WindowPlace
{
    internal readonly record struct Screen(double Left, double Top, double Right, double Bottom);

    /// <summary>Whether a window whose upper left corner is here can be seen and taken by its title bar: the square from 50
    /// to 100 past the corner lies on the screens together. The rectangle around screens of different size has corners none shows.</summary>
    internal static bool IsOnScreen(double left, double top, IReadOnlyCollection<Screen> screens)
    {
        double x1 = left + 50, y1 = top + 50, x2 = left + 100, y2 = top + 100;
        // Screens do not overlap, so the parts of the square each one shows add up to the whole when it is shown.
        double shown = screens.Sum(s => Math.Max(0, Math.Min(x2, s.Right) - Math.Max(x1, s.Left))
            * Math.Max(0, Math.Min(y2, s.Bottom) - Math.Max(y1, s.Top)));
        return shown >= 50 * 50 - 1e-6;
    }
}

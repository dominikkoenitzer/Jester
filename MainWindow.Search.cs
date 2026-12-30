using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;

namespace Jester;

/// <summary>Find, replace, find-in-files and go-to-line.</summary>
public partial class MainWindow
{
    // --------------------------------------------------------------- Find APIs
    // Called by the find panel; also reused by the F3 / Shift+F3 menu commands.

    public bool FindNext(string search, bool matchCase, bool wrapAround, bool searchDown)
    {
        _searchText = search;
        _matchCase = matchCase;
        _wrapAround = wrapAround;
        return DoFind(searchDown);
    }

    public bool ReplaceNext(string search, string replace, bool matchCase, bool wrapAround, bool searchDown)
    {
        _searchText = search;
        _matchCase = matchCase;
        _wrapAround = wrapAround;

        if (ActiveEditor is not { } ed)
            return false;

        int index = ReplaceNextIn(ed, search, replace, matchCase, wrapAround, searchDown);
        if (index < 0)
            return false;

        ScrollSelectionIntoView(index);
        return true;
    }

    /// <summary>Replaces the selection only when it is the search text, then selects the next match; returns where that starts, or -1.</summary>
    internal static int ReplaceNextIn(TextEditor ed, string search, string replace, bool matchCase, bool wrapAround, bool searchDown)
    {
        if (ed.SelectionLength > 0 && TextSearch.IsMatch(ed.SelectedText, search, matchCase))
        {
            int start = ed.SelectionStart;
            ed.SelectedText = replace;
            ed.Select(start, replace.Length);
        }

        return string.IsNullOrEmpty(search) ? -1 : SelectNext(ed, search, matchCase, wrapAround, searchDown);
    }

    public int ReplaceAll(string search, string replace, bool matchCase) =>
        string.IsNullOrEmpty(search) || ActiveEditor is not { } ed ? 0 : ReplaceAllIn(ed, search, replace, matchCase);

    /// <summary>Replaces every match in the editor's text; returns how many there were.</summary>
    internal static int ReplaceAllIn(TextEditor ed, string search, string replace, bool matchCase)
    {
        int count = ReplaceAllIn(ed.Document, search, replace, matchCase, ed.CaretOffset, out int caret);
        if (count > 0)
            ed.Select(caret, 0);
        return count;
    }

    /// <summary>Replaces every match in the document; <paramref name="newCaret"/> is where the caret's place in the text went.</summary>
    internal static int ReplaceAllIn(TextDocument document, string search, string replace, bool matchCase, int caret, out int newCaret)
    {
        var starts = new List<int>();
        var (replaced, count) = TextSearch.ReplaceAll(document.Text, search, replace, matchCase, starts);
        newCaret = caret;
        if (count == 0)
            return 0;

        // One edit that Undo takes back (setting Text would clear the history), mapped match by match so the caret keeps its place.
        var map = new OffsetChangeMap();
        for (int i = 0; i < starts.Count; i++)
            map.Add(new OffsetChangeMapEntry(starts[i] + i * (replace.Length - search.Length), search.Length, replace.Length));
        document.Replace(0, document.TextLength, replaced, map);
        newCaret = map.GetNewOffset(caret, AnchorMovementType.Default);
        return count;
    }

    private bool DoFind(bool searchDown)
    {
        if (string.IsNullOrEmpty(_searchText) || ActiveEditor is not { } ed)
            return false;

        int index = SelectNext(ed, _searchText, _matchCase, _wrapAround, searchDown);
        if (index < 0)
            return false;

        ScrollSelectionIntoView(index);
        return true;
    }

    /// <summary>Selects the next match from the selection; returns where it starts, or -1 when there is none.</summary>
    internal static int SelectNext(TextEditor ed, string search, bool matchCase, bool wrapAround, bool searchDown)
    {
        string text = ed.Text;

        // Searching down resumes after the current selection so repeated F3
        // advances; searching up starts just before it, for the same reason.
        int from = searchDown ? ed.SelectionStart + ed.SelectionLength : ed.SelectionStart - 1;
        int index = TextSearch.FindNext(text, search, from, searchDown, matchCase, wrapAround);

        if (index >= 0)
            ed.Select(index, search.Length);
        return index;
    }

    private void ScrollSelectionIntoView(int charIndex) => Active?.View.ScrollIntoView(charIndex);

    private void FindNextFromMenu(bool searchDown)
    {
        var panel = FindBar.IsVisible ? (FindBar.SearchText, FindBar.MatchCase, FindBar.WrapAround) : ((string, bool, bool)?)null;
        (_searchText, _matchCase, _wrapAround) = RepeatSearch(panel, (_searchText, _matchCase, _wrapAround));

        if (string.IsNullOrEmpty(_searchText))
        {
            ShowFindReplace(replaceMode: false);
            return;
        }

        bool found = DoFind(searchDown);
        if (!ReportInFindPanel(FindBar, found) && !found)
            MessageBox.Show(this, $"Cannot find \"{_searchText}\".",
                AppName, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>What F3 looks for: the text and options in the open panel, else the last search.</summary>
    internal static (string Text, bool MatchCase, bool WrapAround) RepeatSearch(
        (string Text, bool MatchCase, bool WrapAround)? panel, (string Text, bool MatchCase, bool WrapAround) last) =>
        panel is { Text.Length: > 0 } open ? open : last;

    /// <summary>With the panel open the note goes there, as it does for its own buttons; false when it is closed.</summary>
    internal static bool ReportInFindPanel(FindPanel bar, bool found)
    {
        if (bar.Visibility != Visibility.Visible)
            return false;
        bar.ShowStatus(found ? "" : "No results");
        return true;
    }

    private void ShowFindReplace(bool replaceMode)
    {
        if (ActiveEditor is not { } ed)
            return;

        PrepareFindPanel(FindBar, ed, replaceMode, _searchText, _matchCase, _wrapAround);
        FindBar.Visibility = Visibility.Visible;
        // The panel is laid out on the next pass; its box takes the focus once it is there.
        Dispatcher.BeginInvoke(FindBar.FocusSearchBox, DispatcherPriority.Input);
    }

    /// <summary>Fills the find panel for Ctrl+F and Ctrl+H; a panel already open keeps the options ticked there.</summary>
    internal static void PrepareFindPanel(
        FindPanel bar, TextEditor ed, bool replaceMode, string lastSearch, bool matchCase, bool wrapAround)
    {
        string selected = ed.SelectedText;
        if (ed.SelectionLength > 0 && !selected.Contains('\n') && !selected.Contains('\r'))
            bar.SearchText = selected;
        else if (lastSearch.Length > 0 && bar.SearchText.Length == 0)
            bar.SearchText = lastSearch;

        bar.ShowReplace(replaceMode);
        if (bar.Visibility != Visibility.Visible)
        {
            bar.MatchCase = matchCase;
            bar.WrapAround = wrapAround;
        }
        bar.ShowStatus("");
    }

    /// <summary>Hides the find panel and puts the focus back in the text.</summary>
    public void CloseFindPanel()
    {
        FindBar.Visibility = Visibility.Collapsed;
        Active?.Editor.Focus();
    }

    // The panel sits just under the tab strip, which grows a row when the tabs wrap.
    private void KeepFindPanelBelowTheTabs()
    {
        if (Tabs.Template.FindName("HeaderStrip", Tabs) is not FrameworkElement strip)
            return;
        void Place() => FindBar.Margin = new Thickness(0, strip.ActualHeight + 8, 24, 0);
        strip.SizeChanged += (_, _) => Place();
        Place();
    }

    // ----------------------------------------------------------- Find in Files

    private void ShowFindInFiles()
    {
        string? folder = Active?.FilePath is { } path ? Path.GetDirectoryName(path) : null;
        string? seed = ActiveEditor is { SelectionLength: > 0 } ed ? FindInFilesSeed(ed.SelectedText) : null;

        if (_findInFilesWindow is null || !_findInFilesWindow.IsLoaded)
        {
            _findInFilesWindow = new FindInFilesWindow(this, folder, seed) { Owner = this };
            _findInFilesWindow.Closed += (_, _) => _findInFilesWindow = null;
        }

        _findInFilesWindow.Show();
        _findInFilesWindow.Activate();
    }

    /// <summary>The selection Find in Files starts with, or null when it is empty or holds a line break, CR alone included, which no line found can hold.</summary>
    internal static string? FindInFilesSeed(string selected) =>
        selected.Length > 0 && selected.IndexOfAny(['\r', '\n']) < 0 ? selected : null;

    // Counts the searches started, so a slower earlier one does not show over a later one.
    private int _findInFilesRun;

    // Counts the clicks into a text or a box and the edits in a box, which the caret and the text of the tab do not show.
    private int _textInput;

    /// <summary>Where the user works: the element with the focus, the caret, selection and text of the open tab, and the input in a text or a box.</summary>
    internal readonly record struct WorkPlace(IInputElement? Focus, int Caret, int Selected, ITextSourceVersion? Version, int TextInput);

    internal static WorkPlace WorkPlaceOf(IInputElement? focus, TextEditor? ed, int textInput) =>
        new(focus, ed?.CaretOffset ?? -1, ed?.SelectionLength ?? 0, ed?.Document?.Version, textInput);

    private WorkPlace CurrentWorkPlace() => WorkPlaceOf(FocusManager.GetFocusedElement(this), ActiveEditor, _textInput);

    /// <summary>Calls <paramref name="count"/> for a mouse button pressed in a text or a box of <paramref name="window"/> and for each edit in a box.</summary>
    internal static void CountTextInput(UIElement window, Action count)
    {
        window.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (IsInText(e.OriginalSource as DependencyObject))
                count();
        }), handledEventsToo: true);
        window.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => count()), handledEventsToo: true);
    }

    /// <summary>Whether a mouse button pressed on <paramref name="element"/> goes into the text of a tab or into a box.</summary>
    internal static bool IsInText(DependencyObject? element)
    {
        for (var node = element; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is TextArea or TextBoxBase)
                return true;
        }
        return false;
    }

    /// <summary>Runs a folder-wide search off the UI thread and shows the results panel.</summary>
    public async void FindInFiles(string search, string folder, string filter, bool matchCase, bool recursive)
    {
        if (string.IsNullOrEmpty(search) || !Directory.Exists(folder))
            return;

        string[] patterns = filter.Split(new[] { ';', ',' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (patterns.Length == 0)
            patterns = new[] { "*" };

        int run = ++_findInFilesRun;
        var startedAt = CurrentWorkPlace();
        FindResultsHeader.Text = $"Searching \"{search}\"…";
        FindResultsList.ItemsSource = null;
        FindResultsPanel.Visibility = Visibility.Visible;

        try
        {
            List<FindResult> results = await Task.Run(
                () => SearchFolder(folder, search, patterns, matchCase, recursive));
            if (run != _findInFilesRun)
                return;

            FindResultsList.ItemsSource = new ObservableCollection<FindResult>(results);
            int files = results.Select(r => r.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            FindResultsHeader.Text = results.Count == 0
                ? $"No matches for \"{search}\""
                : $"{results.Count:N0} match(es) in {files:N0} file(s) for \"{search}\""
                  + (results.Count >= MaxFindResults ? " (showing first " + MaxFindResults.ToString("N0") + ")" : "");
        }
        catch (Exception)
        {
            // async void: an escaping exception would take the whole app down, so the
            // search must always end gracefully even if the folder misbehaves.
            if (run != _findInFilesRun)
                return;
            FindResultsHeader.Text = "The search could not be completed.";
        }

        // A user who typed, clicked into a text, moved the caret or went to another box keeps the keyboard there, unless it is nowhere or in the results.
        FocusFindResults(takeKeyboard: CurrentWorkPlace() == startedAt || Keyboard.FocusedElement is null || Keyboard.FocusedElement == this
            || FindResultsPanel.IsKeyboardFocusWithin);
    }

    // The editor keeps Tab for indenting, so the list takes focus itself, or the keyboard could never reach it.
    private void FocusFindResults(bool takeKeyboard)
    {
        if (!IsActive || FindResultsPanel.Visibility != Visibility.Visible)
            return;

        if (FindResultsList.Items.Count == 0)
        {
            if (takeKeyboard)
                FindResultsList.Focus();
            return;
        }

        FindResultsList.SelectedIndex = 0;
        FindResultsList.ScrollIntoView(FindResultsList.SelectedItem);
        if (!takeKeyboard)
            return;
        // The first item exists after the next layout pass; focus on it lets the arrows move from there.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (FindResultsList.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem item)
                item.Focus();
            else
                FindResultsList.Focus();
        });
    }

    internal static List<FindResult> SearchFolder(
        string folder, string search, string[] patterns, bool matchCase, bool recursive)
    {
        var results = new List<FindResult>();
        // A result's path has to equal the full path OpenFile gives its tab, or opening it cannot select the match.
        folder = Path.GetFullPath(folder);
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            // As in Windows, *.* matches a name with no extension too; the Simple default needs the dot.
            MatchType = MatchType.Win32,
        };

        // Materialise the file list up front so a lazy-enumeration error on a protected
        // subfolder is caught here rather than thrown mid-loop.
        var files = new List<string>();
        List<string> folders = recursive ? FoldersBelow(folder, options) : [folder];
        foreach (string pattern in patterns)
        {
            foreach (string dir in folders)
            {
                try { files.AddRange(Directory.EnumerateFiles(dir, pattern, options)); }
                catch { /* skip a pattern that cannot be expanded */ }
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            if (results.Count >= MaxFindResults)
                return results;
            if (!seen.Add(file))
                continue;

            try
            {
                if (new FileInfo(file).Length > 4 * 1024 * 1024)
                    continue;

                // Decoded as the editor reads it, so an ANSI file is not searched as broken UTF-8.
                string text = ReadFile(file).Text;
                if (LooksBinary(text))
                    continue;
                var lines = new List<string>();
                using (var reader = new StringReader(text))
                    for (string? line; (line = reader.ReadLine()) is not null;)
                        lines.Add(line);

                for (int i = 0; i < lines.Count; i++)
                {
                    int col = lines[i].IndexOf(search, comparison);
                    if (col < 0)
                        continue;

                    results.Add(new FindResult
                    {
                        FilePath = file,
                        Line = i + 1,
                        Column = col + 1,
                        Length = search.Length,
                        Text = lines[i].Substring(col, search.Length),
                        Location = $"{Path.GetFileName(file)}:{i + 1}",
                        Preview = PreviewOf(lines[i], col),
                    });

                    if (results.Count >= MaxFindResults)
                        return results;
                }
            }
            catch
            {
                // Unreadable/locked/binary file: skip it and keep searching.
            }
        }

        return results;
    }

    /// <summary>The folder and those below it, level by level as .NET walks them, each real folder once, so a folder
    /// link that leads back up does not make the walk go round and round.</summary>
    private static List<string> FoldersBelow(string folder, EnumerationOptions options)
    {
        var folders = new List<string> { folder };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string Dir, string Real)>();
        try { queue.Enqueue((folder, FileIdentity.RealFolder(folder))); }
        catch { return folders; }
        seen.Add(queue.Peek().Real);
        while (queue.TryDequeue(out var next))
        {
            List<DirectoryInfo> subs;
            try { subs = new DirectoryInfo(next.Dir).EnumerateDirectories("*", options).ToList(); }
            catch { continue; }
            foreach (var sub in subs)
            {
                string real;
                // A folder that is no link is where its parent really is; only a link is looked up.
                try { real = Directory.ResolveLinkTarget(sub.FullName, returnFinalTarget: true)?.FullName ?? Path.Combine(next.Real, sub.Name); }
                catch { continue; }
                if (!seen.Add(real))
                    continue;
                folders.Add(sub.FullName);
                queue.Enqueue((sub.FullName, real));
            }
        }
        return folders;
    }

    /// <summary>The trimmed line, or for a long one the part from a little before the match, with "…" where it was cut.</summary>
    private static string PreviewOf(string line, int col)
    {
        string text = line.Trim();
        if (text.Length <= MaxPreviewLength)
            return text;

        int at = Math.Clamp(col - (line.Length - line.TrimStart().Length), 0, text.Length);
        int end = Math.Min(text.Length, Math.Max(0, at - PreviewLead) + MaxPreviewLength);
        int start = end - MaxPreviewLength;
        // A cut between the two halves of a surrogate pair would show as a broken character.
        if (start > 0 && char.IsLowSurrogate(text[start]))
            start++;
        if (end < text.Length && char.IsLowSurrogate(text[end]))
            end--;
        return (start > 0 ? "…" : "") + text[start..end] + (end < text.Length ? "…" : "");
    }

    private void FindResults_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindResultsList.SelectedItem is FindResult result)
            OpenSearchResult(result);
    }

    private void FindResults_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && FindResultsList.SelectedItem is FindResult result)
        {
            e.Handled = true;
            OpenSearchResult(result);
        }
    }

    private void OpenSearchResult(FindResult result)
    {
        OpenFile(result.FilePath);

        // OpenFile reports a failure and returns, leaving an unrelated document
        // active; moving the caret there would scroll the user off their place.
        if (Active is not { } tab || TabsOnFile([tab], result.FilePath).Count == 0)
            return;
        if (tab.Editor is not { } ed)
            return;

        // The tab may hold edits the file on disk has not, so only the hit's own text is selected.
        var (index, length) = TextSearch.LocateHit(ed.Text, result.Line, result.Column, result.Text);
        ed.Select(index, length);
        ScrollSelectionIntoView(index);
        ed.Focus();
    }

    private void CloseFindResults_Click(object sender, RoutedEventArgs e) => CloseFindResults();

    private void FindResultsPanel_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseFindResults();
        }
    }

    private void CloseFindResults()
    {
        // Focus inside a collapsed panel would leave the keyboard nowhere, so it goes back to the document.
        bool hadFocus = FindResultsPanel.IsKeyboardFocusWithin;
        FindResultsPanel.Visibility = Visibility.Collapsed;
        if (hadFocus)
            ActiveEditor?.Focus();
    }

    private void CopyText(string text)
    {
        if (ClipboardAccess.BecomesFree(new WindowInteropHelper(this).Handle))
            Clipboard.SetText(text);
        else
            ShowNotice(ClipboardAccess.BusyMessage);
    }

    /// <summary>
    /// Gives the results panel its own Copy and Delete, which take the selected row; the other editing commands do
    /// nothing there. Without this the window's would run, on the text of the open tab.
    /// </summary>
    internal static void BindFindResults(UIElement panel, ListBox list, Action<string> copy)
    {
        void Bind(ICommand command, Action<FindResult> run) => panel.CommandBindings.Add(new CommandBinding(command,
            (_, e) =>
            {
                e.Handled = true;
                if (list.SelectedItem is FindResult result)
                    run(result);
            },
            // Handled when there is no row too, or the question would go on to the window, which says yes.
            (_, e) =>
            {
                e.Handled = true;
                e.CanExecute = list.SelectedItem is FindResult;
            }));

        Bind(ApplicationCommands.Copy, result => copy(result.ToString()));
        Bind(ApplicationCommands.Delete, _ => RemoveSelectedResult(list));

        foreach (var command in new[] { ApplicationCommands.Cut, ApplicationCommands.Paste, ApplicationCommands.Undo,
                     ApplicationCommands.Redo, ApplicationCommands.SelectAll })
            panel.CommandBindings.Add(new CommandBinding(command, (_, e) => e.Handled = true, (_, e) =>
            {
                e.Handled = true;
                e.CanExecute = false;
            }));
    }

    // Only the row goes, never the file. The next row is selected, so the key can be pressed again.
    private static void RemoveSelectedResult(ListBox list)
    {
        int at = list.SelectedIndex;
        if (at < 0 || list.ItemsSource is not ObservableCollection<FindResult> rows)
            return;

        // The row leaves with the focus it holds, and the next key would go to the window. The list keeps it instead.
        if (list.IsKeyboardFocusWithin)
            list.Focus();
        rows.RemoveAt(at);
        if (rows.Count == 0)
            return;

        list.SelectedIndex = Math.Min(at, rows.Count - 1);
        list.ScrollIntoView(list.SelectedItem);
        // As after a search, focus on the row itself lets the arrows move from there.
        list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (list.IsKeyboardFocusWithin && list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) is ListBoxItem item)
                item.Focus();
        });
    }

    // ------------------------------------------------------------------- Go To

    private void ShowGoTo()
    {
        if (ActiveEditor is not { } ed)
            return;

        int currentLine = GetLogicalLine(ed.CaretOffset, ed.Text);
        var dialog = new GoToWindow(currentLine, GetLogicalLineCount(ed.Text)) { Owner = this };
        if (dialog.ShowDialog() == true)
            GoToLine(dialog.LineNumber);
    }

    private void GoToLine(int lineNumber)
    {
        if (ActiveEditor is not { } ed)
            return;

        int start = LineStartIndex(ed.Text, lineNumber);

        ed.Select(start, 0);
        ScrollSelectionIntoView(start);
        ed.Focus();
    }

    /// <summary>Index of the first character of a line, or of the last line if there are fewer.</summary>
    internal static int LineStartIndex(string text, int lineNumber)
    {
        int line = 1, start = 0;
        for (int i = 0; i < text.Length && line < lineNumber; i++)
        {
            if (IsLineBreak(text, i))
            {
                line++;
                start = i + 1;
            }
        }
        return start;
    }
}

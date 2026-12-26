using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace Jester;

/// <summary>
/// One document's editing surface: an AvalonEdit <see cref="TextEditor"/> paired with a
/// line-number gutter and a current-line highlight. Each open tab owns its own instance,
/// which is what gives every document an independent undo history and scroll position.
/// </summary>
internal sealed class EditorView : Grid
{
    private readonly LineNumberMargin _margin;
    private readonly LongLines _longLines;
    private readonly Grid _textArea;
    private readonly Canvas _highlightLayer;
    private readonly Rectangle _currentLineHighlight;
    private bool _showLineNumbers = true;
    private int? _pendingScroll;
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private ToolTip? _notice;

    /// <summary>The caret's colour, from the theme. The caret itself is not an element, so
    /// the brush comes through this property.</summary>
    private static readonly DependencyProperty CaretBrushProperty =
        DependencyProperty.Register("CaretBrush", typeof(Brush), typeof(EditorView),
            new PropertyMetadata(null, (d, e) => ((EditorView)d).Editor.TextArea.Caret.CaretBrush = (Brush?)e.NewValue));

    public TextEditor Editor { get; }

    /// <summary>Where each line of the editor's text starts, updated with every change.</summary>
    public LineIndex Lines { get; }

    public EditorView()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Editor = new TextEditor
        {
            WordWrap = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12, 10, 12, 10),
            AllowDrop = true,
            Background = Brushes.Transparent,
        };
        Editor.SetResourceReference(Control.ForegroundProperty, "EditorForegroundBrush");
        // A screen reader stops here, not at the editor around it.
        AutomationProperties.SetName(Editor.TextArea, "Text");
        Configure(Editor);
        _longLines = new LongLines(Editor);
        GroupTyping(Editor.TextArea);
        Editor.ContextMenu = BuildContextMenu();

        // The document's Changed comes before the editor's TextChanged, so every handler of
        // that sees the index already updated.
        Lines = new LineIndex(Editor.Document);
        Editor.TextChanged += (_, _) => OnTextChanged();
        DataObject.AddPastingHandler(Editor.TextArea, OnPasting);
        CommandManager.AddPreviewCanExecuteHandler(Editor.TextArea, OnPreviewCanExecute);
        CommandManager.AddPreviewExecutedHandler(Editor.TextArea, OnPreviewExecuted);

        _noticeTimer.Tick += (_, _) => CloseNotice();
        Unloaded += (_, _) => CloseNotice();

        SetResourceReference(BackgroundProperty, "EditorBackgroundBrush");
        SetResourceReference(CaretBrushProperty, "CaretBrush");
        Editor.TextArea.SetResourceReference(TextArea.SelectionBrushProperty, "SelectionBrush");

        _margin = new LineNumberMargin(Editor);
        SetColumn(_margin, 0);
        Children.Add(_margin);

        _textArea = new Grid();
        _textArea.SetResourceReference(BackgroundProperty, "EditorBackgroundBrush");
        SetColumn(_textArea, 1);

        _highlightLayer = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        _currentLineHighlight = new Rectangle { Height = 0 };
        _currentLineHighlight.SetResourceReference(Shape.FillProperty, "CurrentLineBrush");
        _highlightLayer.Children.Add(_currentLineHighlight);

        _textArea.Children.Add(_highlightLayer);
        _textArea.Children.Add(Editor);
        Children.Add(_textArea);

        var textView = Editor.TextArea.TextView;
        Editor.TextArea.Caret.PositionChanged += (_, _) => UpdateCurrentLine();
        textView.VisualLinesChanged += (_, _) => UpdateCurrentLine();
        textView.ScrollOffsetChanged += (_, _) => UpdateCurrentLine();
        _textArea.SizeChanged += (_, _) => UpdateCurrentLine();
        Loaded += (_, _) => UpdateCurrentLine();
    }

    public bool ShowLineNumbers
    {
        get => _showLineNumbers;
        set
        {
            _showLineNumbers = value;
            _margin.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>A stretch of the editor's text, read without copying the rest of it.</summary>
    public string Read(int start, int length) => Editor.Document.GetText(start, length);

    /// <summary>
    /// Scrolls a character index into view: now, or once the editor is shown, since it
    /// has no layout before then. A file just opened from a search result, or a tab
    /// restored with its caret far down, is in that state.
    /// </summary>
    public void ScrollIntoView(int offset)
    {
        if (Editor.IsLoaded)
        {
            ScrollTo(offset);
            return;
        }

        if (_pendingScroll is null)
            Editor.Loaded += ScrollWhenShown;
        _pendingScroll = offset;
    }

    private void ScrollWhenShown(object sender, RoutedEventArgs e)
    {
        Editor.Loaded -= ScrollWhenShown;
        // Loaded comes before the first layout; scroll once that has run.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_pendingScroll is int offset)
            {
                _pendingScroll = null;
                ScrollTo(offset);
            }
        });
    }

    private void ScrollTo(int offset)
    {
        try
        {
            offset = Math.Clamp(offset, 0, Editor.Document.TextLength);
            _longLines.Reveal(offset);
            var location = Editor.Document.GetLocation(offset);
            Editor.ScrollTo(location.Line, location.Column);
        }
        catch
        {
            // Layout not ready; the selection is still set, just not scrolled to.
        }
    }

    // Behaves and looks like the TextBox it replaced: no link underlines, no box
    // selection, copy and cut only with a selection, wrapped rows start at the margin,
    // and a selection that keeps the text's colour. The colours come from the theme.
    private static void Configure(TextEditor editor)
    {
        var options = editor.Options;
        options.EnableHyperlinks = false;
        options.EnableEmailHyperlinks = false;
        options.EnableRectangularSelection = false;
        options.CutCopyWholeLine = false;
        options.InheritWordWrapIndentation = false;
        // Insert switches between inserting and overtyping, as it does in a TextBox.
        options.AllowToggleOverstrikeMode = true;

        var area = editor.TextArea;
        area.SelectionForeground = null;
        area.SelectionBorder = null;
        area.SelectionCornerRadius = 2;

        var editing = area.DefaultInputHandler.Editing;
        void Unbind(ICommand command)
        {
            foreach (var binding in editing.CommandBindings.Where(b => b.Command == command).ToList())
                editing.CommandBindings.Remove(binding);
        }

        // AvalonEdit's Delete command only removes a selection. Without it the command
        // reaches the window, whose Delete also removes the next character.
        Unbind(ApplicationCommands.Delete);
        // Ctrl+D would delete the caret's whole line, a key Jester gives no meaning.
        Unbind(AvalonEditCommands.DeleteLine);

        // A right click outside the selection moves the caret there first, so Paste from
        // the context menu lands where the click was. Below the last line or in the
        // padding that is the nearest character, as a left click would pick.
        editor.MouseRightButtonDown += (_, e) =>
        {
            if (CaretPositionAt(area, e.GetPosition(area.TextView)) is not { } position)
                return;
            if (!area.Selection.Contains(editor.Document.GetOffset(position.Location)))
            {
                area.ClearSelection();
                area.Caret.Position = position;
            }
        };
    }

    // Undo takes back a run of typing at once, as in a TextBox, not a character at a
    // time. Any other edit ends the run, since its own undo step then comes last, and
    // so does moving the caret.
    private static void GroupTyping(TextArea area)
    {
        object? run = null;
        bool typing = false;

        area.TextEntering += (_, _) =>
        {
            var undo = area.Document.UndoStack;
            if (run is not null && ReferenceEquals(undo.LastGroupDescriptor, run))
                undo.StartContinuedUndoGroup(run);
            else
                undo.StartUndoGroup(run = new object());
            typing = true;
        };
        area.TextEntered += (_, _) =>
        {
            typing = false;
            area.Document.UndoStack.EndUndoGroup();
        };
        area.Caret.PositionChanged += (_, _) =>
        {
            if (!typing)
                run = null;
        };
    }

    // The editor's own check opens the clipboard, and that throws while another program holds it.
    private void OnPreviewCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste)
            return;
        e.CanExecute = ClipboardAccess.HasText;
        e.Handled = true;
    }

    private void OnPreviewExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (RefusedByClipboard(e.Command) is not { } message)
            return;
        e.Handled = true;
        ShowNotice(message);
    }

    /// <summary>What to tell the user when <paramref name="command"/> needs the clipboard and another program keeps it.</summary>
    internal string? RefusedByClipboard(ICommand command)
    {
        bool needed = command == ApplicationCommands.Cut || command == ApplicationCommands.Copy
            || command == ApplicationCommands.Paste;
        var window = PresentationSource.FromVisual(this) as HwndSource;
        return needed && !ClipboardAccess.BecomesFree(window?.Handle ?? IntPtr.Zero) ? ClipboardAccess.BusyMessage : null;
    }

    /// <summary>Shows one sentence at the caret for a few seconds, without taking the focus.</summary>
    internal void ShowNotice(string message)
    {
        CloseNotice();
        var textView = Editor.TextArea.TextView;
        var caret = Editor.TextArea.Caret.CalculateCaretRectangle();
        caret.Offset(-textView.ScrollOffset);
        caret.Intersect(new Rect(textView.RenderSize));
        _notice = new ToolTip
        {
            Content = message,
            PlacementTarget = textView,
            Placement = PlacementMode.Bottom,
            PlacementRectangle = caret,
            IsOpen = true,
        };
        _noticeTimer.Start();
    }

    private void CloseNotice()
    {
        _noticeTimer.Stop();
        if (_notice is { } notice)
            notice.IsOpen = false;
        _notice = null;
    }

    // The editor breaks pasted and dropped lines with CRLF in a text with no break, whatever ending was chosen for it.
    private void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (Lines.Count > 1 || Lines.Chosen is not { } chosen)
            return;
        if (PastedText(e) is not { } text || text.IndexOfAny(['\r', '\n']) < 0)
            return;

        e.CancelCommand();
        var area = Editor.TextArea;
        text = TextUtilities.NormalizeNewLines(text, MainWindow.LineBreakAt(chosen, "", 0, indent: false));
        if (e.IsDragDrop)
        {
            int offset = area.Caret.Offset;
            Editor.Document.Insert(offset, text);
            area.Selection = Selection.Create(area, offset, offset + text.Length);
        }
        else
        {
            area.Selection.ReplaceSelectionWithText(text);
            area.Caret.BringCaretToView();
        }
    }

    // The text the editor would insert, read from the same formats in the same order.
    private static string? PastedText(DataObjectPastingEventArgs e)
    {
        var data = e.DataObject;
        try
        {
            string? format = e.FormatToApply is { } apply && data.GetDataPresent(apply) ? apply
                : data.GetDataPresent(DataFormats.UnicodeText) ? DataFormats.UnicodeText
                : data.GetDataPresent(DataFormats.Text) ? DataFormats.Text
                : null;
            return format is null ? null : data.GetData(format) as string;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Where a click at <paramref name="point"/>, relative to the text view, puts
    /// the caret: on the nearest line when it is above or below them all.</summary>
    internal static TextViewPosition? CaretPositionAt(TextArea area, Point point)
    {
        var textView = area.TextView;
        if (textView.DocumentHeight <= 0)
            return null;

        point.Y = Math.Clamp(point.Y, 0, textView.ActualHeight);
        point += textView.ScrollOffset;
        point.X = Math.Max(0, point.X);
        point.Y = Math.Min(point.Y, textView.DocumentHeight - 0.01);
        return textView.GetPosition(point);
    }

    private void OnTextChanged()
    {
        // The gutter sizes itself to the line count.
        _margin.TotalLines = Lines.Count;
        _margin.InvalidateMeasure();
        _margin.InvalidateVisual();
    }

    /// <summary>Re-measures and repaints the gutter after a font or zoom change.</summary>
    public void RefreshGutter()
    {
        _margin.InvalidateMeasure();
        _margin.InvalidateVisual();
        UpdateCurrentLine();
    }

    private void UpdateCurrentLine()
    {
        var area = Editor.TextArea;
        _margin.CurrentLine = Lines.LineAt(area.Caret.Offset);
        _margin.InvalidateVisual();

        // An edit or a scroll lays the lines out again, and VisualLinesChanged then brings
        // the highlight back here; until that pass it stays where it is.
        var textView = area.TextView;
        if (!textView.VisualLinesValid || !IsAncestorOf(textView))
            return;

        // Only a line on screen has a row to highlight. The caret's row within it is the
        // one to mark, so a wrapped line lights up only where the caret is.
        var line = textView.GetVisualLine(area.Caret.Line);
        if (line is null)
        {
            _currentLineHighlight.Visibility = Visibility.Collapsed;
            return;
        }

        var caret = area.Caret.Position;
        var row = line.GetTextLine(caret.VisualColumn, caret.IsAtEndOfLine);
        double top = line.GetTextLineVisualYPosition(row, VisualYPosition.LineTop) - textView.VerticalOffset;

        _currentLineHighlight.Visibility = Visibility.Visible;
        Canvas.SetTop(_currentLineHighlight, textView.TranslatePoint(new Point(0, top), _textArea).Y);
        _currentLineHighlight.Width = _textArea.ActualWidth;
        _currentLineHighlight.Height = row.Height;
    }

    /// <summary>Builds the editor's themed right-click menu (the default WPF one is unstyled).</summary>
    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();

        MenuItem Item(ICommand command, string header)
        {
            var item = new MenuItem { Header = header, Command = command, CommandTarget = Editor.TextArea };
            return item;
        }

        menu.Items.Add(Item(ApplicationCommands.Cut, "Cu_t"));
        menu.Items.Add(Item(ApplicationCommands.Copy, "_Copy"));
        menu.Items.Add(Item(ApplicationCommands.Paste, "_Paste"));
        menu.Items.Add(Item(ApplicationCommands.Delete, "De_lete"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(ApplicationCommands.SelectAll, "Select _All"));
        return menu;
    }
}

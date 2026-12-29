using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Utils;

namespace Jester;

/// <summary>
/// Lays out only the part of a very long line that is on screen. The editor formats a line
/// whole before it shows any of it, which takes minutes for a file of several megabytes
/// with no line break. Such a line is cut into pieces here, each starting its own row; the
/// pieces near the view and the caret are laid out as text, and the rest stand as empty
/// space of the height they are expected to need. The document itself is never touched.
/// </summary>
internal sealed class LongLines : VisualLineElementGenerator
{
    /// <summary>A longer line is cut into pieces. WPF ends a row after this many characters in any case.</summary>
    internal const int Limit = 9600;

    /// <summary>Characters in one row when lines do not wrap.</summary>
    internal const int RowLength = 1000;

    // How far back from the end of a piece a blank is looked for, so a wrapped piece ends between words.
    private const int BlankSearch = 200;

    // One empty stretch stays below the size WPF can lay out.
    private const double TallestGap = 1_000_000;

    private readonly TextEditor _editor;
    private readonly TextView _view;
    private readonly List<VisualLineElementGenerator> _inner;
    private readonly Dictionary<DocumentLine, Line> _lines = [];
    private TextDocument? _document;
    private Metrics _metrics;
    private Line? _current;
    private Context? _context;
    private (Line Line, int Offset, double Y)? _anchor;
    private int? _reveal;
    private bool _paging;
    private int _passes;

    private readonly record struct Metrics(bool Wrap, double Width, double Height, double RowHeight, double CharWidth);

    // Pieces first to last, either laid out as text (then just one) or left empty.
    private readonly record struct Stretch(int First, int Last, int Start, int Length, bool Shown);

    private sealed class Line(DocumentLine source)
    {
        public DocumentLine Source => source;
        public List<int> Lengths { get; } = [];
        public List<double> Heights { get; } = [];
        public List<Stretch> Stretches { get; } = [];
        public int Length;
    }

    public LongLines(TextEditor editor)
    {
        _editor = editor;
        _view = editor.TextArea.TextView;

        // The editor's own generators run for the text that is laid out, and through this
        // one, since each of them would otherwise read the rest of the line at every piece.
        _inner = [.. _view.ElementGenerators];
        _view.ElementGenerators.Clear();
        _view.ElementGenerators.Add(this);

        _view.DocumentChanged += (_, _) => Watch();
        Watch();
        editor.TextArea.Caret.PositionChanged += (_, _) => ShowCaret();
        CommandManager.AddPreviewExecutedHandler(editor.TextArea, OnPreviewExecuted);
        _view.LayoutUpdated += (_, _) => Settle();
    }

    /// <summary>Lays out the text around <paramref name="offset"/>, so that scrolling there finds its true place.</summary>
    public void Reveal(int offset)
    {
        if (_document is null || _document.GetLineByOffset(offset).Length <= Limit)
            return;
        _reveal = offset;
        Rebuild(_document.GetLineByOffset(offset));
    }

    private void Watch()
    {
        if (_document is not null)
            _document.Changed -= OnDocumentChanged;
        _document = _view.Document;
        if (_document is not null)
            _document.Changed += OnDocumentChanged;
        _lines.Clear();
        _anchor = null;
        _reveal = null;
    }

    // An edit keeps every other piece as it is, so the text above the view does not move.
    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (_lines.Count == 0)
            return;
        _anchor = null;
        _reveal = null;
        foreach (var gone in _lines.Keys.Where(l => l.IsDeleted).ToList())
            _lines.Remove(gone);

        var source = _document!.GetLineByOffset(e.Offset);
        if (!_lines.TryGetValue(source, out var line))
            return;
        int at = e.Offset - source.Offset;
        // An edit that goes on past the line can still leave it as long as an edit inside it would.
        if (!_metrics.Wrap || at + e.RemovalLength > line.Length || line.Length + e.InsertionLength - e.RemovalLength != source.Length)
        {
            _lines.Remove(source);
            return;
        }

        int start = 0, first = 0;
        while (first < line.Lengths.Count - 1 && start + line.Lengths[first] <= at)
            start += line.Lengths[first++];
        int last = first, end = start + line.Lengths[first];
        while (end < at + e.RemovalLength)
            end += line.Lengths[++last];

        int length = end - start + e.InsertionLength - e.RemovalLength;
        var pieces = length == 0 ? [] : length <= 2 * Limit ? [length] : Cut(source.Offset + start, length);
        line.Lengths.RemoveRange(first, last - first + 1);
        line.Heights.RemoveRange(first, last - first + 1);
        line.Lengths.InsertRange(first, pieces);
        line.Heights.InsertRange(first, pieces.Select(_ => double.NaN));
        line.Length = source.Length;
        line.Stretches.Clear();
    }

    private List<int> Cut(int offset, int length)
    {
        var pieces = new List<int>();
        int size = _metrics.Wrap ? Limit : RowLength;
        while (length > 0)
        {
            int take = length;
            if (length > size)
            {
                take = size;
                if (_metrics.Wrap)
                {
                    for (int back = 0; back < BlankSearch; back++)
                    {
                        if (char.IsWhiteSpace(_document!.GetCharAt(offset + size - 1 - back)))
                        {
                            take = size - back;
                            break;
                        }
                    }
                }
                if (char.IsHighSurrogate(_document!.GetCharAt(offset + take - 1)))
                    take--;
            }
            pieces.Add(take);
            offset += take;
            length -= take;
        }
        return pieces;
    }

    private Metrics Measured()
    {
        var scroll = (System.Windows.Controls.Primitives.IScrollInfo)_view;
        // Before the first layout there is no view yet; the pass after it puts this right.
        double width = scroll.ViewportWidth > 0 ? scroll.ViewportWidth : 800;
        double height = scroll.ViewportHeight > 0 ? scroll.ViewportHeight : 600;
        return new Metrics(_editor.WordWrap, _editor.WordWrap ? width : 0, height, _view.DefaultLineHeight, _view.WideSpaceWidth);
    }

    // True when what is known about heights no longer holds.
    private bool TakeMetrics()
    {
        var now = Measured();
        var was = _metrics;
        _metrics = now;
        if (was with { Height = now.Height } == now)
            return false;
        _anchor = null;
        if (was.Wrap != now.Wrap)
            _lines.Clear();
        foreach (var line in _lines.Values)
        {
            for (int i = 0; i < line.Heights.Count; i++)
                line.Heights[i] = double.NaN;
        }
        return true;
    }

    private Line? LineOf(DocumentLine source)
    {
        if (source.Length <= Limit)
        {
            _lines.Remove(source);
            return null;
        }
        if (_lines.TryGetValue(source, out var line) && line.Length == source.Length)
            return line;
        line = new Line(source) { Length = source.Length };
        line.Lengths.AddRange(Cut(source.Offset, source.Length));
        line.Heights.AddRange(line.Lengths.Select(_ => double.NaN));
        return _lines[source] = line;
    }

    private double HeightOf(Line line, int piece)
    {
        if (!double.IsNaN(line.Heights[piece]))
            return line.Heights[piece];
        if (!_metrics.Wrap)
            return _metrics.RowHeight;
        double columns = Math.Max(1, Math.Floor(_metrics.Width / _metrics.CharWidth));
        return Math.Ceiling(line.Lengths[piece] / columns) * _metrics.RowHeight;
    }

    // The pieces that have to be text: those in view, and those where the caret is or is about to go.
    private bool[] Needed(Line line)
    {
        int count = line.Lengths.Count;
        var tops = new double[count + 1];
        tops[0] = _view.GetVisualTopByDocumentLine(line.Source.LineNumber);
        for (int i = 0; i < count; i++)
            tops[i + 1] = tops[i] + HeightOf(line, i);

        var needed = new bool[count];
        void Need(double from, double to)
        {
            for (int i = 0; i < count; i++)
                needed[i] |= tops[i + 1] > from && tops[i] < to;
        }

        double near = 2 * _metrics.RowHeight;
        Need(_view.VerticalOffset - near, _view.VerticalOffset + _metrics.Height + near);
        foreach (int? place in new[] { _editor.TextArea.Caret.Offset, _reveal })
        {
            int at = (place ?? -1) - line.Source.Offset;
            if (at < 0 || at > line.Length)
                continue;
            int piece = 0;
            for (int start = 0; piece < count - 1 && start + line.Lengths[piece] <= at; piece++)
                start += line.Lengths[piece];
            double reach = near + (_paging ? _metrics.Height : 0);
            Need(tops[piece] - reach, tops[piece + 1] + reach);
        }
        return needed;
    }

    public override void StartGeneration(ITextRunConstructionContext context)
    {
        base.StartGeneration(context);
        TakeMetrics();
        _current = LineOf(context.VisualLine.FirstDocumentLine);
        _context = new Context(context);
        foreach (var generator in _inner)
            generator.StartGeneration(_context);
        if (_current is not { } line)
            return;

        line.Stretches.Clear();
        var needed = Needed(line);
        int start = 0;
        for (int first = 0; first < needed.Length;)
        {
            int last = first, length = line.Lengths[first];
            double height = HeightOf(line, first);
            while (!needed[first] && last + 1 < needed.Length && !needed[last + 1] && height < TallestGap)
            {
                length += line.Lengths[++last];
                height += HeightOf(line, last);
            }
            line.Stretches.Add(new Stretch(first, last, start, length, needed[first]));
            start += length;
            first = last + 1;
        }
    }

    public override void FinishGeneration()
    {
        foreach (var generator in _inner)
            generator.FinishGeneration();
        _current = null;
        _context = null;
        base.FinishGeneration();
    }

    public override int GetFirstInterestedOffset(int startOffset)
    {
        if (_current is not { } line)
            return FirstInner(startOffset, int.MaxValue);

        int origin = line.Source.Offset;
        int at = line.Stretches.FindIndex(s => startOffset - origin < s.Start + s.Length);
        if (at < 0)
            return -1;
        var stretch = line.Stretches[at];
        if (!stretch.Shown)
            return Math.Max(startOffset, origin + stretch.Start);
        if (at == line.Stretches.Count - 1)
            return FirstInner(startOffset, origin + line.Length);
        int tail = origin + TailOf(stretch);
        if (startOffset >= tail)
            return startOffset;
        int inner = FirstInner(startOffset, tail);
        return inner < 0 ? tail : inner;
    }

    private int FirstInner(int startOffset, int end)
    {
        _context!.End = end;
        int first = -1;
        foreach (var generator in _inner)
        {
            int offset = generator.GetFirstInterestedOffset(startOffset);
            if (offset >= 0 && offset < end && (first < 0 || offset < first))
                first = offset;
        }
        return first;
    }

    // Where a piece's last character starts, one or two chars before its end.
    private int TailOf(Stretch stretch)
    {
        int end = stretch.Start + stretch.Length;
        bool pair = stretch.Length > 1 && char.IsLowSurrogate(_document!.GetCharAt(_current!.Source.Offset + end - 1))
            && char.IsHighSurrogate(_document.GetCharAt(_current.Source.Offset + end - 2));
        return end - (pair ? 2 : 1);
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        if (_current is { } line)
        {
            int at = offset - line.Source.Offset;
            int index = line.Stretches.FindIndex(s => at < s.Start + s.Length);
            if (index >= 0)
            {
                var stretch = line.Stretches[index];
                bool ends = index == line.Stretches.Count - 1;
                if (!stretch.Shown)
                {
                    double height = 0;
                    for (int i = stretch.First; i <= stretch.Last; i++)
                        height += HeightOf(line, i);
                    return new Gap(CurrentContext.VisualLine, stretch.Length, height, _metrics.RowHeight - _view.DefaultBaseline, ends);
                }
                if (!ends && at >= TailOf(stretch))
                    return new Tail(CurrentContext.VisualLine, stretch.Start + stretch.Length - at);
            }
        }
        foreach (var generator in _inner)
        {
            if (generator.GetFirstInterestedOffset(offset) == offset && generator.ConstructElement(offset) is { } element)
                return element;
        }
        return null;
    }

    private void Rebuild(DocumentLine source)
    {
        if (_view.GetVisualLine(source.LineNumber) is { } visual)
            _view.Redraw(visual);
    }

    // The caret has to stand on text, never in an empty stretch: the editor would move it to the edge of that.
    private void ShowCaret()
    {
        if (_document is null || _lines.Count == 0)
            return;
        int offset = _editor.TextArea.Caret.Offset;
        if (_lines.TryGetValue(_document.GetLineByOffset(offset), out var line) && Missing(line))
            Rebuild(line.Source);
    }

    private bool Missing(Line line)
    {
        if (line.Stretches.Count == 0 || line.Length != line.Source.Length)
            return true;
        var needed = Needed(line);
        return line.Stretches.Any(s => !s.Shown && Enumerable.Range(s.First, s.Last - s.First + 1).Any(i => needed[i]));
    }

    // Page Up and Page Down look for the caret's new place a view away from its old one.
    private void OnPreviewExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (_document is null || _lines.Count == 0)
            return;
        if (e.Command != EditingCommands.MoveDownByPage && e.Command != EditingCommands.MoveUpByPage
            && e.Command != EditingCommands.SelectDownByPage && e.Command != EditingCommands.SelectUpByPage)
            return;
        var caret = _editor.TextArea.Caret;
        var at = caret.Position;
        _paging = true;
        ShowCaret();
        // The caret still knows its column in the layout from before, which stands for another place now.
        caret.Position = new TextViewPosition(at.Location) { IsAtEndOfLine = at.IsAtEndOfLine };
    }

    // Runs after every layout, until the text in view is laid out and stands where it stood.
    private void Settle()
    {
        if (_lines.Count == 0 || !_view.VisualLinesValid)
            return;
        var shown = _view.VisualLines.Where(v => _lines.ContainsKey(v.FirstDocumentLine)).ToList();
        if (shown.Count == 0)
            return;
        if (TakeMetrics())
        {
            foreach (var visual in shown)
                _view.Redraw(visual);
            return;
        }

        foreach (var visual in shown)
            KeepHeights(visual, _lines[visual.FirstDocumentLine]);

        if (_anchor is { } anchor)
        {
            _anchor = null;
            if (shown.Find(v => v.FirstDocumentLine == anchor.Line.Source) is { } visual)
            {
                double moved = RowTop(visual, visual.GetVisualColumn(anchor.Offset)) - anchor.Y;
                if (Math.Abs(moved) > 0.01)
                {
                    ((System.Windows.Controls.Primitives.IScrollInfo)_view).SetVerticalOffset(Math.Max(0, _view.VerticalOffset + moved));
                    return;
                }
            }
        }

        // The limit is only there so that a mistake in a height can never keep the window laying out for good.
        var missing = _passes < 20 ? shown.Where(v => Missing(_lines[v.FirstDocumentLine])).ToList() : [];
        if (missing.Count == 0)
        {
            _passes = 0;
            _paging = false;
            _reveal = null;
            return;
        }
        _passes++;
        Hold(missing[0]);
        foreach (var visual in missing)
            _view.Redraw(visual);
    }

    // Remembers a row of text in view. Text laid out above it is rarely as tall as was expected, and the row must not jump.
    private void Hold(VisualLine visual)
    {
        var line = _lines[visual.FirstDocumentLine];
        int column = 0;
        double y = visual.VisualTop;
        foreach (var row in visual.TextLines)
        {
            if (y >= _view.VerticalOffset + _metrics.Height)
                return;
            int offset = visual.GetRelativeOffset(column);
            if (y >= _view.VerticalOffset && line.Stretches.Exists(s => s.Shown && offset >= s.Start && offset < s.Start + s.Length))
            {
                _anchor = (line, offset, y);
                return;
            }
            column += row.Length;
            y += row.Height;
        }
    }

    private static double RowTop(VisualLine visual, int column)
    {
        double y = visual.VisualTop;
        int start = 0;
        foreach (var row in visual.TextLines)
        {
            if (column < start + row.Length)
                break;
            start += row.Length;
            y += row.Height;
        }
        return y;
    }

    // Every stretch starts a row, so the rows up to where it ends give its height.
    private static void KeepHeights(VisualLine visual, Line line)
    {
        var ends = visual.Elements.Where(e => e is Gap or Tail).Select(e => e.VisualColumn + e.VisualLength).ToList();
        if (ends.Count == line.Stretches.Count - 1)
            ends.Add(visual.VisualLength + 1);
        if (ends.Count != line.Stretches.Count)
            return;
        int row = 0, column = 0;
        for (int i = 0; i < ends.Count; i++)
        {
            double height = 0;
            while (row < visual.TextLines.Count && column < ends[i])
            {
                height += visual.TextLines[row].Height;
                column += visual.TextLines[row++].Length;
            }
            if (line.Stretches[i].Shown)
                line.Heights[line.Stretches[i].First] = height;
        }
    }

    // What the editor's own generators see of the line: it ends where the text being laid out does.
    private sealed class Context(ITextRunConstructionContext outer) : ITextRunConstructionContext
    {
        public int End { get; set; } = int.MaxValue;
        public TextDocument Document => outer.Document;
        public TextView TextView => outer.TextView;
        public VisualLine VisualLine => outer.VisualLine;
        public TextRunProperties GlobalTextRunProperties => outer.GlobalTextRunProperties;
        public StringSegment GetText(int offset, int length) => outer.GetText(offset, Math.Max(0, Math.Min(length, End - offset)));
    }

    /// <summary>The last character of a piece and the end of its row.</summary>
    private sealed class Tail(VisualLine parent, int length) : VisualLineElement(length + 1, length)
    {
        private int Start => parent.FirstDocumentLine.Offset + RelativeTextOffset;

        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
        {
            int at = startVisualColumn - VisualColumn;
            if (at >= DocumentLength)
                return new TextEndOfLine(1, TextRunProperties);
            var text = context.GetText(Start + at, DocumentLength - at);
            return new TextCharacters(text.Text, text.Offset, text.Count, TextRunProperties);
        }

        public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode)
        {
            int from = visualColumn <= VisualColumn ? Start + visualColumn - VisualColumn
                : visualColumn >= VisualColumn + VisualLength ? Start + DocumentLength + visualColumn - VisualColumn - VisualLength
                : Start + DocumentLength;
            int at = TextUtilities.GetNextCaretPosition(parent.Document, from, direction, mode) - Start;
            return at < 0 || at > DocumentLength ? -1 : at == DocumentLength ? VisualColumn + VisualLength : VisualColumn + at;
        }
    }

    /// <summary>
    /// Pieces out of view: empty space as tall as their rows. Its middle column stands for the
    /// word border last asked for in there, so a word that runs into it ends where the text says.
    /// </summary>
    private sealed class Gap(VisualLine parent, int length, double height, double below, bool ends) : VisualLineElement(ends ? 2 : 3, length)
    {
        private int _border;

        private int Start => parent.FirstDocumentLine.Offset + RelativeTextOffset;

        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
            startVisualColumn > VisualColumn ? new TextEndOfLine(1, TextRunProperties) : new Space(height, below, TextRunProperties);

        public override int GetRelativeOffset(int visualColumn) =>
            visualColumn == VisualColumn + 1 ? RelativeTextOffset + _border : base.GetRelativeOffset(visualColumn);

        public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode)
        {
            if (mode is CaretPositioningMode.Normal or CaretPositioningMode.EveryCodepoint)
                return base.GetNextCaretPosition(visualColumn, direction, mode);
            int end = VisualColumn + VisualLength;
            int from = visualColumn <= VisualColumn ? visualColumn - VisualColumn
                : visualColumn >= end ? DocumentLength + visualColumn - end
                : _border;
            int at = TextUtilities.GetNextCaretPosition(parent.Document, Start + from, direction, mode) - Start;
            if (at < 0 || at > DocumentLength)
                return -1;
            if (at == 0 || at == DocumentLength)
                return at == 0 ? VisualColumn : end;
            _border = at;
            return VisualColumn + 1;
        }
    }

    private sealed class Space(double height, double below, TextRunProperties properties) : TextEmbeddedObject
    {
        public override LineBreakCondition BreakBefore => LineBreakCondition.BreakPossible;
        public override LineBreakCondition BreakAfter => LineBreakCondition.BreakPossible;
        public override bool HasFixedSize => true;
        public override CharacterBufferReference CharacterBufferReference => default;
        public override int Length => 2;
        public override TextRunProperties Properties => properties;
        public override TextEmbeddedObjectMetrics Format(double remainingParagraphWidth) => new(0, height, height - below);
        public override Rect ComputeBoundingBox(bool rightToLeft, bool sideways) => new(0, below - height, 0, height);
        public override void Draw(DrawingContext drawingContext, Point origin, bool rightToLeft, bool sideways)
        {
        }
    }
}

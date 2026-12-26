using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// One line of several million characters, laid out with no window. It has to show at once
/// and take typing, and nothing of it may be lost, moved or drawn twice for that.
/// </summary>
public class LongLineTests
{
    private const double Width = 800, Height = 600;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AVeryLongLineShowsAtOnceAndTakesTyping(bool wrap) => StaThread.Run(() =>
    {
        Shown(Words(20_000), wrap);
        string text = Words(3_000_000);

        var clock = Stopwatch.StartNew();
        var view = Shown(text, wrap);
        double shown = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        view.Editor.Document.Insert(1_500_000, "x");
        view.UpdateLayout();
        double typed = clock.Elapsed.TotalMilliseconds;

        // Laying out all of it takes six seconds or more on a fast machine.
        Assert.True(shown < 2000, $"shown after {shown:F0} ms");
        Assert.True(typed < 1000, $"one key took {typed:F0} ms");
        Assert.Equal(text.Insert(1_500_000, "x"), view.Editor.Text);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryPartOfALongLineIsThereWhenScrolledTo(bool wrap) => StaThread.Run(() =>
    {
        string text = Words(300_000);
        var view = Shown(text, wrap);
        int seen = 0;
        for (double y = 0; seen < text.Length; y += Height / 2)
        {
            ScrollTo(view, y);
            var rows = RowsInView(view);
            Assert.NotEmpty(rows);
            Assert.True(rows[0].Start <= seen, $"nothing shows {seen} to {rows[0].Start}");
            Assert.True(rows[^1].End > seen || rows[^1].End == text.Length, $"no way past {seen}");
            seen = Math.Max(seen, rows[^1].End);
        }
        Assert.Equal(text.Length, seen);
        Assert.Equal(text, view.Editor.Text);
    });

    [Theory]
    [InlineData(false, "made up words ")]
    [InlineData(true, "made up words ")]
    [InlineData(true, "wide 漢字漢字 ")]
    public void TheTextDoesNotJumpWhileItScrolls(bool wrap, string words) => StaThread.Run(() =>
    {
        var view = Shown(Words(400_000, words), wrap);
        var textView = view.Editor.TextArea.TextView;
        double step = textView.DefaultLineHeight * 3;
        ScrollTo(view, textView.DocumentHeight / 2);

        foreach (double way in new[] { -step, step })
        {
            for (int i = 0; i < 60; i++)
            {
                var before = RowsInView(view);
                var held = before[before.Count / 2];
                ScrollTo(view, textView.VerticalOffset + way);
                var after = RowsInView(view).Find(r => r.Start == held.Start);
                Assert.True(after.End == held.End, $"step {i}: the row at {held.Start} is gone");
                Assert.Equal(held.Y - way, after.Y, 1);
            }
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheArrowKeysPassEveryCharacterOnce(bool wrap) => StaThread.Run(() =>
    {
        var view = Shown(Words(40_000), wrap);
        var editor = view.Editor;
        editor.CaretOffset = 0;
        for (int i = 1; i <= 22_000; i++)
        {
            EditingCommands.MoveRightByCharacter.Execute(null, editor.TextArea);
            if (editor.CaretOffset != i)
                Assert.Fail($"right from {i - 1} went to {editor.CaretOffset}");
        }
        for (int i = 21_999; i >= 0; i--)
        {
            EditingCommands.MoveLeftByCharacter.Execute(null, editor.TextArea);
            if (editor.CaretOffset != i)
                Assert.Fail($"left from {i + 1} went to {editor.CaretOffset}");
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PageAndRowKeysMoveByAPageAndARow(bool wrap) => StaThread.Run(() =>
    {
        var view = Shown(Words(400_000), wrap);
        var editor = view.Editor;
        var textView = editor.TextArea.TextView;
        editor.CaretOffset = 200_010;
        view.UpdateLayout();

        void Moves(RoutedUICommand command, double rows)
        {
            editor.CaretOffset = 200_010;
            view.UpdateLayout();
            double from = CaretY(view);
            int start = editor.CaretOffset;
            command.Execute(null, editor.TextArea);
            Assert.NotEqual(start, editor.CaretOffset);
            Assert.InRange(CaretY(view) - from, rows - textView.DefaultLineHeight, rows + textView.DefaultLineHeight);
            view.UpdateLayout();
            Assert.Contains(RowsInView(view), r => r.Start <= editor.CaretOffset && editor.CaretOffset <= r.End);
        }

        Moves(EditingCommands.MoveDownByLine, textView.DefaultLineHeight);
        Moves(EditingCommands.MoveUpByLine, -textView.DefaultLineHeight);
        Moves(EditingCommands.MoveDownByPage, textView.ActualHeight);
        Moves(EditingCommands.MoveUpByPage, -textView.ActualHeight);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheCaretStaysWhereItIsPutAndItsTextComesIntoView(bool wrap) => StaThread.Run(() =>
    {
        const int length = 1_000_000;
        var view = Shown(Words(length), wrap);
        var editor = view.Editor;
        foreach (int offset in new[] { length, 0, 9600, 1000, 999, 1001, 733_333, 19_200, length / 2, length - 1 })
        {
            editor.CaretOffset = offset;
            Assert.Equal(offset, editor.CaretOffset);
            _ = editor.TextArea.Caret.VisualColumn;
            Assert.Equal(offset, editor.CaretOffset);
            editor.TextArea.Caret.BringCaretToView();
            view.UpdateLayout();
            Assert.Equal(offset, editor.CaretOffset);
            Assert.Contains(RowsInView(view), r => r.Start <= offset && offset <= r.End);
        }
    });

    [Fact]
    public void TypingLeavesTheTextAboveWhereItIs() => StaThread.Run(() =>
    {
        var view = Shown(Words(400_000), wrap: true);
        ScrollTo(view, view.Editor.TextArea.TextView.DocumentHeight / 2);
        var rows = RowsInView(view);
        var caret = rows[rows.Count / 2];
        view.Editor.CaretOffset = caret.Start + 5;
        view.UpdateLayout();
        rows = RowsInView(view);

        for (int i = 0; i < 30; i++)
        {
            view.Editor.Document.Insert(caret.Start + 5, "abc ");
            view.UpdateLayout();
            Assert.Equal((rows[0].Start, rows[0].Y), (RowsInView(view)[0].Start, RowsInView(view)[0].Y));
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditsAnywhereLeaveTheRightTextOnScreen(bool wrap) => StaThread.Run(() =>
    {
        var chance = new Random(7);
        var model = new StringBuilder(Words(60_000));
        var view = Shown(model.ToString(), wrap);
        string[] pieces = ["x", "two words ", "\r\n", "\U0001F600", "\t", Words(12_000), "\u0001"];
        for (int i = 0; i < 150; i++)
        {
            int at = chance.Next(model.Length);
            int cut = Math.Min(chance.Next(10) == 0 ? chance.Next(25_000) : chance.Next(20), model.Length - at);
            string put = chance.Next(3) == 0 ? "" : pieces[chance.Next(pieces.Length)];
            if (model.Length > 200_000)
                put = "";
            model.Remove(at, cut).Insert(at, put);
            view.Editor.Document.Replace(at, cut, put);
            if (i % 3 == 0)
                ScrollTo(view, chance.NextDouble() * view.Editor.TextArea.TextView.DocumentHeight);
            view.UpdateLayout();
            Assert.NotEmpty(RowsInView(view));
        }
        Assert.Equal(model.ToString(), view.Editor.Text);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APairOfCodeUnitsIsNeverSplitBetweenRows(bool wrap) => StaThread.Run(() =>
    {
        string text = "a" + string.Concat(Enumerable.Repeat("\U0001F600", 15_000));
        var view = Shown(text, wrap);
        int rows = 0;
        for (double y = 0; y < view.Editor.TextArea.TextView.DocumentHeight; y += Height)
        {
            ScrollTo(view, y);
            foreach (var row in RowsInView(view))
            {
                rows++;
                Assert.False(row.Start < text.Length && char.IsLowSurrogate(text[row.Start]), $"a row starts inside a pair at {row.Start}");
            }
        }
        Assert.True(rows > 5);
    });

    [Fact]
    public void ALongLineIsSavedByteForByte() => StaThread.Run(() =>
    {
        string dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "long.txt"), copy = Path.Combine(dir, "copy.txt");
            File.WriteAllText(path, Words(2_000_000, "Grüße \U0001F600 {\"a\":1}\t"), new UTF8Encoding(false));
            var (text, encoding) = MainWindow.ReadFile(path);
            var view = Shown(text, wrap: true);
            ScrollTo(view, 90_000);

            MainWindow.SafeWrite(copy, view.Editor.Text, encoding, FileOps.Real);

            Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(copy)));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CopyAndSearchReadTheTextAcrossTheRows(bool wrap) => StaThread.Run(() =>
    {
        // The word lies across the end of a row of 1000 characters and of a piece of 9600.
        string text = Words(300_000).Remove(47_995, 9).Insert(47_995, "crossover");
        var view = Shown(text, wrap);

        int found = TextSearch.FindNext(view.Editor.Text, "crossover", 0, true, true, false);
        view.Editor.Select(found, 9);
        view.UpdateLayout();
        Assert.Equal(47_995, found);
        Assert.Equal("crossover", Copied(view));

        view.Editor.Select(8_000, 60_000);
        Assert.Equal(text.Substring(8_000, 60_000), Copied(view));
        view.Editor.SelectAll();
        Assert.Equal(text, Copied(view));

        var (replaced, count) = TextSearch.ReplaceAll(view.Editor.Text, "crossover", "x", true);
        Assert.Equal(1, count);
        Assert.Equal(text.Replace("crossover", "x"), replaced);
    });

    [Theory]
    [InlineData(false, "made", "MADE")]
    [InlineData(true, "made", "MADE")]
    [InlineData(true, "words", "w")]
    public void ReplaceAllReachesPastALongLine(bool wrap, string search, string replace) => StaThread.Run(() =>
    {
        // The word that changes length is in the long line alone.
        string text = Words(20_000) + "\nmade up\n";
        var view = Shown(text, wrap);
        Assert.Equal("LF", view.Lines.LineEnding);

        Assert.True(MainWindow.ReplaceAllIn(view.Editor, search, replace, matchCase: true) > 1000);
        view.UpdateLayout();
        Assert.Equal(text.Replace(search, replace), view.Editor.Text);
        Assert.Equal("LF", view.Lines.LineEnding);
        Assert.NotEmpty(RowsInView(view));

        view.Editor.Undo();
        view.UpdateLayout();
        Assert.Equal(text, view.Editor.Text);
        Assert.Equal("LF", view.Lines.LineEnding);
        Assert.NotEmpty(RowsInView(view));
    });

    [Fact]
    public void AReturnAtTheEndOfALongLineCanBecomeANewline() => StaThread.Run(() =>
    {
        string line = Words(20_000);
        var view = Shown(line + "\rmade up", wrap: true);

        view.Editor.Document.Replace(line.Length, 1, "\n");
        view.UpdateLayout();

        Assert.Equal(line + "\nmade up", view.Editor.Text);
        Assert.Equal("LF", view.Lines.LineEnding);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WordKeysTakeAVeryLongWordWhole(bool wrap) => StaThread.Run(() =>
    {
        string before = Words(14_000), after = " " + Words(14_000), word = new('a', 40_000);
        int start = before.Length, end = start + word.Length;
        Assert.EndsWith(" ", before);

        EditorView At(int offset)
        {
            var view = Shown(before + word + after, wrap);
            view.Editor.CaretOffset = offset;
            view.Editor.TextArea.Caret.BringCaretToView();
            view.UpdateLayout();
            Assert.Equal(offset, view.Editor.CaretOffset);
            return view;
        }

        var view = At(end);
        EditingCommands.DeletePreviousWord.Execute(null, view.Editor.TextArea);
        view.UpdateLayout();
        Assert.Equal(before + after, view.Editor.Text);
        Assert.Equal(start, view.Editor.CaretOffset);

        // The next word starts after the blank, which goes too, as with any word.
        view = At(start);
        EditingCommands.DeleteNextWord.Execute(null, view.Editor.TextArea);
        view.UpdateLayout();
        Assert.Equal(before + after[1..], view.Editor.Text);
        Assert.Equal(start, view.Editor.CaretOffset);

        view = At(end);
        EditingCommands.MoveLeftByWord.Execute(null, view.Editor.TextArea);
        Assert.Equal(start, view.Editor.CaretOffset);
        view.UpdateLayout();
        Assert.Equal(start, view.Editor.CaretOffset);
        EditingCommands.SelectRightByWord.Execute(null, view.Editor.TextArea);
        Assert.Equal((start, word.Length + 1), (view.Editor.SelectionStart, view.Editor.SelectionLength));

        // A double click looks back for the start of the word and from there for its end.
        foreach (int click in new[] { start + 20, start + 20_000, end - 20 })
        {
            view = At(click);
            var line = view.Editor.TextArea.TextView.VisualLines[0];
            int from = line.GetNextCaretPosition(line.GetVisualColumn(click) + 1, LogicalDirection.Backward, CaretPositioningMode.WordStartOrSymbol, false);
            int to = line.GetNextCaretPosition(from, LogicalDirection.Forward, CaretPositioningMode.WordBorderOrSymbol, false);
            Assert.Equal((start, end), (line.GetRelativeOffset(from), line.GetRelativeOffset(to)));
        }
    });

    // What Copy would put on the clipboard, which stays untouched.
    private static string Copied(EditorView view)
    {
        var area = view.Editor.TextArea;
        return (string)area.Selection.CreateDataObject(area).GetData(DataFormats.UnicodeText);
    }

    [Fact]
    public void ALineThatIsNotLongIsLaidOutWhole() => StaThread.Run(() =>
    {
        var view = Shown(Words(9600), wrap: false);

        var line = Assert.Single(view.Editor.TextArea.TextView.VisualLines);
        Assert.Single(line.TextLines);
        Assert.IsType<VisualLineText>(Assert.Single(line.Elements));
    });

    private readonly record struct Row(int Start, int End, double Y);

    // The rows of text on screen: which characters each holds and how far below the top of the view it is.
    private static List<Row> RowsInView(EditorView view)
    {
        var textView = view.Editor.TextArea.TextView;
        var rows = new List<Row>();
        Assert.True(textView.VisualLinesValid);
        foreach (var line in textView.VisualLines)
        {
            int column = 0, origin = line.FirstDocumentLine.Offset;
            double y = line.VisualTop - textView.VerticalOffset;
            foreach (var row in line.TextLines)
            {
                int end = Math.Min(column + row.Length, line.VisualLength);
                if (y < textView.ActualHeight - 0.01 && y + row.Height > 0.01)
                {
                    // An empty stretch is a row far taller than text, or one with characters and no width.
                    Assert.True(row.Height < 3 * textView.DefaultLineHeight && (row.Width > 0 || end - column < 2), $"no text at {origin + line.GetRelativeOffset(column)}");
                    rows.Add(new Row(origin + line.GetRelativeOffset(column), origin + line.GetRelativeOffset(end), y));
                }
                column += row.Length;
                y += row.Height;
            }
        }
        return rows;
    }

    private static double CaretY(EditorView view)
    {
        var caret = view.Editor.TextArea.Caret;
        return caret.CalculateCaretRectangle().Top;
    }

    // The scroll viewer leaves its scrolling to a window; the view scrolls at once.
    private static void ScrollTo(EditorView view, double y)
    {
        ((IScrollInfo)view.Editor.TextArea.TextView).SetVerticalOffset(y);
        view.UpdateLayout();
    }

    private static string Words(int length, string words = "made up words ") =>
        string.Concat(Enumerable.Repeat(words, length / words.Length + 1))[..length];

    private static EditorView Shown(string text, bool wrap)
    {
        var view = new EditorView();
        view.Editor.FontSize = 12;
        view.Editor.WordWrap = wrap;
        view.Editor.Text = text;
        var host = new Border { Child = view };
        host.Measure(new Size(Width, Height));
        host.Arrange(new Rect(0, 0, Width, Height));
        host.UpdateLayout();
        return view;
    }
}

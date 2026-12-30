using ICSharpCode.AvalonEdit.Document;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// What Enter inserts. A file keeps the line ending it already has, the one the
/// status bar shows, so pressing Enter in a Unix (LF) file must not leave a
/// Windows (CRLF) line in the middle of it.
/// </summary>
public class LineBreakTests
{
    [Theory]
    [InlineData("one\r\ntwo", "\r\n")]
    [InlineData("one\ntwo", "\n")]
    [InlineData("one\rtwo", "\r")]
    [InlineData("", "\r\n")]
    [InlineData("one line", "\r\n")]
    public void InsertsTheDocumentsOwnLineEnding(string text, string expected)
    {
        Assert.Equal(expected, MainWindow.LineBreakAt(text, text.Length, indent: false));
    }

    [Theory]
    [InlineData("one\r\n  two", "\r\n  ")]
    [InlineData("one\n  two", "\n  ")]
    [InlineData("one\r\ttwo", "\r\t")]
    [InlineData("  one", "\r\n  ")]
    public void KeepsTheIndentOfTheCurrentLine(string text, string expected)
    {
        Assert.Equal(expected, MainWindow.LineBreakAt(text, text.Length, indent: true));
    }

    [Fact]
    public void DoesNotIndentWhenAutoIndentIsOff()
    {
        Assert.Equal("\n", MainWindow.LineBreakAt("one\n  two", 9, indent: false));
    }

    [Fact]
    public void TakesTheIndentOnlyFromBeforeTheCaret()
    {
        // Caret after one of the two leading spaces.
        Assert.Equal("\n ", MainWindow.LineBreakAt("one\n  two", 5, indent: true));
    }

    [Theory]
    [InlineData("50%\r60%\nend", 4, 0, "50%\n\r60%\nend")]       // The caret at the start of the line after a lone CR.
    [InlineData("50%\rab cd\nend", 4, 3, "50%\n\rcd\nend")]     // A selection that starts there.
    [InlineData("50%\r\r60%\nend", 5, 0, "50%\n\r\r60%\nend")] // After the second of two.
    public void EnterAfterALoneCarriageReturnInAnLfFileMakesANewLine(string text, int start, int length, string expected)
    {
        var document = new TextDocument(text);
        var lines = new LineIndex(document);
        int count = lines.Count;
        Assert.Equal("LF", lines.LineEnding);

        string lineBreak = MainWindow.LineBreakAt(lines.LineEnding, "", 0, indent: true);
        int caret = MainWindow.PutLineBreak(document, start, length, lineBreak);

        Assert.Equal(expected, document.Text);
        Assert.Equal(count + 1, lines.Count);
        Assert.Equal("LF", lines.LineEnding);
        Assert.Equal(lines.StartOf(lines.LineAt(start) + 1), caret);
        document.UndoStack.Undo();
        Assert.Equal(text, document.Text);
        Assert.False(document.UndoStack.CanUndo);
    }
}

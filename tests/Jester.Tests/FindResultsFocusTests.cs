using System.Windows.Controls;
using ICSharpCode.AvalonEdit;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Find in Files ends with the keyboard on the first result only when the user waited for it. Typing, moving the
/// caret, selecting, a click into a text and going to another box all change where the user works, so the keyboard
/// stays there. Moving or sizing the window, scrolling and switching to another program change nothing of it.
/// </summary>
public class FindResultsFocusTests
{
    [Fact]
    public void WaitingChangesNothing() => StaThread.Run(() =>
    {
        var ed = new TextEditor { Text = "one two" };

        Assert.Equal(MainWindow.WorkPlaceOf(ed.TextArea, ed, 0), MainWindow.WorkPlaceOf(ed.TextArea, ed, 0));
        Assert.Equal(MainWindow.WorkPlaceOf(null, null, 0), MainWindow.WorkPlaceOf(null, null, 0));
    });

    [Fact]
    public void TypingInTheTextIsGoingOnWorking() => StaThread.Run(() =>
    {
        var ed = new TextEditor { Text = "one two" };
        var before = MainWindow.WorkPlaceOf(ed.TextArea, ed, 0);

        ed.Document.Insert(3, "x");
        ed.CaretOffset = before.Caret;

        Assert.NotEqual(before, MainWindow.WorkPlaceOf(ed.TextArea, ed, 0));
    });

    [Fact]
    public void TypingAndTakingItBackIsGoingOnWorkingToo() => StaThread.Run(() =>
    {
        var ed = new TextEditor { Text = "one two" };
        var before = MainWindow.WorkPlaceOf(ed.TextArea, ed, 0);

        ed.Document.Insert(3, "x");
        ed.Document.Remove(3, 1);
        ed.CaretOffset = before.Caret;

        Assert.Equal("one two", ed.Text);
        Assert.NotEqual(before, MainWindow.WorkPlaceOf(ed.TextArea, ed, 0));
    });

    [Fact]
    public void MovingTheCaretIsGoingOnWorking() => StaThread.Run(() =>
    {
        var ed = new TextEditor { Text = "one two" };
        var before = MainWindow.WorkPlaceOf(ed.TextArea, ed, 0);

        ed.CaretOffset = 5;

        Assert.NotEqual(before, MainWindow.WorkPlaceOf(ed.TextArea, ed, 0));
    });

    [Fact]
    public void SelectingAllWithTheCaretAtTheEndIsGoingOnWorking() => StaThread.Run(() =>
    {
        var ed = new TextEditor { Text = "one two" };
        ed.CaretOffset = ed.Document.TextLength;
        var before = MainWindow.WorkPlaceOf(ed.TextArea, ed, 0);

        ed.SelectAll();

        Assert.Equal(before.Caret, ed.CaretOffset);
        Assert.NotEqual(before, MainWindow.WorkPlaceOf(ed.TextArea, ed, 0));
    });

    [Fact]
    public void GoingToTheFindBoxIsGoingOnWorking() => StaThread.Run(() =>
    {
        var ed = new TextEditor { Text = "one two" };
        var findBox = new TextBox();

        Assert.NotEqual(MainWindow.WorkPlaceOf(ed.TextArea, ed, 0), MainWindow.WorkPlaceOf(findBox, ed, 0));
    });

    [Fact]
    public void AClickIntoTheTextWhereTheCaretIsIsGoingOnWorking() => StaThread.Run(() =>
    {
        var ed = new TextEditor { Text = "one two" };

        Assert.NotEqual(MainWindow.WorkPlaceOf(ed.TextArea, ed, 0), MainWindow.WorkPlaceOf(ed.TextArea, ed, 1));
    });

    [Fact]
    public void TypingInAFindBoxThatHadTheKeyboardIsCounted() => StaThread.Run(() =>
    {
        var findBox = new TextBox();
        var replaceBox = new TextBox();
        var window = new StackPanel { Children = { new StackPanel { Children = { findBox, replaceBox } } } };
        int input = 0;
        MainWindow.CountTextInput(window, () => input++);

        findBox.Text = "new word";
        replaceBox.Text = "other";

        Assert.Equal(2, input);
    });

    [Fact]
    public void AClickIntoTheTextOrABoxIsAClickIntoAText() => StaThread.Run(() =>
    {
        var ed = new TextEditor();
        var findBox = new TextBox();
        new StackPanel { Children = { ed, findBox } };

        Assert.True(MainWindow.IsInText(ed.TextArea));
        Assert.True(MainWindow.IsInText(findBox));
    });

    [Fact]
    public void AClickOnTheResultsOrTheWindowIsNoClickIntoAText() => StaThread.Run(() =>
    {
        var header = new TextBlock();
        var list = new ListBox();
        var button = new Button();
        new StackPanel { Children = { header, list, button } };

        Assert.False(MainWindow.IsInText(header));
        Assert.False(MainWindow.IsInText(list));
        Assert.False(MainWindow.IsInText(button));
        Assert.False(MainWindow.IsInText(null));
    });
}

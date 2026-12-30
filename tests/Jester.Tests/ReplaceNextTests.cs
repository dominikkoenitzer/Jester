using ICSharpCode.AvalonEdit;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Replace overwrites the selection only when it is the search text, and then selects the next match. Other text the
/// person has selected stays as it is.
/// </summary>
public class ReplaceNextTests
{
    private static TextEditor Editor(string text, int start, int length)
    {
        var ed = new TextEditor { Text = text };
        ed.Select(start, length);
        return ed;
    }

    [Fact]
    public void OtherSelectedTextStaysAndTheNextMatchIsSelected() => StaThread.Run(() =>
    {
        var ed = Editor("cat dog cat", 4, 3);

        Assert.Equal(8, MainWindow.ReplaceNextIn(ed, "cat", "cow", false, true, true));

        Assert.Equal("cat dog cat", ed.Text);
        Assert.Equal((8, 3), (ed.SelectionStart, ed.SelectionLength));
    });

    [Fact]
    public void ASelectedMatchIsReplacedAndTheOneAfterItSelected() => StaThread.Run(() =>
    {
        var ed = Editor("Cat dog cat", 0, 3);

        Assert.Equal(8, MainWindow.ReplaceNextIn(ed, "cat", "cow", false, true, true));

        Assert.Equal("cow dog cat", ed.Text);
        Assert.Equal((8, 3), (ed.SelectionStart, ed.SelectionLength));
    });

    [Fact]
    public void WithMatchCaseAMatchOfOtherCaseStays() => StaThread.Run(() =>
    {
        var ed = Editor("Cat dog cat", 0, 3);

        Assert.Equal(8, MainWindow.ReplaceNextIn(ed, "cat", "cow", true, true, true));

        Assert.Equal("Cat dog cat", ed.Text);
        Assert.Equal((8, 3), (ed.SelectionStart, ed.SelectionLength));
    });

    [Fact]
    public void ReplacingTwiceTakesTheTwoMatchesInTurn() => StaThread.Run(() =>
    {
        var ed = Editor("cat, dog, cat", 0, 3);

        Assert.Equal(10, MainWindow.ReplaceNextIn(ed, "cat", "cow", false, true, true));
        Assert.Equal(-1, MainWindow.ReplaceNextIn(ed, "cat", "cow", false, true, true));

        Assert.Equal("cow, dog, cow", ed.Text);
        Assert.Equal((10, 3), (ed.SelectionStart, ed.SelectionLength));
    });

    [Fact]
    public void SearchingUpReplacesTheMatchAndSelectsTheOneBefore() => StaThread.Run(() =>
    {
        var ed = Editor("cat dog cat", 8, 3);

        Assert.Equal(0, MainWindow.ReplaceNextIn(ed, "cat", "kitten", false, true, false));

        Assert.Equal("cat dog kitten", ed.Text);
        Assert.Equal((0, 3), (ed.SelectionStart, ed.SelectionLength));
    });
}

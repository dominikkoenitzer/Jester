using Xunit;

namespace Jester.Tests;

/// <summary>
/// Save All tries every unsaved tab once, goes on past one that is not saved, and names those left
/// unsaved in one sentence at the end; it says nothing when all are saved.
/// </summary>
public class SaveAllTests
{
    [Fact]
    public void OneThatFailsInTheMiddleDoesNotStopTheOthers() => StaThread.Run(() =>
    {
        var a = Tab("a.txt");
        var b = Tab("b.txt");
        var c = Tab("c.txt");
        var tried = new List<DocumentTab>();

        var left = MainWindow.SaveEach([a, b, c], tab =>
        {
            tried.Add(tab);
            if (ReferenceEquals(tab, b))
                return false;
            tab.IsDirty = false;
            return true;
        });

        Assert.Equal([a, b, c], tried);
        Assert.Equal([b], left);
        Assert.Equal("b.txt is not saved.", MainWindow.UnsavedMessage(left.Select(t => t.Name).ToList()));
    });

    [Fact]
    public void ACancelledSaveAsLeavesThatTabNamed() => StaThread.Run(() =>
    {
        var untitled = new DocumentTab { IsDirty = true };
        var saved = Tab("a.txt");
        var other = Tab("b.txt");

        // The Save As of the untitled tab is cancelled, and the save of b.txt fails.
        var left = MainWindow.SaveEach([untitled, saved, other], tab =>
        {
            if (!ReferenceEquals(tab, saved))
                return false;
            tab.IsDirty = false;
            return true;
        });

        Assert.Equal([untitled, other], left);
        Assert.Equal($"{untitled.Name} and b.txt are not saved.", MainWindow.UnsavedMessage(left.Select(t => t.Name).ToList()));
    });

    [Fact]
    public void NoneFailsAndNothingIsSaid() => StaThread.Run(() =>
    {
        var clean = new DocumentTab { FilePath = "c.txt" };
        var tried = new List<DocumentTab>();

        var left = MainWindow.SaveEach([Tab("a.txt"), clean, Tab("b.txt")], tab =>
        {
            tried.Add(tab);
            tab.IsDirty = false;
            return true;
        });

        Assert.Empty(left);
        Assert.DoesNotContain(clean, tried);
        Assert.Null(MainWindow.UnsavedMessage([]));
    });

    [Fact]
    public void ATabWhoseTextAReloadMovedIsNamedByTheNewTab() => StaThread.Run(() =>
    {
        var a = Tab("a.txt");
        var docs = new List<DocumentTab> { a, Tab("b.txt") };
        DocumentTab? moved = null;

        var left = MainWindow.SaveEach(docs, tab =>
        {
            if (!ReferenceEquals(tab, a))
            {
                tab.IsDirty = false;
                return true;
            }
            // As the question about a changed file answered with No does: the text moves to a new tab, the file is read again.
            moved = new DocumentTab { IsDirty = true };
            docs.Insert(1, moved);
            a.IsDirty = false;
            return false;
        });

        Assert.Equal([moved!], left);
        Assert.Equal($"{moved!.Name} is not saved.", MainWindow.UnsavedMessage(left.Select(t => t.Name).ToList()));
    });

    [Fact]
    public void AQuestionAboutABackgroundTabLeavesTheTabThatWasInFrontInFront() => StaThread.Run(() =>
    {
        var a = Tab("a.txt");
        var b = Tab("b.txt");
        var c = Tab("c.txt");
        var docs = new List<DocumentTab> { a, b, c };
        DocumentTab? front = a;

        // As the question about a file another program changed does: its tab comes to the front, whatever the answer.
        var left = MainWindow.SaveAllIn(docs, front, tab =>
        {
            if (!ReferenceEquals(tab, a))
                front = tab;
            tab.IsDirty = ReferenceEquals(tab, c);
            return !tab.IsDirty;
        }, tab => front = tab);

        Assert.Same(a, front);
        Assert.Equal([c], left);
    });

    [Fact]
    public void ATabThatWentWhileSavingIsNotBroughtToTheFront() => StaThread.Run(() =>
    {
        var a = new DocumentTab { FilePath = "a.txt" };
        var b = Tab("b.txt");
        var docs = new List<DocumentTab> { a, b };
        DocumentTab? front = a;

        // Saving b over the file of a closes a, as a save over another tab's file does.
        MainWindow.SaveAllIn(docs, front, tab =>
        {
            front = tab;
            docs.Remove(a);
            tab.IsDirty = false;
            return true;
        }, tab => front = tab);

        Assert.Same(b, front);
    });

    [Fact]
    public void SeveralNamesMakeOneSentence()
    {
        Assert.Equal("a.txt, b.txt and Untitled 2 are not saved.", MainWindow.UnsavedMessage(["a.txt", "b.txt", "Untitled 2"]));
    }

    private static DocumentTab Tab(string path) => new() { FilePath = path, IsDirty = true };
}

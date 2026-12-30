using Xunit;

namespace Jester.Tests;

/// <summary>
/// The questions about files another program changed bring each tab to the front while it is asked about, and the
/// tab that was in front before is in front again once they are answered, so typing goes on in the file it was in.
/// </summary>
public class FrontTabTests
{
    [Fact]
    public void AfterAQuestionAboutABackgroundTabTheTabThatWasInFrontIsInFrontAgain()
    {
        object a = "a.txt", b = "b.txt";
        var docs = new List<object> { a, b };
        object? front = a;
        var asked = new List<object?>();

        MainWindow.AskInFront(docs, [b], front, tab => front = tab, _ => asked.Add(front));

        Assert.Equal([b], asked);
        Assert.Same(a, front);
    }

    [Fact]
    public void AfterSeveralQuestionsAnsweredEitherWayTheTabThatWasInFrontIsInFrontAgain()
    {
        object a = "a.txt", b = "b.txt", c = "c.txt", d = "d.txt";
        var docs = new List<object> { a, b, c, d };
        object? front = c;
        var asked = new List<object?>();

        // A yes to b reloads it, which brings it to the front again; a no to d leaves it as it is.
        MainWindow.AskInFront(docs, [b, d], front, tab => front = tab, tab =>
        {
            asked.Add(front);
            if (ReferenceEquals(tab, b))
                front = b;
        });

        Assert.Equal([b, d], asked);
        Assert.Same(c, front);
    }

    [Fact]
    public void AQuestionAboutTheTabInFrontLeavesItInFront()
    {
        object a = "a.txt", b = "b.txt";
        var docs = new List<object> { a, b };
        object? front = b;

        MainWindow.AskInFront(docs, [a, b], front, tab => front = tab, _ => { });

        Assert.Same(b, front);
    }

    [Fact]
    public void ATabThatIsNoLongerOpenIsNeitherAskedAboutNorBroughtToTheFront()
    {
        object a = "a.txt", b = "b.txt", c = "c.txt";
        var docs = new List<object> { a, b, c };
        object? front = a;
        var asked = new List<object>();

        MainWindow.AskInFront(docs, [b, c], front, tab => front = tab, tab =>
        {
            asked.Add(tab);
            docs.Remove(a);
            docs.Remove(c);
        });

        Assert.Equal([b], asked);
        Assert.Same(b, front);
    }
}

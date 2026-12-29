using Xunit;

namespace Jester.Tests;

/// <summary>Pins which texts a start takes from the older whole files of a session id beside its newest one.</summary>
public class SessionTakenTests
{
    private static readonly Dictionary<string, SessionSnapshot> NoneWon = new();

    [Fact]
    public void ANewestFileThatLeftNothingOutTakesNothing()
    {
        var winner = Snapshot(leftOut: [], "kept");

        var taken = SessionStore.Taken(winner, [Snapshot(null, "older text")], NoneWon);

        Assert.Empty(taken);
    }

    [Fact]
    public void ATextTheNewestFileLeftOutComesBackFromAnOlderFile()
    {
        var winner = Snapshot(leftOut: [new LeftOutTab { Path = null }], "kept");

        var taken = SessionStore.Taken(winner, [Snapshot(null, "kept", "left out")], NoneWon);

        Assert.Equal(new[] { "left out" }, taken.Select(t => t.Text));
    }

    [Fact]
    public void AnOlderSessionWithoutTheListOfLeftOutTabsGivesBackEveryOtherText()
    {
        var winner = Snapshot(leftOut: null, "kept");

        var taken = SessionStore.Taken(winner, [Snapshot(null, "a"), Snapshot(null, "b", "kept")], NoneWon);

        Assert.Equal(new[] { "a", "b" }, taken.Select(t => t.Text));
    }

    [Fact]
    public void ATextInTwoOlderFilesComesBackOnce()
    {
        var winner = Snapshot(leftOut: [new LeftOutTab()], "kept");

        var taken = SessionStore.Taken(winner, [Snapshot(null, "twice"), Snapshot(null, "twice")], NoneWon);

        Assert.Single(taken);
    }

    [Fact]
    public void ATextWholeInItsOwnFileIsNotTakenAgain()
    {
        var winner = Snapshot(leftOut: [new LeftOutTab { Path = @"C:\notes\big.txt", Own = "own1" }], "kept");
        var won = new Dictionary<string, SessionSnapshot> { ["own1"] = Snapshot(null, "big text") };

        var taken = SessionStore.Taken(winner, [Snapshot(null, "big text", "other")], won);

        Assert.Equal(new[] { "other" }, taken.Select(t => t.Text));
    }

    [Fact]
    public void AnOwnFileThatWasNotReadWholeDoesNotKeepItsTextFromComingBack()
    {
        var winner = Snapshot(leftOut: [new LeftOutTab { Path = @"C:\notes\big.txt", Own = "own1" }], "kept");

        var taken = SessionStore.Taken(winner, [Snapshot(null, "big text")], NoneWon);

        Assert.Equal(new[] { "big text" }, taken.Select(t => t.Text));
    }

    [Fact]
    public void ASavedFileWithoutTextIsNeverTaken()
    {
        var winner = Snapshot(leftOut: [new LeftOutTab()], "kept");
        var older = Snapshot(null);
        older.Tabs.Add(new SessionTab { Path = @"C:\notes\saved.txt", Text = null });

        var taken = SessionStore.Taken(winner, [older], NoneWon);

        Assert.Empty(taken);
    }

    private static SessionSnapshot Snapshot(List<LeftOutTab>? leftOut, params string[] texts) => new()
    {
        LeftOut = leftOut,
        Tabs = texts.Select(text => new SessionTab { Text = text }).ToList(),
    };
}

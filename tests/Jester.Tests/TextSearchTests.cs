using ICSharpCode.AvalonEdit.Document;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Find and replace. The cases that matter are the boundaries: where a scan
/// starts, whether it wraps, and whether a replacement can match itself.
/// </summary>
public class TextSearchTests
{
    private const string Haystack = "the cat sat on the mat";

    // ---------------------------------------------------------------- forwards

    [Fact]
    public void FindsTheFirstMatchFromTheStart()
    {
        Assert.Equal(0, TextSearch.FindNext(Haystack, "the", 0, true, true, false));
    }

    [Fact]
    public void ResumesAfterTheGivenPosition()
    {
        // "the" appears at 0 and 15. Starting past the first must reach the second.
        Assert.Equal(15, TextSearch.FindNext(Haystack, "the", 3, true, true, false));
    }

    [Fact]
    public void ReturnsMinusOneWhenNothingFollowsAndWrapIsOff()
    {
        Assert.Equal(-1, TextSearch.FindNext(Haystack, "the", 16, true, true, false));
    }

    [Fact]
    public void WrapsToTheTopWhenNothingFollows()
    {
        Assert.Equal(0, TextSearch.FindNext(Haystack, "the", 16, true, true, true));
    }

    [Fact]
    public void RepeatedForwardSearchesCycleThroughEveryMatch()
    {
        // What pressing F3 repeatedly actually does.
        const string term = "the";
        var hits = new List<int>();
        int at = 0;
        for (int i = 0; i < 4; i++)
        {
            int found = TextSearch.FindNext(Haystack, term, at, true, true, true);
            hits.Add(found);
            at = found + term.Length;
        }

        Assert.Equal(new[] { 0, 15, 0, 15 }, hits);
    }

    // --------------------------------------------------------------- backwards

    [Fact]
    public void FindsThePrecedingMatch()
    {
        Assert.Equal(0, TextSearch.FindNext(Haystack, "the", 14, false, true, false));
    }

    [Fact]
    public void ACaretAtTheVeryStartHasNothingBehindIt()
    {
        Assert.Equal(-1, TextSearch.FindNext(Haystack, "the", -1, false, true, false));
    }

    [Fact]
    public void WrapsToTheBottomSearchingBackwards()
    {
        Assert.Equal(15, TextSearch.FindNext(Haystack, "the", -1, false, true, true));
    }

    [Fact]
    public void BackwardsFromPastTheEndIsClampedRatherThanThrowing()
    {
        // The caller passes SelectionStart - 1, and a stale selection can point
        // beyond a shortened document.
        Assert.Equal(15, TextSearch.FindNext(Haystack, "the", 9999, false, true, false));
    }

    // ------------------------------------------------------------------ casing

    [Theory]
    [InlineData(true, -1)]
    [InlineData(false, 0)]
    public void MatchCaseIsHonoured(bool matchCase, int expected)
    {
        Assert.Equal(expected, TextSearch.FindNext(Haystack, "THE", 0, true, matchCase, false));
    }

    // ------------------------------------------------------------------- edges

    [Theory]
    [InlineData("", "x")]
    [InlineData("some text", "")]
    [InlineData("", "")]
    public void EmptyInputsFindNothing(string text, string search)
    {
        Assert.Equal(-1, TextSearch.FindNext(text, search, 0, true, true, true));
        Assert.Equal(-1, TextSearch.FindNext(text, search, 0, false, true, true));
    }

    [Fact]
    public void ATermLongerThanTheTextFindsNothing()
    {
        Assert.Equal(-1, TextSearch.FindNext("ab", "abcdef", 0, true, true, true));
    }

    [Fact]
    public void AMatchAtTheVeryEndIsFound()
    {
        Assert.Equal(19, TextSearch.FindNext(Haystack, "mat", 0, true, true, false));
    }

    // ----------------------------------------------------------- replace all

    [Fact]
    public void ReplacesEveryOccurrence()
    {
        var (text, count) = TextSearch.ReplaceAll(Haystack, "the", "a", true);
        Assert.Equal("a cat sat on a mat", text);
        Assert.Equal(2, count);
    }

    [Fact]
    public void ReportsZeroAndLeavesTheTextAloneWhenNothingMatches()
    {
        var (text, count) = TextSearch.ReplaceAll(Haystack, "zebra", "x", true);
        Assert.Equal(Haystack, text);
        Assert.Equal(0, count);
    }

    [Fact]
    public void AReplacementContainingTheSearchTermTerminates()
    {
        // The loop must advance past what was matched, not what was written,
        // or "a" -> "aa" rescans its own output forever.
        var (text, count) = TextSearch.ReplaceAll("aaa", "a", "aa", true);
        Assert.Equal("aaaaaa", text);
        Assert.Equal(3, count);
    }

    [Fact]
    public void OverlappingCandidatesAreConsumedLeftToRight()
    {
        // "aaaa" contains "aa" three times if you allow overlap, twice if you
        // do not. An editor's Replace All does not overlap.
        var (text, count) = TextSearch.ReplaceAll("aaaa", "aa", "b", true);
        Assert.Equal("bb", text);
        Assert.Equal(2, count);
    }

    [Fact]
    public void AnEmptyReplacementDeletes()
    {
        var (text, count) = TextSearch.ReplaceAll(Haystack, "the ", "", true);
        Assert.Equal("cat sat on mat", text);
        Assert.Equal(2, count);
    }

    [Fact]
    public void ReplaceAllHonoursMatchCase()
    {
        var sensitive = TextSearch.ReplaceAll("Cat cat CAT", "cat", "dog", true);
        Assert.Equal("Cat dog CAT", sensitive.Text);
        Assert.Equal(1, sensitive.Count);

        var insensitive = TextSearch.ReplaceAll("Cat cat CAT", "cat", "dog", false);
        Assert.Equal("dog dog dog", insensitive.Text);
        Assert.Equal(3, insensitive.Count);
    }

    [Fact]
    public void ReplaceAllPreservesEverythingElseIncludingNewlines()
    {
        const string source = "line one\r\nline two\r\nline three";
        var (text, count) = TextSearch.ReplaceAll(source, "line", "row", true);
        Assert.Equal("row one\r\nrow two\r\nrow three", text);
        Assert.Equal(3, count);
    }

    [Theory]
    [InlineData("", "x", "y")]
    [InlineData("some text", "", "y")]
    public void ReplaceAllWithEmptyInputsIsANoOp(string text, string search, string replace)
    {
        var result = TextSearch.ReplaceAll(text, search, replace, true);
        Assert.Equal(text, result.Text);
        Assert.Equal(0, result.Count);
    }

    [Fact]
    public void BackwardsFromJustAfterAOneCharacterMatchAtTheStartFindsIt()
    {
        // The caret sits after "a" at index 0, so the caller passes 0.
        Assert.Equal(0, TextSearch.FindNext("ab", "a", 0, false, true, false));
    }

    [Fact]
    public void ReplaceAllIgnoresCaseOrdinallyAndSoKeepsCharactersACultureWouldSkip()
    {
        // A culture comparison skips the soft hyphen and matches three characters, while the replacement removes only two.
        Assert.Equal(("a\u00ADbc", 0), TextSearch.ReplaceAll("a\u00ADbc", "ab", "X", matchCase: false));
    }

    // ------------------------------------------------------ replace all, redo

    [Theory]
    [InlineData(8, 10)]  // At the start of "two", between two matches.
    [InlineData(5, 9)]   // Inside the first match: after what took its place.
    [InlineData(28, 34)] // In "four", after the last match.
    public void ReplaceAllKeepsTheCaretInItsPlaceAndRedoToo(int start, int after)
    {
        const string source = "one cat\ntwo cat\nthree cat\nfour";
        var document = new TextDocument(source);
        int caret = start;
        // The editor's caret follows a change this way; Undo puts it back where it was before the edit.
        document.Changed += (_, e) => caret = e.GetNewOffset(caret, AnchorMovementType.Default);

        Assert.Equal(3, MainWindow.ReplaceAllIn(document, "cat", "tiger", false, caret, out int moved));
        Assert.Equal("one tiger\ntwo tiger\nthree tiger\nfour", document.Text);
        Assert.Equal(after, moved);

        document.UndoStack.Undo();
        Assert.Equal(source, document.Text);

        caret = start;
        document.UndoStack.Redo();
        Assert.Equal("one tiger\ntwo tiger\nthree tiger\nfour", document.Text);
        Assert.Equal(after, caret);
    }
}

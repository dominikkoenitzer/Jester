using System.IO;
using Xunit;

namespace Jester.Tests;

/// <summary>Each Open Recent entry shows the file's own name, and its number is the key that opens it.</summary>
public class RecentMenuTests
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "my_notes & more");

    // What a header shows and its key, as WPF's AccessText reads it: the first single _ marks the key, __ shows as _.
    private static (string Shown, char? Key) AsTheMenuShowsIt(string header)
    {
        int marker = -1;
        for (int i = 0; i < header.Length - 1; i++)
        {
            if (header[i] != '_')
                continue;
            if (header[i + 1] != '_')
            {
                marker = i;
                break;
            }
            i++;
        }
        string shown = marker >= 0 ? header.Remove(marker, 1) : header;
        return (shown.Replace("__", "_"), marker >= 0 ? header[marker + 1] : null);
    }

    [Theory]
    [InlineData("__init__.py")]
    [InlineData("my_notes_v2.txt")]
    [InlineData("a___b.txt")]
    [InlineData("_draft.txt")]
    [InlineData("Q&A notes.txt")]
    public void AnEntryShowsTheNameAsItIs(string name)
    {
        var (shown, key) = AsTheMenuShowsIt(MainWindow.RecentHeader(1, Path.Combine(Folder, name)));

        Assert.Equal("1 " + name, shown);
        Assert.Equal('1', key);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    public void EachEntryHasItsOwnNumberAsItsKey(int count)
    {
        var entries = Enumerable.Range(1, count)
            .Select(n => AsTheMenuShowsIt(MainWindow.RecentHeader(n, Path.Combine(Folder, $"note_{n}.txt"))))
            .ToList();

        for (int n = 1; n <= count; n++)
        {
            Assert.Equal($"{n} note_{n}.txt", entries[n - 1].Shown);
            Assert.Equal((char)('0' + n % 10), entries[n - 1].Key);
        }
        Assert.Equal(count, entries.Select(entry => entry.Key).Distinct().Count());
    }

    [Fact]
    public void AnEntryPastTheTenthFromAHandEditedListTakesNoKey()
    {
        var (shown, key) = AsTheMenuShowsIt(MainWindow.RecentHeader(11, Path.Combine(Folder, "note_11.txt")));

        Assert.Equal("11 note_11.txt", shown);
        Assert.Null(key);
    }
}

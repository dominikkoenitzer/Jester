using System.Text;

namespace Jester;

/// <summary>
/// The find/replace text arithmetic, with no editor attached.
///
/// The tricky parts of searching are the same whether the text came from an
/// open tab or a file on disk: where a backwards scan starts, when a wrap is
/// allowed, and how far to advance so a replacement containing the search term
/// cannot match itself. Keeping them here means one implementation with tests
/// over it, instead of a copy buried in each caller.
/// </summary>
internal static class TextSearch
{
    /// <summary>
    /// Index of the next match, or -1 if there is none.
    /// </summary>
    /// <param name="text">Text to search.</param>
    /// <param name="search">Term to look for.</param>
    /// <param name="from">
    /// Where to search from. Going down this is the first index that may match;
    /// going up it is the highest index a match may start at.
    /// </param>
    /// <param name="searchDown">Search forwards when true, backwards when false.</param>
    /// <param name="matchCase">Ordinal comparison when true, case-insensitive when false.</param>
    /// <param name="wrapAround">Continue from the other end when the first scan finds nothing.</param>
    public static int FindNext(
        string text,
        string search,
        int from,
        bool searchDown,
        bool matchCase,
        bool wrapAround)
    {
        if (string.IsNullOrEmpty(search) || string.IsNullOrEmpty(text))
            return -1;

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        if (searchDown)
        {
            int start = Math.Clamp(from, 0, text.Length);
            int index = text.IndexOf(search, start, comparison);
            if (index < 0 && wrapAround)
                index = text.IndexOf(search, 0, comparison);
            return index;
        }

        // Backwards. A negative start means the caret sits at the very beginning,
        // so there is nothing behind it to find.
        int back = Math.Min(from, text.Length - 1);
        int found = back >= 0 ? text.LastIndexOf(search, back, comparison) : -1;
        if (found < 0 && wrapAround)
            found = text.LastIndexOf(search, text.Length - 1, comparison);
        return found;
    }

    /// <summary>Whether the selected text is the search term, so that Replace may overwrite it.</summary>
    public static bool IsMatch(string selected, string search, bool matchCase) =>
        string.Equals(selected, search, matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Replaces every occurrence of <paramref name="search"/>.
    /// </summary>
    /// <param name="starts">When given, receives where each match started in the old text.</param>
    /// <returns>The rewritten text and how many replacements were made.</returns>
    public static (string Text, int Count) ReplaceAll(
        string text,
        string search,
        string replace,
        bool matchCase,
        List<int>? starts = null)
    {
        if (string.IsNullOrEmpty(search) || string.IsNullOrEmpty(text))
            return (text, 0);

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var builder = new StringBuilder(text.Length);
        int index = 0, count = 0;

        while (true)
        {
            int found = text.IndexOf(search, index, comparison);
            if (found < 0)
            {
                builder.Append(text, index, text.Length - index);
                break;
            }

            builder.Append(text, index, found - index);
            builder.Append(replace);
            starts?.Add(found);
            // Skip past what was matched, not what was written: replacing "a"
            // with "aa" would otherwise rescan its own output forever.
            index = found + search.Length;
            count++;
        }

        return count > 0 ? (builder.ToString(), count) : (text, 0);
    }

    /// <summary>How many lines above or below its line a moved hit is looked for; one further away is not where the person chose.</summary>
    public const int HitReach = 100;

    /// <summary>Where the hit found at a 1-based line and column is in a changed text: on the nearest line holding it within <see cref="HitReach"/>, else only a caret.</summary>
    public static (int Start, int Length) LocateHit(string text, int line, int column, string hit)
    {
        // Each line's start and end, its break left out; a break is LF, CRLF or a CR alone, as the search read them.
        var starts = new List<int> { 0 };
        var ends = new List<int>();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                ends.Add(i > 0 && text[i] == '\n' && text[i - 1] == '\r' ? i - 1 : i);
                starts.Add(i + 1);
            }
        }
        ends.Add(text.Length);

        int at = Math.Clamp(line - 1, 0, starts.Count - 1);
        int caret = line - 1 < starts.Count ? Math.Min(starts[at] + Math.Max(0, column - 1), ends[at]) : text.Length;
        if (hit.Length == 0)
            return (caret, 0);

        for (int distance = 0; distance <= HitReach && distance < starts.Count; distance++)
        {
            int best = -1;
            for (int side = 0; side < (distance == 0 ? 1 : 2); side++)
            {
                int near = side == 0 ? at - distance : at + distance;
                if (near < 0 || near >= starts.Count)
                    continue;
                for (int found = text.IndexOf(hit, starts[near], ends[near] - starts[near], StringComparison.Ordinal);
                     found >= 0;
                     found = found + 1 < ends[near] ? text.IndexOf(hit, found + 1, ends[near] - found - 1, StringComparison.Ordinal) : -1)
                {
                    if (best < 0 || Math.Abs(found - caret) < Math.Abs(best - caret))
                        best = found;
                }
            }
            if (best >= 0)
                return (best, hit.Length);
        }
        return (caret, 0);
    }
}

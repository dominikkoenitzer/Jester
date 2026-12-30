using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// What the download page promises, held against what Jester does: page.json holds the words, index.html is built from it.
/// </summary>
public class HelpPageTests
{
    [Fact]
    public void TheAnswerAboutUnsavedTabsSaysClosingTheWindowAsksAboutTextItCannotKeep()
    {
        // Window_Closing asks through ConfirmNotKept about every tab the session could not keep, as files.md says.
        string answer = Faq("What happens to unsaved tabs if I close Jester or it crashes?");

        Assert.DoesNotContain("never ask", answer, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("asks only about text it cannot keep", answer, StringComparison.Ordinal);
        Assert.Contains(answer, BuiltPage());
    }

    private static string Faq(string question)
    {
        using var page = JsonDocument.Parse(File.ReadAllText(SitePath("page.json")));
        var entry = page.RootElement.GetProperty("faq").EnumerateArray().Single(f => f.GetProperty("q").GetString() == question);
        return string.Join(" ", entry.GetProperty("a").EnumerateArray().Select(a => a.GetString()));
    }

    // The text of index.html with its markup and entities taken out.
    private static string BuiltPage() =>
        WebUtility.HtmlDecode(Regex.Replace(File.ReadAllText(SitePath("index.html")), "<[^>]+>", ""));

    private static string SitePath(string name)
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Jester.sln")))
            dir = Path.GetDirectoryName(dir)!;
        return Path.Combine(dir, "site", name);
    }
}

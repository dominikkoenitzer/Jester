using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// The skill's command for reading unsaved text without starting Jester, held against the files a session leaves
/// behind: each file that holds an unsaved text is read by the command or named beside it.
/// </summary>
public class SkillCommandTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void EveryFileACrashLeavesWithUnsavedTextIsReadOrNamedBesideTheCommand()
    {
        var crash = new CrashBeforeMove();
        using (var store = new SessionStore(_dir, crash))
        {
            Assert.True(store.Write(Session("older text"), store.NextSequence()));
            crash.Crashed = true;
            Assert.False(store.Write(Session("newest text"), store.NextSequence()));
        }
        CutFile("text of a damaged session", Guid.NewGuid().ToString("N") + ".json");
        // Two cut files of one id: the second cannot take the name <id>.json.unreadable as well.
        string id = Guid.NewGuid().ToString("N");
        CutFile("damaged session, its first file", id + ".json");
        CutFile("damaged session, its temp file", id + ".json." + Guid.NewGuid().ToString("N") + ".tmp");
        using (var next = new SessionStore(_dir))
            next.ClaimOrphans();

        string section = CommandSection();
        var globs = Regex.Matches(section, @"sessions\\([^""\s]+)""").Select(m => Glob(m.Groups[1].Value)).ToList();
        Assert.NotEmpty(globs);
        var holding = Directory.GetFiles(_dir).Where(f => HoldsText(f, "newest text") || HoldsText(f, "damaged session")).ToList();
        Assert.Contains(holding, f => f.EndsWith(".tmp", StringComparison.Ordinal));
        Assert.Contains(holding, f => f.EndsWith(".unreadable", StringComparison.Ordinal));
        Assert.Contains(holding, f => f.EndsWith(".tmp.unreadable", StringComparison.Ordinal));
        foreach (string file in holding)
        {
            string name = Path.GetFileName(file);
            string documented = name.EndsWith(".tmp", StringComparison.Ordinal) ? "<id>.json.<random>.tmp"
                : name.EndsWith(".unreadable", StringComparison.Ordinal) ? ".unreadable" : "<id>.json";
            Assert.True(globs.Any(g => g.IsMatch(name)) || section.Contains('`' + documented + '`', StringComparison.Ordinal),
                $"{name} holds unsaved text, but the command does not read it and the text beside it does not name {documented}.");
        }
    }

    // From the command's introduction to the next part of files.md.
    private static string CommandSection()
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Jester.sln")))
            dir = Path.GetDirectoryName(dir)!;
        string doc = File.ReadAllText(Path.Combine(dir, "site", "skill", "jester", "references", "files.md"));
        int start = doc.IndexOf("To read unsaved text without starting Jester", StringComparison.Ordinal);
        Assert.True(start >= 0);
        return doc[start..doc.IndexOf("## crash.log", start, StringComparison.Ordinal)];
    }

    // A PowerShell wildcard, matched as Windows matches names: whole and without case.
    private static Regex Glob(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase);

    private static bool HoldsText(string file, string text) =>
        Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(text, StringComparison.Ordinal);

    // A session file whose end was lost, cut just after its text.
    private void CutFile(string text, string name)
    {
        byte[] whole = JsonSerializer.SerializeToUtf8Bytes(Session(text));
        int end = Encoding.UTF8.GetString(whole).IndexOf(text, StringComparison.Ordinal) + text.Length;
        File.WriteAllBytes(Path.Combine(_dir, name), whole[..end]);
    }

    private static SessionSnapshot Session(string text) => new() { SavedUtc = DateTime.UtcNow, Tabs = { new SessionTab { Text = text } } };

    /// <summary>A process that ends after its temp file is written and before the move puts it in place.</summary>
    private sealed class CrashBeforeMove : FileOps
    {
        public bool Crashed { get; set; }

        public override void Move(string source, string target, bool overwrite)
        {
            if (Crashed)
                throw new IOException("The process ended.");
            base.Move(source, target, overwrite);
        }

        public override void Delete(string path)
        {
            if (Crashed && path.EndsWith(".tmp", StringComparison.Ordinal))
                throw new IOException("The process ended.");
            base.Delete(path);
        }
    }
}

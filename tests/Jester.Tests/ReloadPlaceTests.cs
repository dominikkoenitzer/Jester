using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A file read again after another program changed it keeps the caret on its line and column where they still
/// exist, so somebody reading or editing far down in it is not thrown back to the first line.
/// </summary>
public class ReloadPlaceTests : IDisposable
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public ReloadPlaceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void AReloadKeepsTheCaretOnItsLineAndColumn() => StaThread.Run(() =>
    {
        string path = Write(Lines(80));
        var (docs, tab) = Opened(path);
        tab.Editor.CaretOffset = tab.View.Lines.StartOf(60) + 4;

        File.WriteAllText(path, Lines(80) + "one more line\r\n", Utf8);
        Reload(docs, tab, path);

        Assert.Equal((60, 5), tab.View.Lines.PositionOf(tab.Editor.CaretOffset));
        Assert.Single(docs);
    });

    [Fact]
    public void AFileThatGotShorterPutsTheCaretOnItsLastLine() => StaThread.Run(() =>
    {
        string path = Write(Lines(80));
        var (docs, tab) = Opened(path);
        tab.Editor.CaretOffset = tab.View.Lines.StartOf(60) + 4;

        File.WriteAllText(path, Lines(10).TrimEnd() + " and the end", Utf8);
        Reload(docs, tab, path);

        Assert.Equal((10, 5), tab.View.Lines.PositionOf(tab.Editor.CaretOffset));
    });

    [Fact]
    public void ATabWithUnsavedTextKeepsTheCaretOnItsLineAndItsTextGoesToANewTab() => StaThread.Run(() =>
    {
        string path = Write(Lines(80));
        var (docs, tab) = Opened(path);
        tab.Editor.Document.Insert(0, "mine ");
        tab.IsDirty = true;
        tab.Editor.CaretOffset = tab.View.Lines.StartOf(30) + 2;

        File.WriteAllText(path, "theirs\r\n" + Lines(80), Utf8);
        Reload(docs, tab, path);

        Assert.Equal((30, 3), tab.View.Lines.PositionOf(tab.Editor.CaretOffset));
        Assert.Equal(2, docs.Count);
        Assert.StartsWith("mine line 1", docs[1].Editor.Text);
    });

    [Fact]
    public void TwoReloadsInARowKeepTheCaretWhereItWas() => StaThread.Run(() =>
    {
        string path = Write(Lines(80));
        var (docs, tab) = Opened(path);
        tab.Editor.CaretOffset = tab.View.Lines.StartOf(45) + 7;

        File.WriteAllText(path, Lines(90), Utf8);
        Reload(docs, tab, path);
        File.WriteAllText(path, Lines(70), Utf8);
        Reload(docs, tab, path);

        Assert.Equal((45, 8), tab.View.Lines.PositionOf(tab.Editor.CaretOffset));
    });

    [Fact]
    public void AReopenInAnotherEncodingKeepsTheCaretOnItsLineAndColumnAndSoDoesTheNextReload() => StaThread.Run(() =>
    {
        string path = Write("Grüße\r\n" + Lines(80));
        var (docs, tab) = Opened(path);
        Assert.Equal((1, 1), tab.View.Lines.PositionOf(tab.Editor.CaretOffset));
        tab.Editor.CaretOffset = tab.View.Lines.StartOf(61) + 4;

        Reopen(tab, path, "windows-1252");

        Assert.StartsWith("GrÃ¼ÃŸe", tab.Editor.Text);
        Assert.Equal((61, 5), tab.View.Lines.PositionOf(tab.Editor.CaretOffset));

        File.WriteAllText(path, "Grüße\r\n" + Lines(80) + "one more line\r\n", Utf8);
        Reload(docs, tab, path);

        Assert.Equal((61, 5), tab.View.Lines.PositionOf(tab.Editor.CaretOffset));
    });

    [Fact]
    public void AReopenKeepsTheCaretInsideItsLineWhenTheLineGotShorter() => StaThread.Run(() =>
    {
        string path = Write("Grüße\r\n" + Lines(3));
        var (_, tab) = Opened(path);
        Reopen(tab, path, "windows-1252");
        tab.Editor.CaretOffset = tab.View.Lines.StartOf(1) + "GrÃ¼ÃŸe".Length;

        Reopen(tab, path, "utf-8");

        Assert.StartsWith("Grüße\r\n", tab.Editor.Text);
        Assert.Equal((1, 6), tab.View.Lines.PositionOf(tab.Editor.CaretOffset));
    });

    private static void Reopen(DocumentTab tab, string path, string kind)
    {
        var (text, encoding) = MainWindow.ReadFile(path, MainWindow.ReopenEncoding(kind), out byte[] hash);
        bool loading = false;
        Assert.Equal(Filled.Done, MainWindow.Reopened(tab, text, path, encoding, DiskStamp.Of(path), hash, ref loading, out _));
    }

    private static string Lines(int count) =>
        string.Concat(Enumerable.Range(1, count).Select(n => $"line {n} of the notes\r\n"));

    private string Write(string text)
    {
        string path = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(path, text, Utf8);
        return path;
    }

    private static (ObservableCollection<DocumentTab> Docs, DocumentTab Tab) Opened(string path)
    {
        var (text, encoding) = MainWindow.ReadFile(path, out byte[] hash);
        var tab = new DocumentTab();
        bool loading = false;
        Assert.Equal(Filled.Done, MainWindow.Fill(tab, text, path, encoding, DiskStamp.Of(path), hash, ref loading, out _));
        return ([tab], tab);
    }

    private static void Reload(ObservableCollection<DocumentTab> docs, DocumentTab tab, string path)
    {
        var (text, encoding) = MainWindow.ReadForReload(path, null, out byte[] hash);
        bool loading = false;
        Assert.Equal(Filled.Done, MainWindow.ReloadInto(docs, tab, path, text, encoding, null, DiskStamp.Of(path), hash,
            () => { var copy = new DocumentTab(); docs.Add(copy); return copy; }, ref loading, out _));
    }
}

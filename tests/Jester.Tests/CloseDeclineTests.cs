using System.IO;
using System.Text.Json;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A tab answered No at closing stays away, also when nothing can be written: when the write after the answers fails,
/// a session file that holds only texts that were answered for goes, one that also holds a text nobody answered for
/// stays whole, and no write that comes later brings the old text back. An answer holds until the tab is changed again.
/// </summary>
public class CloseDeclineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ATextAnsweredNoWhileNothingCanBeWrittenDoesNotComeBack() => StaThread.Run(() =>
    {
        var files = new Refusing();
        var tab = Untitled("discard me");
        using (var store = new SessionStore(_dir, files))
        {
            var answers = new CloseAnswers();
            Assert.True(Write(store, [tab], answers).Written);
            files.Refuse = true;

            Assert.True(Close(store, [tab], answers, _ => (CloseAnswer.No, CloseAsk.SaveChanges)));
        }

        Assert.DoesNotContain("discard me", Texts());
    });

    [Fact]
    public void ACancelAtTheSecondQuestionDeletesAndChangesNothing() => StaThread.Run(() =>
    {
        var files = new Refusing();
        var first = Untitled("discard me");
        var second = Untitled("keep me");
        using var store = new SessionStore(_dir, files);
        var answers = new CloseAnswers();
        Assert.True(Write(store, [first, second], answers).Written);
        byte[] before = File.ReadAllBytes(store.Path);
        files.Refuse = true;

        Assert.False(Close(store, [first, second], answers,
            tab => (ReferenceEquals(tab, first) ? CloseAnswer.No : CloseAnswer.Cancel, CloseAsk.SaveChanges)));

        Assert.Equal(before, File.ReadAllBytes(store.Path));
        Assert.Empty(answers.Declined);
    });

    [Fact]
    public void ASessionTakenOverAndNeverWrittenSinceGoesOnceItsTextIsAnsweredNo() => StaThread.Run(() =>
    {
        using (var first = new SessionStore(_dir))
            Assert.True(first.Write(Session(new SessionTab { Text = "discard me" }), first.NextSequence()));

        var files = new Refusing { Refuse = true };
        using (var second = new SessionStore(_dir, files))
        {
            var opened = Restored(second, []);
            Assert.True(Close(second, opened, new CloseAnswers(), _ => (CloseAnswer.No, CloseAsk.SaveChanges)));
        }

        Assert.DoesNotContain("discard me", Texts());
    });

    [Fact]
    public void ACarriedTextBesideTheAnsweredOneKeepsTheirSessionWhole() => StaThread.Run(() =>
    {
        using (var first = new SessionStore(_dir))
            Assert.True(first.Write(Session(new SessionTab { Text = "carried" }, new SessionTab { Text = "discard me" }), first.NextSequence()));

        var files = new Refusing { Refuse = true };
        using (var second = new SessionStore(_dir, files))
        {
            var carried = new List<SessionTab>();
            var opened = Restored(second, carried, cannotOpen: "carried");
            Assert.True(Close(second, opened, new CloseAnswers(), _ => (CloseAnswer.No, CloseAsk.SaveChanges), carried));
        }

        Assert.Contains("carried", Texts());
    });

    [Fact]
    public void WhenOnlyTheSecondWriteFailsTheTabsNotAskedAboutAreThere() => StaThread.Run(() =>
    {
        var files = new Refusing();
        var small = Untitled("small");
        var other = Untitled("other");
        var large = Untitled("far too large for it");
        var docs = new List<DocumentTab> { small, other, large };
        using (var store = new SessionStore(_dir, files, Limit(10)))
        {
            var answers = new CloseAnswers();
            var write = Write(store, docs, answers);
            Assert.Same(large, Assert.Single(write.LeftOut));
            files.Refuse = true;

            Assert.True(MainWindow.ConfirmNotKept(store, docs, 0, null, write, _ => (CloseAnswer.No, CloseAsk.SaveChanges), answers, out var again));
            Assert.False(again!.Value.Write.Written);
        }

        Assert.Equal(["other", "small"], Texts());
    });

    [Fact]
    public void AWriteThatBeginsAfterTheWindowClosedChangesNothing() => StaThread.Run(() =>
    {
        var tab = Untitled("kept");
        var store = new SessionStore(_dir);
        var answers = new CloseAnswers();
        Assert.True(Write(store, [tab], answers).Written);
        tab.Editor.Text = "discard me";
        var late = MainWindow.CaptureSession([tab], 0, null, out var keys);
        long sequence = store.NextSequence();
        store.Dispose();

        Assert.False(store.Write(late, sequence, keys).Written);

        Assert.Equal(["kept"], Texts());
    });

    [Fact]
    public void WhatIsTypedAfterTheNoIsKeptAndAskedAbout() => StaThread.Run(() =>
    {
        var files = new Refusing();
        var tab = Untitled("discard me");
        var other = Untitled("other");
        var answers = new CloseAnswers();
        using var store = new SessionStore(_dir, files);
        // As the window does.
        answers.Lapsed += store.Unanswered;
        Assert.True(Write(store, [tab, other], answers).Written);
        files.Refuse = true;
        // The end of the Windows session: every tab is asked about, and another program then stops it.
        Assert.True(Close(store, [tab, other], answers, _ => (CloseAnswer.No, CloseAsk.SaveChanges)));

        tab.Editor.Text = "typed after the no";
        files.Refuse = false;

        Assert.True(Write(store, [tab, other], answers).Written);
        Assert.Contains(Stored(store.Path), t => t.Text == "typed after the no");
        files.Refuse = true;
        var asked = new List<DocumentTab>();
        Assert.False(Close(store, [tab, other], answers, t => { asked.Add(t); return (CloseAnswer.Cancel, CloseAsk.SaveChanges); }));
        Assert.Same(tab, Assert.Single(asked));
    });

    [Fact]
    public void ANoNoLongerHoldsOnceAReloadPutsTheFilesTextInTheTab() => StaThread.Run(() =>
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(path, "theirs");
        var tab = new DocumentTab { FilePath = path, Disk = DiskStamp.Of(path) };
        tab.Editor.Text = "discard me";
        tab.IsDirty = true;
        var answers = new CloseAnswers();
        var lapsed = new List<DocumentTab>();
        answers.Lapsed += lapsed.Add;
        answers.Take(tab, CloseAnswer.No, CloseAsk.SaveChanges);

        bool loading = false;
        Assert.Equal(Filled.Done, MainWindow.Fill(tab, "theirs", path, new System.Text.UTF8Encoding(false), DiskStamp.Of(path), null, ref loading, out _));
        // The file is deleted then: the tab is unsaved again, with a text nobody answered for.
        MainWindow.TakeQuietly(tab, DiskLook.Gone, null);

        Assert.Empty(answers.Declined);
        Assert.Same(tab, Assert.Single(lapsed));
        Assert.Equal("theirs", Assert.Single(MainWindow.CaptureSession([tab], 0, null, out _, answers.Declined).Tabs).Text);
    });

    [Fact]
    public void ANoNoLongerHoldsOnceTheEncodingOfTheUnsavedTabIsChanged() => StaThread.Run(() =>
    {
        var tab = Untitled("discard me");
        var answers = new CloseAnswers();
        var lapsed = new List<DocumentTab>();
        answers.Lapsed += lapsed.Add;
        answers.Take(tab, CloseAnswer.No, CloseAsk.SaveChanges);

        Assert.True(MainWindow.SetEncoding(tab, "utf-16le"));

        Assert.Empty(answers.Declined);
        Assert.Same(tab, Assert.Single(lapsed));
        var kept = Assert.Single(MainWindow.CaptureSession([tab], 0, null, out _, answers.Declined).Tabs);
        Assert.Equal("discard me", kept.Text);
        Assert.Equal(1200, kept.CodePage);
    });

    [Fact]
    public void ANoAtTheEndOfTheWindowsSessionHoldsWhenTheWindowClosesWithADiskThatWorksAgain() => StaThread.Run(() =>
    {
        var files = new Refusing();
        var tab = Untitled("discard me");
        var answers = new CloseAnswers();
        using (var store = new SessionStore(_dir, files))
        {
            Assert.True(Write(store, [tab], answers).Written);
            files.Refuse = true;
            Assert.True(Close(store, [tab], answers, _ => (CloseAnswer.No, CloseAsk.SaveChanges)));
            files.Refuse = false;

            // Closing right after it: written, and nothing asked a second time.
            Assert.True(Close(store, [tab], answers, _ => throw new InvalidOperationException("Asked a second time.")));
        }

        Assert.DoesNotContain("discard me", Texts());
    });

    // As the window closes: the session is written, then the tabs it does not keep are asked about.
    private static bool Close(SessionStore store, List<DocumentTab> docs, CloseAnswers answers,
        Func<DocumentTab, (CloseAnswer, CloseAsk)> ask, List<SessionTab>? carried = null)
    {
        var write = Write(store, docs, answers, carried);
        return MainWindow.ConfirmNotKept(store, docs, 0, carried, write, ask, answers, out _);
    }

    private static SessionWrite Write(SessionStore store, List<DocumentTab> docs, CloseAnswers answers, List<SessionTab>? carried = null) =>
        store.Write(MainWindow.CaptureSession(docs, 0, carried, out var keys, answers.Declined), store.NextSequence(), keys);

    // The tabs of the sessions taken over, as the window restores them; a text that cannot be put in a tab is carried.
    private static List<DocumentTab> Restored(SessionStore store, List<SessionTab> carried, string? cannotOpen = null)
    {
        var opened = new List<DocumentTab>();
        var merged = SessionState.Merge(store.ClaimOrphans());
        foreach (var stored in merged.Tabs)
        {
            if (stored.Text == cannotOpen)
            {
                carried.Add(stored);
                store.Stored(stored, stored, merged.Order);
                continue;
            }
            bool loading = false;
            var tab = new DocumentTab();
            Assert.True(MainWindow.RestoreUnsaved(tab, stored, carried, ref loading));
            store.Stored(tab, stored, merged.Order);
            opened.Add(tab);
        }
        return opened;
    }

    // Every unsaved text a window that starts now would get back.
    private List<string?> Texts()
    {
        using var next = new SessionStore(_dir);
        return SessionState.Merge(next.ClaimOrphans()).Tabs.Where(t => t.Text is not null).Select(t => t.Text).Order().ToList();
    }

    private static List<SessionTab> Stored(string path) => JsonSerializer.Deserialize<SessionSnapshot>(File.ReadAllText(path))!.Tabs;

    private static SessionSnapshot Session(params SessionTab[] tabs) => new() { SavedUtc = DateTime.UtcNow, Tabs = tabs.ToList() };

    private static Func<SessionSnapshot, string> Limit(int length) => snapshot =>
        snapshot.Tabs.Any(t => t.Text?.Length > length) ? throw new ArgumentException("The JSON value is too large.") : JsonSerializer.Serialize(snapshot);

    private static DocumentTab Untitled(string text)
    {
        var tab = new DocumentTab();
        tab.Editor.Text = text;
        tab.IsDirty = true;
        return tab;
    }

    /// <summary>A disk that refuses to put a session in place once told to.</summary>
    private sealed class Refusing : FileOps
    {
        public bool Refuse { get; set; }

        public override void Move(string source, string target, bool overwrite)
        {
            if (Refuse)
                throw new IOException("The disk refused.");
            base.Move(source, target, overwrite);
        }
    }
}

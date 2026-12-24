using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Xunit;

namespace Jester.Tests;

/// <summary>Another program can hold the clipboard open. That must never surface as an unexpected error.</summary>
public class ClipboardTests
{
    [Fact]
    public void AskingWhetherPasteIsPossibleDoesNotFailWhileTheClipboardIsBusy() => StaThread.Run(() =>
    {
        var view = new EditorView();
        WhileHeld(() => ApplicationCommands.Paste.CanExecute(null, view.Editor.TextArea));
    });

    [Theory]
    [InlineData("Cut")]
    [InlineData("Copy")]
    [InlineData("Paste")]
    public void ABusyClipboardIsSaidInOneSentence(string name) => StaThread.Run(() =>
    {
        var command = name switch
        {
            "Cut" => ApplicationCommands.Cut,
            "Copy" => ApplicationCommands.Copy,
            _ => ApplicationCommands.Paste,
        };
        string? said = null;
        WhileHeld(() => said = new EditorView().RefusedByClipboard(command));
        Assert.Equal("Another program is using the clipboard. Try again in a moment.", said);
    });

    [Fact]
    public void OtherCommandsDoNotWaitForTheClipboard() => StaThread.Run(() =>
    {
        WhileHeld(() => Assert.Null(new EditorView().RefusedByClipboard(ApplicationCommands.Undo)));
    });

    [Theory]
    [InlineData(0x800401D0, true)]
    [InlineData(0x800401D4, true)]
    [InlineData(0x800401D3, false)]
    [InlineData(0x80004005, false)]
    public void OnlyTheClipboardsOwnErrorsCountAsBusy(uint code, bool busy) =>
        Assert.Equal(busy, ClipboardAccess.IsBusyError(new COMException("made up", unchecked((int)code))));

    [Fact]
    public void AClipboardThatIsFreeAgainIsUsed() => StaThread.Run(() =>
    {
        WhileHeld(() => Assert.False(ClipboardAccess.BecomesFree(IntPtr.Zero)));
        Assert.True(ClipboardAccess.BecomesFree(IntPtr.Zero));
    });

    [Fact]
    public void ACopyWaitsForAProgramThatReadsTheClipboardForHalfASecond() => StaThread.Run(() =>
    {
        WhileHeld(() => Assert.Null(new EditorView().RefusedByClipboard(ApplicationCommands.Copy)), letGoAfter: 503);
    });

    [Fact]
    public void AProgramThatHoldsTheClipboardWithoutAWindowIsNoticed() => StaThread.Run(() =>
    {
        using var ours = MessageWindow();
        WhileHeld(() => Assert.False(ClipboardAccess.BecomesFree(ours.Handle)), withWindow: false);
    });

    private static HwndSource MessageWindow() => new(new HwndSourceParameters("clipboard test") { ParentWindow = -3 });

    // Windows ties an open clipboard to the window that opened it, so a second thread with its own window stands in for another program.
    private static void WhileHeld(Action test, int letGoAfter = Timeout.Infinite, bool withWindow = true)
    {
        using var held = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        bool opened = false;
        var other = new Thread(() =>
        {
            using var window = withWindow ? MessageWindow() : null;
            for (int i = 0; i < 59 && !opened; i++)
            {
                opened = OpenClipboard(window?.Handle ?? IntPtr.Zero);
                if (!opened)
                    Thread.Sleep(19);
            }
            held.Set();
            done.Wait(letGoAfter);
            if (opened)
                CloseClipboard();
        });
        other.SetApartmentState(ApartmentState.STA);
        other.Start();
        held.Wait();
        try
        {
            Assert.True(opened, "the test could not take the clipboard");
            test();
        }
        finally
        {
            done.Set();
            other.Join();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();
}

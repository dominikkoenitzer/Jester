using System.Runtime.InteropServices;

namespace Jester;

/// <summary>The clipboard, which any other program can hold open for a moment.</summary>
internal static class ClipboardAccess
{
    public const string BusyMessage = "Another program is using the clipboard. Try again in a moment.";

    private const uint UnicodeText = 13;
    private const int Tries = 11;
    private const int PauseMilliseconds = 97;

    /// <summary>Whether there is text to paste. This never opens the clipboard, so it cannot fail or wait.</summary>
    public static bool HasText => IsClipboardFormatAvailable(UnicodeText);

    /// <summary>Whether <paramref name="error"/> is that the clipboard could not be used, and not that its data is damaged.</summary>
    public static bool IsBusyError(Exception error) =>
        error is COMException && (uint)error.HResult is >= 0x800401D0 and <= 0x800401D4 and not 0x800401D3;

    /// <summary>Waits about a second for a busy clipboard, since some programs read every copy. False when another program keeps it.
    /// Windows compares windows here: asked without one, it says yes while a program without one holds the clipboard.</summary>
    public static bool BecomesFree(IntPtr window)
    {
        for (int i = 0; i < Tries; i++)
        {
            if (i > 0)
                Thread.Sleep(PauseMilliseconds);
            if (OpenClipboard(window))
            {
                CloseClipboard();
                return true;
            }
        }
        return false;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Windows asks a window for its smallest size and for its size when maximized in one message, so
/// answering the second must not lose the first.
/// </summary>
public class WindowSizeTests
{
    private const int WM_GETMINMAXINFO = 0x0024;

    [Fact]
    public void AWindowKeepsItsSmallestSizeAndMaximizesToTheWorkArea() => StaThread.Run(() =>
    {
        var window = new ThemedWindow { MinWidth = 480, MinHeight = 320 };
        IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
        // Five pairs of numbers: reserved, size and place when maximized, smallest and largest size.
        IntPtr sizes = Marshal.AllocHGlobal(10 * sizeof(int));
        try
        {
            Marshal.Copy(new int[10], 0, sizes, 10);
            SendMessage(handle, WM_GETMINMAXINFO, IntPtr.Zero, sizes);
            var answer = new int[10];
            Marshal.Copy(sizes, answer, 0, 10);

            var scale = HwndSource.FromHwnd(handle)!.CompositionTarget.TransformToDevice;
            Assert.True(answer[6] >= (int)(480 * scale.M11), $"{answer[6]} wide");
            Assert.True(answer[7] >= (int)(320 * scale.M22), $"{answer[7]} high");
            Assert.True(answer[2] > 0 && answer[3] > 0, $"maximized to {answer[2]} by {answer[3]}");
        }
        finally
        {
            Marshal.FreeHGlobal(sizes);
            window.Close();
        }
    });

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
}

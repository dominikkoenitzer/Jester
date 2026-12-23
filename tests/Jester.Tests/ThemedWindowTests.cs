using System.Runtime.InteropServices;
using System.Windows.Interop;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// The sizes Windows asks a Jester window for while it is dragged or maximized. The window
/// gets a handle but is never shown.
/// </summary>
public class ThemedWindowTests
{
    [Fact]
    public void TheWindowKeepsItsSmallestSizeAndMaximizesToTheWorkArea() => StaThread.Run(() =>
    {
        var window = new ThemedWindow { MinWidth = 480, MinHeight = 320 };
        IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
        try
        {
            MINMAXINFO sizes = Ask(handle);

            double scale = GetDpiForWindow(handle) / 96.0;
            var monitor = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            Assert.True(GetMonitorInfo(MonitorFromWindow(handle, MONITOR_DEFAULTTONEAREST), ref monitor));

            Assert.True(sizes.ptMinTrackSize.X >= Math.Floor(480 * scale), $"smallest width {sizes.ptMinTrackSize.X} at scale {scale}");
            Assert.True(sizes.ptMinTrackSize.Y >= Math.Floor(320 * scale), $"smallest height {sizes.ptMinTrackSize.Y} at scale {scale}");
            Assert.Equal(monitor.rcWork.Right - monitor.rcWork.Left, sizes.ptMaxSize.X);
            Assert.Equal(monitor.rcWork.Bottom - monitor.rcWork.Top, sizes.ptMaxSize.Y);
        }
        finally
        {
            window.Close();
        }
    });

    private static MINMAXINFO Ask(IntPtr handle)
    {
        IntPtr buffer = Marshal.AllocHGlobal(Marshal.SizeOf<MINMAXINFO>());
        try
        {
            Marshal.StructureToPtr(new MINMAXINFO(), buffer, fDeleteOld: false);
            SendMessage(handle, WM_GETMINMAXINFO, IntPtr.Zero, buffer);
            return Marshal.PtrToStructure<MINMAXINFO>(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private const int WM_GETMINMAXINFO = 0x0024;
    private const int MONITOR_DEFAULTTONEAREST = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}

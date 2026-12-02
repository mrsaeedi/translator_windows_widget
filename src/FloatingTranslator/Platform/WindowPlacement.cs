using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
using Point = System.Drawing.Point;

namespace FloatingTranslator.Platform;

internal static class WindowPlacement
{
    public static void NearCursor(Window window, Placement placement)
    {
        var cursor = Forms.Cursor.Position;
        var area = Forms.Screen.FromPoint(cursor).WorkingArea;
        var handle = new WindowInteropHelper(window).EnsureHandle();

        // Move into the target monitor first so per-monitor DPI gives us its actual window size.
        SetWindowPos(handle, 0, area.Left, area.Top, 0, 0, 0x0015);
        var scale = Math.Max(1, GetDpiForWindow(handle)) / 96d;
        window.MaxWidth = Math.Max(1, area.Width / scale - 12);
        window.MaxHeight = Math.Max(1, area.Height / scale - 12);
        window.UpdateLayout();
        GetWindowRect(handle, out var bounds);
        var width = Math.Max(1, bounds.Right - bounds.Left);
        var height = Math.Max(1, bounds.Bottom - bounds.Top);
        var inset = Math.Max(16, 20 * (int)GetDpiForWindow(handle) / 96);
        var anchor = placement switch
        {
            Placement.Bubble => new Point(area.Right - width - inset, area.Bottom - height - inset),
            Placement.Caption => new Point(area.Left + (area.Width - width) / 2, area.Bottom - height - 3 * inset),
            _ => new Point(cursor.X - width + inset, cursor.Y - height - inset)
        };
        var left = Math.Clamp(anchor.X, area.Left, Math.Max(area.Left, area.Right - width));
        var top = Math.Clamp(anchor.Y, area.Top, Math.Max(area.Top, area.Bottom - height));
        SetWindowPos(handle, 0, left, top, 0, 0, 0x0015);
    }

    public static void FitCaption(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0 || !window.IsVisible || !GetWindowRect(handle, out var bounds))
            return;
        var area = Forms.Screen.FromHandle(handle).WorkingArea;
        var bottom = bounds.Bottom - area.Bottom;
        if (bottom > 0)
            SetWindowPos(handle, 0, bounds.Left, Math.Max(area.Top, bounds.Top - bottom), 0, 0, 0x0015);
    }

    internal enum Placement { Bubble, Panel, Caption }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint handle, out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint handle);
}

using System.Runtime.InteropServices;
using Jalium.UI;

namespace LanStartWrite.Inkcanvas.Slideshow;

internal static class SlideShowPlacement
{
    internal readonly record struct SlideFit(double Scale, double Left, double Top);
    internal static SlideFit Fit(double screenWidth, double screenHeight, double slideWidth, double slideHeight)
    {
        var scale = Math.Min(screenWidth / slideWidth, screenHeight / slideHeight);
        return new(scale, (screenWidth - slideWidth * scale) / 2, (screenHeight - slideHeight * scale) / 2);
    }
    internal static double DpiScale(IntPtr hwnd) => OperatingSystem.IsWindows() && hwnd != IntPtr.Zero
        ? Math.Max(96, GetDpiForWindow(hwnd)) / 96.0 : 1;
    internal static void ApplyCanvas(Window window, SlideShowBounds? bounds)
    {
        if (!OperatingSystem.IsWindows() || bounds is not { IsValid: true } area || window.Handle == IntPtr.Zero) return;
        var current = NativeWindowZOrder.WindowRect(window.Handle);
        if (current is { } rect && rect.Left == area.Left && rect.Top == area.Top
            && rect.Right - rect.Left == area.Width && rect.Bottom - rect.Top == area.Height) return;
        window.WindowState = WindowState.Normal;
        SetWindowPos(window.Handle, IntPtr.Zero, area.Left, area.Top, area.Width, area.Height, 0x0014);
    }
    internal static void ApplyToolbar(Window toolbar, SlideShowBounds? bounds)
    {
        if (!OperatingSystem.IsWindows() || bounds is not { IsValid: true } area)
        { ToolbarPlacement.ApplyImmersiveBottom(toolbar); return; }
        var scale = DpiScale(toolbar.Handle);
        var width = (int)Math.Ceiling(toolbar.Width * scale);
        var height = (int)Math.Ceiling(toolbar.Height * scale);
        var x = area.Left + Math.Max(0, (area.Width - width) / 2);
        var y = area.Top + area.Height - height + (int)(6 * scale);
        SetWindowPos(toolbar.Handle, IntPtr.Zero, x, y, 0, 0, 0x0015);
    }
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}

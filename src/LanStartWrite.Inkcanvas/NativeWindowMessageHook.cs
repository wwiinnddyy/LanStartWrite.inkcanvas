using System.Runtime.InteropServices;
using Jalium.UI.Interop;

namespace LanStartWrite.Inkcanvas;

/// <summary>Jalium Window owns its HWND directly and is not registered with HwndSource.FromHwnd.</summary>
internal sealed class NativeWindowMessageHook : IDisposable
{
    private static long _next;
    private readonly IntPtr _window;
    private readonly nuint _id = (nuint)Interlocked.Increment(ref _next);
    private readonly HwndSourceHook _hook;
    private readonly SubclassProcedure _procedure;
    private bool _installed;

    internal NativeWindowMessageHook(IntPtr window, HwndSourceHook hook)
    {
        _window = window;
        _hook = hook;
        _procedure = Dispatch;
        if (OperatingSystem.IsWindows() && window != IntPtr.Zero)
            _installed = SetWindowSubclass(window, _procedure, _id, 0);
    }
    internal bool Installed => _installed;
    private IntPtr Dispatch(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam, nuint id, nuint data)
    {
        var handled = false;
        var result = IntPtr.Zero;
        try { result = _hook(hwnd, (int)message, wparam, lparam, ref handled); }
        catch (Exception ex) { handled = false; Diagnostics.AppLog.Write("放映", $"窗口消息处理失败：{ex.Message}"); }
        if (message == 0x0082) Dispose(); // WM_NCDESTROY
        return handled ? result : DefSubclassProc(hwnd, message, wparam, lparam);
    }
    public void Dispose()
    {
        if (!_installed) return;
        RemoveWindowSubclass(_window, _procedure, _id);
        _installed = false;
    }
    private delegate IntPtr SubclassProcedure(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProcedure procedure, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProcedure procedure, nuint id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
}

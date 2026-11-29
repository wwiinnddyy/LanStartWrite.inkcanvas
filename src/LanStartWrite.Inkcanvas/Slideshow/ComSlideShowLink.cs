#if WINDOWS || WINDOWS_COM
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using LanStartWrite.Inkcanvas.Diagnostics;

namespace LanStartWrite.Inkcanvas.Slideshow;

/// <summary>Late-bound COM supports WPS without assuming Microsoft PIA interface IIDs.
/// Calls and disposal belong to the integration STA worker. Only existing hosts are attached.</summary>
[SupportedOSPlatform("windows")]
internal sealed class ComSlideShowLink : ISlideShowLink
{
    private readonly IComApplicationSource _applications;
    private readonly Dictionary<string, Manifest> _manifests = [];
    private string _selectedSession = "";
    private string _lastLog = "";
    private string _lastFailure = "";
    private bool _disposed;

    internal ComSlideShowLink() : this(new RunningComApplications()) { }
    internal ComSlideShowLink(IComApplicationSource applications) => _applications = applications;
    public string DisplayName => "内置联动";

    public SlideShowLinkReport Probe()
    {
        if (_disposed) return new(SlideShowAvailability.Unknown, "联动已关闭。");
        var found = new List<SlideShowLinkReport>();
        var attached = false;
        var failed = false;
        Scan(_applications.ActiveApplications());
        if (found.Count == 0) Scan(_applications.RunningApplications());
        var foreground = Native.GetForegroundWindow();
        var selected = found.FirstOrDefault(r => r.SessionId == Native.SessionForWindow(foreground, r.DeckId))
            ?? found.FirstOrDefault(r => r.SessionId == _selectedSession) ?? found.FirstOrDefault();
        if (selected is not null)
        {
            _selectedSession = selected.SessionId;
            var line = $"{selected.HostName}，第 {selected.CurrentSlide}/{selected.SlideCount} 页，{selected.State}，{selected.DeckId}";
            if (line != _lastLog) { _lastLog = line; AppLog.Write("放映", line); }
            return selected;
        }
        if (failed) return new(SlideShowAvailability.TemporarilyUnavailable,
            "演示程序暂时没有响应，正在重新连接。批注已保留。");
        _selectedSession = "";
        return attached
            ? new(SlideShowAvailability.NotPresenting, "演示程序已打开；开始放映后会自动联动。")
            : new(SlideShowAvailability.HostUnreachable, "未找到正在运行的 PowerPoint 或 WPS 演示。");

        void Scan(IEnumerable<ComApplication> candidates)
        {
            try
            {
                foreach (var candidate in candidates)
                {
                    using var lease = new ComLease();
                    lease.Own(candidate.Application);
                    try
                    {
                        var shows = lease.Own(ComDispatch.Get(candidate.Application, "SlideShowWindows"));
                        attached = true;
                        for (var i = 1; i <= ComDispatch.Int(shows, "Count"); i++)
                        {
                            try
                            {
                                var show = lease.Own(ComDispatch.Item(shows, i));
                                var view = lease.Own(ComDispatch.Get(show, "View"));
                                var report = ReadReport(candidate, show, view, lease);
                                if (report.IsLive) found.Add(report); else failed = true;
                            }
                            catch (Exception ex) when (ComDispatch.IsInteropFailure(ex)) { failed = true; LogFailure(ex); }
                        }
                    }
                    catch (Exception ex) when (ComDispatch.IsInteropFailure(ex)) { failed = true; LogFailure(ex); }
                }
            }
            catch (Exception ex) when (ComDispatch.IsInteropFailure(ex)) { failed = true; LogFailure(ex); }
        }
    }

    public SlideShowCommandResult Execute(SlideShowCommand command)
    {
        if (_disposed) return SlideShowCommandResult.Failure("联动已关闭。");
        if (string.IsNullOrWhiteSpace(command.DeckId) || string.IsNullOrWhiteSpace(command.SessionId))
            return SlideShowCommandResult.Failure("尚未连接到放映。");
        return Scan(_applications.ActiveApplications()) ?? Scan(_applications.RunningApplications())
            ?? SlideShowCommandResult.Failure("放映已结束或已切换，请等待重新连接。");

        SlideShowCommandResult? Scan(IEnumerable<ComApplication> candidates)
        {
            try
            {
                foreach (var candidate in candidates)
                {
                    using var lease = new ComLease();
                    lease.Own(candidate.Application);
                    try
                    {
                        var shows = lease.Own(ComDispatch.Get(candidate.Application, "SlideShowWindows"));
                        for (var i = 1; i <= ComDispatch.Int(shows, "Count"); i++)
                        {
                            var show = lease.Own(ComDispatch.Item(shows, i));
                            var view = lease.Own(ComDispatch.Get(show, "View"));
                            var report = ReadReport(candidate, show, view, lease);
                            if (!report.IsLive || report.DeckId != command.DeckId || report.SessionId != command.SessionId) continue;
                            switch (command.Kind)
                            {
                                // Next/Previous retain animation steps and hidden/custom-show order.
                                case SlideShowCommandKind.Next: ComDispatch.Call(view, "Next"); break;
                                case SlideShowCommandKind.Previous: ComDispatch.Call(view, "Previous"); break;
                                case SlideShowCommandKind.GoToSlide:
                                    if (command.SlideNumber < 1 || command.SlideNumber > report.SlideCount)
                                        return SlideShowCommandResult.Failure("该页已不存在。");
                                    var order = report.NavigationSlides;
                                    var position = order is null ? command.SlideNumber
                                        : order.ToList().IndexOf(command.SlideNumber) + 1;
                                    if (position == 0) return SlideShowCommandResult.Failure("这一页不在本次放映的范围内。");
                                    var currentPosition = ComDispatch.OptionalInt(view, "CurrentShowPosition", 0);
                                    if (order is not null && currentPosition >= 1 && currentPosition <= order.Count
                                        && order[currentPosition - 1] == command.SlideNumber) position = currentPosition;
                                    ComDispatch.Call(view, "GotoSlide", position, -1); break;
                                case SlideShowCommandKind.EndShow: ComDispatch.Call(view, "Exit"); break;
                                default: return SlideShowCommandResult.Failure("此控制指令不受支持。");
                            }
                            return SlideShowCommandResult.Success;
                        }
                    }
                    catch (Exception ex) when (ComDispatch.IsInteropFailure(ex)) { LogFailure(ex); }
                }
            }
            catch (Exception ex) when (ComDispatch.IsInteropFailure(ex)) { LogFailure(ex); }
            return null;
        }
    }

    private SlideShowLinkReport ReadReport(ComApplication app, object show, object view, ComLease lease)
    {
        var presentation = lease.Own(ComDispatch.Get(show, "Presentation"));
        var slides = lease.Own(ComDispatch.Get(presentation, "Slides"));
        var slide = lease.Own(ComDispatch.Get(view, "Slide"));
        var count = ComDispatch.Int(slides, "Count");
        var index = ComDispatch.Int(slide, "SlideIndex");
        var id = "slide:" + ComDispatch.Int(slide, "SlideID").ToString(CultureInfo.InvariantCulture);
        // Office's restricted HWND member is unavailable through IDispatch. Only this optional
        // member uses the Office vtable; WPS objects are never required to support Microsoft's IID.
        var hwndNumber = ComDispatch.OptionalInt(show, "HWND", 0);
        if (hwndNumber == 0)
        {
            try
            {
                if (show is Microsoft.Office.Interop.PowerPoint.SlideShowWindow officeShow) hwndNumber = officeShow.HWND;
            }
            catch (Exception ex) when (ComDispatch.IsInteropFailure(ex)) { }
        }
        var hwnd = new IntPtr(unchecked((long)(uint)hwndNumber));
        var fullName = ComDispatch.OptionalString(presentation, "FullName");
        var saved = Path.IsPathFullyQualified(fullName);
        var name = ComDispatch.OptionalString(presentation, "Name");
        if (hwnd == IntPtr.Zero) hwnd = Native.FindShowWindow(app.Name, name);
        var deckId = saved ? Path.GetFullPath(fullName).ToUpperInvariant() : $"unsaved://{Native.ProcessIdentity(hwnd)}/{name}";
        var stateValue = ComDispatch.OptionalInt(view, "State", 1);
        var state = Enum.IsDefined(typeof(SlideShowState), stateValue) ? (SlideShowState)stateValue : SlideShowState.Running;
        var width = 960.0;
        var height = 540.0;
        try
        {
            var setup = lease.Own(ComDispatch.Get(presentation, "PageSetup"));
            width = ComDispatch.Number(setup, "SlideWidth");
            height = ComDispatch.Number(setup, "SlideHeight");
        }
        catch (Exception ex) when (ComDispatch.IsInteropFailure(ex)) { }
        var manifest = ReadManifest(deckId, slides, count, index, id, lease);
        // The view can retain its original SlideIndex while the document is rearranged.
        // Stable ID lookup in the current document order is the page-memory authority.
        var documentIndex = manifest.ToList().IndexOf(id) + 1;
        if (documentIndex > 0) index = documentIndex;
        var navigation = ReadNavigation(presentation, view, manifest, lease);
        return new(SlideShowAvailability.Ready, "正在放映。", count, index, deckId)
        {
            SlideId = id, SlideIds = manifest, NavigationSlides = navigation,
            SessionId = Native.SessionForWindow(hwnd, deckId), HostName = app.Name,
            CanPersist = saved, State = state, SlideWidth = width, SlideHeight = height,
            Bounds = Native.ClientBounds(hwnd),
            Capabilities = navigation is { Count: 0 }
                ? SlideShowCapabilities.Next | SlideShowCapabilities.Previous | SlideShowCapabilities.EndShow
                : SlideShowCapabilities.Navigation,
        };
    }

    private static IReadOnlyList<int>? ReadNavigation(object presentation, object view, IReadOnlyList<string> manifest, ComLease lease)
    {
        try
        {
            var settings = lease.Own(ComDispatch.Get(presentation, "SlideShowSettings"));
            var range = ComDispatch.Int(settings, "RangeType");
            if (ComDispatch.OptionalInt(view, "IsNamedShow", 0) != 0 || range == 3)
            {
                var name = ComDispatch.OptionalString(view, "SlideShowName");
                if (string.IsNullOrEmpty(name)) name = ComDispatch.OptionalString(settings, "SlideShowName");
                var shows = lease.Own(ComDispatch.Get(settings, "NamedSlideShows"));
                var show = lease.Own(ComDispatch.Item(shows, name));
                if (ComDispatch.Get(show, "SlideIDs") is not Array ids) return [];
                var ordered = manifest.ToList();
                return Array.AsReadOnly(ids.Cast<object>()
                    .Select(value => ordered.IndexOf("slide:" + Convert.ToInt32(value, CultureInfo.InvariantCulture)) + 1)
                    .Where(page => page > 0).ToArray());
            }
            if (range == 2)
            {
                var first = ComDispatch.Int(settings, "StartingSlide");
                var last = ComDispatch.Int(settings, "EndingSlide");
                if (first < 1 || last < first || last > manifest.Count) return [];
                return Array.AsReadOnly(Enumerable.Range(first, last - first + 1).ToArray());
            }
            return null;
        }
        catch (Exception ex) when (ComDispatch.IsInteropFailure(ex)) { return []; }
    }

    private IReadOnlyList<string> ReadManifest(string deckId, object slides, int count, int index, string id, ComLease lease)
    {
        if (count is < 1 or > 10000) return [];
        if (_manifests.TryGetValue(deckId, out var previous) && previous.Ids.Count == count
            && index >= 1 && index <= count && previous.Ids[index - 1] == id
            && DateTimeOffset.UtcNow - previous.At < TimeSpan.FromSeconds(3)) return previous.Ids;
        var ids = new string[count];
        for (var i = 0; i < count; i++)
        {
            var slide = lease.Own(ComDispatch.Item(slides, i + 1));
            ids[i] = "slide:" + ComDispatch.Int(slide, "SlideID").ToString(CultureInfo.InvariantCulture);
        }
        var readOnly = Array.AsReadOnly(ids);
        if (_manifests.Count >= 16) _manifests.Clear();
        _manifests[deckId] = new(readOnly, DateTimeOffset.UtcNow);
        return readOnly;
    }

    private void LogFailure(Exception ex)
    {
        var inner = ex is TargetInvocationException { InnerException: { } cause } ? cause : ex;
        var failure = $"{ex.Message} | {inner.GetType().Name} (0x{inner.HResult:X8}): {inner.Message}";
        if (failure == _lastFailure) return;
        _lastFailure = failure;
        AppLog.Write("放映", failure);
    }
    public void Dispose() { _disposed = true; _manifests.Clear(); }
    private sealed record Manifest(IReadOnlyList<string> Ids, DateTimeOffset At);

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)] private struct WinRect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct WinPoint { public int X, Y; }
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out WinRect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref WinPoint point);
        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visitor, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int capacity);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder title, int capacity);
        private delegate bool WindowVisitor(IntPtr hwnd, IntPtr parameter);

        internal static IntPtr FindShowWindow(string hostName, string documentName)
        {
            var matches = new List<IntPtr>();
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                var className = new System.Text.StringBuilder(256);
                var title = new System.Text.StringBuilder(1024);
                GetClassName(hwnd, className, className.Capacity);
                GetWindowText(hwnd, title, title.Capacity);
                var isShow = className.ToString().Equals("screenClass", StringComparison.OrdinalIgnoreCase)
                    || title.ToString().Contains("幻灯片放映") || title.ToString().Contains("Slide Show", StringComparison.OrdinalIgnoreCase);
                if (!isShow) return true;
                GetWindowThreadProcessId(hwnd, out var pid);
                try
                {
                    using var process = System.Diagnostics.Process.GetProcessById((int)pid);
                    var processName = process.ProcessName;
                    if (processName is not ("POWERPNT" or "wpp" or "wps")) return true;
                    if (hostName.Contains("WPS") && processName == "POWERPNT") return true;
                    if (hostName == "PowerPoint" && processName != "POWERPNT") return true;
                    if (title.Length > 0 && !string.IsNullOrEmpty(documentName)
                        && !title.ToString().Contains(Path.GetFileNameWithoutExtension(documentName), StringComparison.OrdinalIgnoreCase)) return true;
                    matches.Add(hwnd);
                }
                catch (Exception ex) when (ex is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
                return true;
            }, IntPtr.Zero);
            return matches.FirstOrDefault();
        }
        internal static string SessionForWindow(IntPtr hwnd, string deckId)
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            return $"{pid}:{hwnd.ToInt64():X}:{deckId}";
        }
        internal static string ProcessIdentity(IntPtr hwnd)
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById((int)pid);
                return $"{pid}/{process.StartTime.ToUniversalTime().Ticks}";
            }
            catch (Exception ex) when (ex is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException)
            { return pid.ToString(CultureInfo.InvariantCulture); }
        }
        internal static SlideShowBounds? ClientBounds(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out var rect)) return null;
            var origin = new WinPoint();
            if (!ClientToScreen(hwnd, ref origin)) return null;
            return new(origin.X, origin.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
        }
    }
}

internal sealed record ComApplication(string Name, object Application);
internal interface IComApplicationSource
{
    IEnumerable<ComApplication> ActiveApplications();
    IEnumerable<ComApplication> RunningApplications();
}

[SupportedOSPlatform("windows")]
internal sealed class RunningComApplications : IComApplicationSource
{
    // This CLSID remains usable if WPS replaces the PowerPoint.Application ProgID registration.
    private static readonly Guid OfficeClsid = new("91493441-5A91-11CF-8700-00AA0060263B");
    private static readonly string[] ProgIds = ["PowerPoint.Application", "KWPP.Application", "WPP.Application", "Kingsoft.WPP.Application"];
    public IEnumerable<ComApplication> ActiveApplications()
    {
        var clsids = new HashSet<Guid>();
        clsids.Add(OfficeClsid);
        var office = TryActive(OfficeClsid);
        if (office is not null) yield return new("PowerPoint", office);
        foreach (var progId in ProgIds)
        {
            Guid? clsid = null;
            try { clsid = Type.GetTypeFromProgID(progId, false)?.GUID; }
            catch (Exception ex) when (ComDispatch.IsInteropFailure(ex)) { }
            if (clsid is not { } guid || !clsids.Add(guid)) continue;
            var raw = TryActive(guid);
            if (raw is not null) yield return new(guid == OfficeClsid ? "PowerPoint" : "WPS 演示", raw);
        }
    }

    public IEnumerable<ComApplication> RunningApplications()
    {
        // System-provided ComTypes interfaces avoid fragile handwritten ROT vtables.
        using var lease = new ComLease();
        if (GetRunningObjectTable(0, out var table) < 0 || table is null) yield break;
        lease.Own(table);
        if (CreateBindCtx(0, out var context) < 0 || context is null) yield break;
        lease.Own(context);
        table.EnumRunning(out var enumerator);
        lease.Own(enumerator);
        var slot = new IMoniker[1];
        while (enumerator.Next(1, slot, IntPtr.Zero) == 0)
        {
            using var itemLease = new ComLease();
            var moniker = itemLease.Own(slot[0]);
            object? application = null;
            try
            {
                moniker.GetDisplayName(context, null, out var display);
                var extension = Path.GetExtension(display).ToLowerInvariant();
                if (extension is not (".ppt" or ".pptx" or ".pptm" or ".pps" or ".ppsx" or ".ppsm")) continue;
                table.GetObject(moniker, out var document);
                itemLease.Own(document);
                application = ComDispatch.Get(document, "Application");
            }
            catch (Exception ex) when (ComDispatch.IsInteropFailure(ex)) { }
            if (application is not null) yield return new("演示程序", application);
        }
    }
    private static object? TryActive(Guid clsid)
    {
        try { GetActiveObject(ref clsid, IntPtr.Zero, out var result); return result; }
        catch (COMException) { return null; }
    }
    [DllImport("oleaut32.dll", PreserveSig = false)]
    private static extern void GetActiveObject(ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    [DllImport("ole32.dll")] private static extern int GetRunningObjectTable(uint reserved, out IRunningObjectTable table);
    [DllImport("ole32.dll")] private static extern int CreateBindCtx(uint reserved, out IBindCtx context);
}

internal static class ComDispatch
{
    internal static object Get(object target, string name)
    {
        try
        {
            return target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null)!;
        }
        catch (TargetInvocationException ex) { throw new TargetInvocationException($"读取 {name} 失败", ex.InnerException ?? ex); }
    }
    internal static object Item(object target, object index)
    {
        try
        {
            // Office collections expose Item as a dispatch method; WPS versions also expose properties.
            return target.GetType().InvokeMember("Item", BindingFlags.GetProperty | BindingFlags.InvokeMethod,
                null, target, [index])!;
        }
        catch (TargetInvocationException ex) { throw new TargetInvocationException($"访问 Item({index}) 失败", ex.InnerException ?? ex); }
    }
    internal static void Call(object target, string name, params object[] args) => target.GetType().InvokeMember(
        name, BindingFlags.InvokeMethod, null, target, args);
    internal static int Int(object target, string name) => Convert.ToInt32(Get(target, name), CultureInfo.InvariantCulture);
    internal static double Number(object target, string name) => Convert.ToDouble(Get(target, name), CultureInfo.InvariantCulture);
    internal static string OptionalString(object target, string name)
    {
        try { return Convert.ToString(Get(target, name), CultureInfo.InvariantCulture) ?? ""; }
        catch (Exception ex) when (IsInteropFailure(ex)) { return ""; }
    }
    internal static int OptionalInt(object target, string name, int fallback)
    {
        try { return Int(target, name); }
        catch (Exception ex) when (IsInteropFailure(ex)) { return fallback; }
    }
    internal static bool IsInteropFailure(Exception ex) => ex is COMException or TargetInvocationException
        or InvalidComObjectException or InvalidCastException or MissingMemberException or ArgumentException
        or NotSupportedException or TypeLoadException or FormatException or OverflowException;
}

[SupportedOSPlatform("windows")]
internal sealed class ComLease : IDisposable
{
    private readonly List<object> _owned = [];
    internal T Own<T>(T value) where T : class { _owned.Add(value); return value; }
    public void Dispose()
    {
        for (var i = _owned.Count - 1; i >= 0; i--)
        {
            try { if (Marshal.IsComObject(_owned[i])) Marshal.ReleaseComObject(_owned[i]); }
            catch (Exception ex) when (ex is ArgumentException or InvalidComObjectException) { }
        }
        _owned.Clear();
    }
}
#endif

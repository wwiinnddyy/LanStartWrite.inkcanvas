using Jalium.UI;
using Jalium.UI.Automation;
using Jalium.UI.Input;
using Jalium.UI.Interop;
using Jalium.UI.Media;
using Jalium.UI.Threading;
using Dusk.Ink.Primitives;
using LanStartWrite.Inkcanvas.Diagnostics;
using LanStartWrite.Inkcanvas.Slideshow;

namespace LanStartWrite.Inkcanvas;

/// <summary>Transparent ink over the host's live slideshow. The host remains the page authority.</summary>
public partial class SlideShowWindow : PagedCanvasWindow
{
    protected override string CanvasLayerName => "演示批注";
    private ISlideThumbnailSource _source;
    private readonly SlideShowInkMemory _memory;
    private readonly DispatcherTimer _saveTimer;
    private SlideShowLinkReport? _report;
    private string _deckId = "";
    private bool _deckCanPersist;
    private bool _preview = true;
    private bool _writing = true;
    private bool _synchronized = true;
    private bool _commandPending;
    private bool _fitting;
    private bool _closed;
    private NativeWindowMessageHook? _nativeHook;
    private string? _commandError;

    public SlideShowWindow() : this(new SyntheticSlideThumbnails()) { }
    internal SlideShowWindow(ISlideThumbnailSource source, SlideShowInkMemory? memory = null)
    {
        _source = source;
        _memory = memory ?? SlideShowInkMemory.Shared;
        AllowsTransparency = true;
        ShowActivated = false;
        SystemBackdrop = WindowBackdropType.None;
        Background = null;
        Opacity = 1;
        InitializeComponent();
        Background = null;
        WindowLayerManager.Register(this, WindowLayer.Canvas, CanvasLayerName);
        InitializeCanvasHost(InkHost, PageControlHost, PreviousPageButton, NextPageButton, AddPageButton, PageNumberText);
        InitializeSharedCanvas();
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveTimer.Tick += (_, _) => SaveDirtyPages();
        _saveTimer.Start();
        Shown += (_, _) => EnsureHitTestHook();
        AppPreferences.Changed += OnPreferencesChanged;
        // Host geometry controls the ink viewport; the engine's default zoom/pan gestures would misalign it.
        PreviewMouseWheel += (_, e) => { if (!ThumbnailPopupOpen) e.Handled = true; };
        PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) e.Handled = true; };
        Closed += (_, _) =>
        {
            CancelInput();
            CapturePages();
            _ = _memory.FlushAsync();
            _closed = true;
            _nativeHook?.Dispose();
            _saveTimer.Stop();
            AppPreferences.Changed -= OnPreferencesChanged;
            DisposeSharedCanvas();
        };
    }

    internal Func<SlideShowCommand, Task<SlideShowCommandResult>>? CommandHandler { get; set; }
    internal event EventHandler? ExitRequested;
    internal bool IsPreview => _preview;
    internal bool IsWriting => _writing;
    internal CanvasSurface? ActiveSurfaceForHost => _writing && _synchronized ? Surface : null;
    internal string DeckIdForProbe => _preview ? _source.DeckId : _deckId;
    internal int ThumbnailPopupCardCount => ThumbnailCardCount;

    internal void SetWriting(bool enabled)
    {
        _writing = enabled;
        ApplyInkVisibility();
    }
    private void OnPreferencesChanged(PreferenceSnapshot value) => ApplyInkVisibility();

    private void CancelInput()
    {
        // Page changes are input boundaries. Use the public routed event to cancel wet ink and
        // complete eraser batches without reaching into Dusk's private core.
        var pointer = new PointerPoint(0, new Point(0, 0), PointerDeviceType.Mouse, false, new PointerPointProperties(), 0);
        Surface.Canvas.RaiseEvent(new PointerCancelEventArgs(pointer, ModifierKeys.None, Environment.TickCount)
        { RoutedEvent = UIElement.PointerCancelEvent, Source = Surface.Canvas });
        Surface.Canvas.ReleaseMouseCapture();
        Surface.Canvas.ReleaseStylusCapture();
    }

    internal void BeginPreview()
    {
        if (_preview) return;
        UseSource(new SyntheticSlideThumbnails());
    }
    internal void UseSource(ISlideThumbnailSource source)
    {
        CancelInput();
        CapturePages();
        _source = source;
        _preview = true;
        _report = null;
        _deckId = "";
        _synchronized = true;
        var pages = Enumerable.Range(1, Math.Max(1, source.SlideCount))
            .Select(i => (CanvasPage)NewPage("preview:" + i, i)).ToArray();
        ReplacePages(pages, pages.Length - 1);
        DeckStatusText.Visibility = Visibility.Collapsed;
        ApplyInkVisibility();
    }
    internal void ApplySourceForProbe(ISlideThumbnailSource source) => UseSource(source);

    internal void ApplyReport(SlideShowLinkReport report)
    {
        if (_closed) return;
        // A preview remains usable with no host installed.
        if (_preview && !report.IsLive) return;
        if (!report.IsLive || _report?.DeckId != report.DeckId || _report?.SlideId != report.SlideId
            || report.State is SlideShowState.BlackScreen or SlideShowState.WhiteScreen or SlideShowState.EndScreen)
            CancelInput();
        _preview = false;
        _report = report;
        _commandError = null;
        if (!report.IsLive)
        {
            CapturePages();
            _synchronized = false;
            ApplyInkVisibility();
            RefreshPageControl();
            ShowStatus(report.Detail);
            return;
        }

        var ids = report.SlideIds is { } manifest && manifest.Count == report.SlideCount
            && manifest.All(id => !string.IsNullOrWhiteSpace(id))
            && manifest.Distinct(StringComparer.Ordinal).Count() == manifest.Count
            ? manifest.ToArray()
            : Enumerable.Range(1, report.SlideCount).Select(i => i == report.CurrentSlide ? report.SlideId : "index:" + i).ToArray();
        // The current stable ID is authoritative even when a provider's optional manifest is stale.
        ids[report.CurrentSlide - 1] = report.SlideId;
        var sameDeck = _deckId == report.DeckId;
        var sameLayout = sameDeck && Pages.Count == ids.Length
            && Pages.Cast<SlideShowPage>().Select(p => p.SlideId).SequenceEqual(ids);
        if (!sameLayout)
        {
            CapturePages();
            var existing = sameDeck ? Pages.Cast<SlideShowPage>().ToDictionary(p => p.SlideId) : [];
            var pages = ids.Select((id, i) => (CanvasPage)(existing.TryGetValue(id, out var page)
                ? page : NewPage(id, i + 1, report))).ToArray();
            _synchronized = true;
            if (!ReplacePages(pages, report.CurrentSlide - 1))
            {
                foreach (var page in pages) if (!Pages.Contains(page)) page.Surface.Dispose();
                _synchronized = false;
            }
            else
            {
                _deckId = report.DeckId;
                _deckCanPersist = report.CanPersist;
            }
        }
        else
        {
            _deckCanPersist = report.CanPersist;
            GoToPage(report.CurrentSlide - 1);
            _synchronized = ActivePageIndex == report.CurrentSlide - 1;
        }
        ApplyViewport();
        ApplyInkVisibility();
        RefreshPageControl();
        if (_synchronized) ShowStatus(_memory.Error);
        else ShowStatus("正在等待这一笔结束，以同步页面。");
        SlideShowPlacement.ApplyCanvas(this, report.Bounds);
    }

    private SlideShowPage NewPage(string id, int number, SlideShowLinkReport? report = null)
    {
        var page = new SlideShowPage(new CanvasSurface(Dispatcher, assertLoadedSize: false), number) { SlideId = id };
        if (report is not null) _memory.Restore(report.DeckId, id, page.Surface.Document,
            report.CanPersist && AppPreferences.Current.SlideShowRememberInk);
        page.Surface.Document.Changed += (_, _) => page.Dirty = true;
        return page;
    }
    protected override CanvasPage CreatePageCore() => NewPage("preview:" + (PageCount + 1), PageCount + 1);
    protected override void OnSharedCanvasReady()
    {
        SetThirdButtonEnabled(true, "退出放映批注");
        UseSource(_source);
    }
    protected override void OnPageActivatedCore()
    {
        ApplyViewport();
        ApplyInkVisibility();
    }
    protected override void OnViewportChangedCore() => ApplyViewport();

    private void ApplyViewport()
    {
        if (_fitting || _preview || _report is not { IsLive: true } report || InkHost.ActualWidth <= 0 || InkHost.ActualHeight <= 0) return;
        _fitting = true;
        try
        {
            var view = Surface.View.Viewport;
            var fit = SlideShowPlacement.Fit(InkHost.ActualWidth, InkHost.ActualHeight, report.SlideWidth, report.SlideHeight);
            view.ZoomAt(new Point2D(0, 0), fit.Scale / view.Scale);
            view.PanByWorld(-fit.Left / fit.Scale - view.OffsetX, -fit.Top / fit.Scale - view.OffsetY);
        }
        finally { _fitting = false; }
    }

    private bool CanWrite => _writing && _synchronized && (_preview || _report is { IsLive: true, State: SlideShowState.Running or SlideShowState.Paused });
    private void ApplyInkVisibility()
    {
        var visible = _synchronized && (_preview || _report is { IsLive: true, State: SlideShowState.Running or SlideShowState.Paused });
        InkHost.Visibility = visible && (_writing || AppPreferences.Current.SlideShowShowInkInMouseMode)
            ? Visibility.Visible : Visibility.Collapsed;
        InkHost.IsHitTestVisible = CanWrite;
        EnsureHitTestHook();
    }
    private void EnsureHitTestHook()
    {
        if (_nativeHook?.Installed == true || !OperatingSystem.IsWindows() || Handle == IntPtr.Zero) return;
        _nativeHook = new NativeWindowMessageHook(Handle, PassThroughHook);
    }
    private IntPtr PassThroughHook(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam, ref bool handled)
    {
        if (message == 0x0021) { handled = true; return new IntPtr(3); }
        if (message != 0x0084 || CanWrite || ThumbnailPopupOpen) return IntPtr.Zero;
        var window = NativeWindowZOrder.WindowRect(hwnd);
        var transform = PageControlHost.TransformToVisual(this);
        if (window is null || transform is null) return IntPtr.Zero;
        var scale = SlideShowPlacement.DpiScale(hwnd);
        var x = (unchecked((short)lparam.ToInt64()) - window.Value.Left) / scale;
        var y = (unchecked((short)(lparam.ToInt64() >> 16)) - window.Value.Top) / scale;
        var origin = transform.Transform(new Point(0, 0));
        if (x >= origin.X && x <= origin.X + PageControlHost.ActualWidth
            && y >= origin.Y && y <= origin.Y + PageControlHost.ActualHeight) return IntPtr.Zero;
        handled = true;
        return NativeWindowZOrder.HitTestTransparent;
    }

    protected override void OnRelativePageRequested(int offset)
    {
        if (_preview) { base.OnRelativePageRequested(offset); return; }
        SendCommand(offset < 0 ? SlideShowCommandKind.Previous : SlideShowCommandKind.Next);
    }
    protected override void OnPageRequested(int index)
    {
        if (_preview) { base.OnPageRequested(index); return; }
        SendCommand(SlideShowCommandKind.GoToSlide, index + 1);
    }
    protected override bool CanNavigateToPage(int index) => _preview
        || _report is { IsLive: true } report && (report.NavigationSlides is null || report.NavigationSlides.Contains(index + 1));
    protected override void OnAddPageRequested()
    {
        if (_preview) { ExitRequested?.Invoke(this, EventArgs.Empty); return; }
        SendCommand(SlideShowCommandKind.EndShow);
    }
    private async void SendCommand(SlideShowCommandKind kind, int slideNumber = 0)
    {
        if (_commandPending || CommandHandler is null || _report is not { IsLive: true } report) return;
        _commandPending = true;
        _commandError = null;
        CapturePages();
        _ = _memory.FlushAsync();
        RefreshPageControl();
        SlideShowCommandResult result;
        try { result = await CommandHandler(new(kind, report.DeckId, report.SessionId, slideNumber)); }
        catch (Exception ex)
        {
            AppLog.Write("放映", $"控制失败：{ex.GetType().Name}: {ex.Message}");
            result = SlideShowCommandResult.Failure("暂时无法控制放映，请稍后重试。");
        }
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            _commandPending = false;
            if (!result.Succeeded) { _commandError = result.Error; ShowStatus(result.Error); }
            RefreshPageControl();
            if (kind == SlideShowCommandKind.EndShow)
            {
                // Retain the earlier exit behavior: also dismiss our layer if the host already ended.
                if (!result.Succeeded) AppLog.Write("放映", result.Error ?? "宿主放映已结束。");
                ExitRequested?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    protected override void OnPageControlUpdated()
    {
        if (_preview) return;
        var live = _report is { IsLive: true } && _synchronized;
        PageNumberText.Text = live ? $"{_report!.CurrentSlide} / {_report.SlideCount}" : "— / —";
        var capabilities = _report?.Capabilities ?? SlideShowCapabilities.None;
        // Even the first/last document page can contain animation steps or belong to a custom show.
        PreviousPageButton.IsEnabled = live && !_commandPending && capabilities.HasFlag(SlideShowCapabilities.Previous);
        NextPageButton.IsEnabled = live && !_commandPending && capabilities.HasFlag(SlideShowCapabilities.Next);
        PageNumberText.IsHitTestVisible = live && !_commandPending && capabilities.HasFlag(SlideShowCapabilities.GoToSlide);
        AddPageButton.IsEnabled = live && !_commandPending && capabilities.HasFlag(SlideShowCapabilities.EndShow);
        AutomationProperties.SetName(PageNumberText, live ? $"第 {_report!.CurrentSlide} 页，共 {_report.SlideCount} 页，打开页面导航" : "等待放映页面同步");
    }

    protected override void ApplyPageBackdrops()
    {
        // Never place an opaque backdrop over the host. Thumbnails are explicitly ink-only.
        foreach (var page in Pages)
        {
            page.Thumbnail.ContentSize = _report is { IsLive: true } report ? new Size(report.SlideWidth, report.SlideHeight) : null;
            page.Thumbnail.Refresh();
        }
    }
    private void ShowStatus(string? message)
    {
        DeckStatusText.Text = message ?? "";
        DeckStatusText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }
    private void CapturePages()
    {
        if (_preview || string.IsNullOrEmpty(_deckId)) return;
        var persist = _deckCanPersist && AppPreferences.Current.SlideShowRememberInk;
        foreach (var page in Pages.Cast<SlideShowPage>())
        {
            if (!page.Dirty || page.Surface.History.HasOpenBatch) continue;
            _memory.Capture(_deckId, page.SlideId, page.Surface.Document, persist);
            page.Dirty = false;
        }
    }
    private async void SaveDirtyPages()
    {
        if (_closed) return;
        CapturePages();
        await _memory.FlushAsync();
        _ = Dispatcher.BeginInvoke(() => { if (!_closed && _memory.Error is { } error) ShowStatus(error); });
    }
    internal void FlushMemoryForProbe() => CapturePages();
}

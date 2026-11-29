using Jalium.UI.Threading;
using LanStartWrite.Inkcanvas.Diagnostics;
using LanStartWrite.Inkcanvas.Slideshow;

namespace LanStartWrite.Inkcanvas;

/// <summary>A single asynchronous monitor owns both state reads and host commands.</summary>
internal sealed class SlideShowWatcher : IDisposable
{
    private readonly AnnotationToolbarWindow _toolbar;
    private readonly DispatcherTimer _timer;
    private SlideShowConnectionState _state = new();
    private SlideShowLinkRunner? _runner;
    private Task<SlideShowLinkReport>? _pendingProbe;
    private SlideShowLinkMode? _mode;
    private bool _sampling;
    private bool _disposed;
    private bool _autoFollow;
    private bool _providerChanged;
    private SlideShowLinkReport _report = new(SlideShowAvailability.Unknown, "正在连接演示程序。");
    private string _lastStatusLogged = "";

    internal SlideShowWatcher(AnnotationToolbarWindow toolbar)
    {
        _toolbar = toolbar;
        _toolbar.SlideShowCommandHandler = ExecuteAsync;
        _toolbar.Closed += OnToolbarClosed;
        SlideShowLinkProviders.Changed += OnProvidersChanged;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _timer.Tick += (_, _) => Tick();
    }

    internal void Start()
    {
        AppLog.Write("放映", $"监听已启动，模式={AppPreferences.Current.SlideShowLinkMode}，自动跟随={AppPreferences.Current.SlideShowAutoFollow}，程序={AppContext.BaseDirectory}");
        _timer.Start();
        _ = _toolbar.Dispatcher.BeginInvoke(() => Tick());
    }
    private void OnToolbarClosed(object? sender, EventArgs e) => Dispose();
    private void OnProvidersChanged() => _providerChanged = true;

    private async void Tick()
    {
        if (_disposed || _sampling) return;
        _sampling = true;
        try
        {
            var mode = AppPreferences.Current.SlideShowLinkMode;
            if (_mode != mode || _providerChanged)
            {
                _runner?.Dispose();
                _runner = new SlideShowLinkRunner(() => SlideShowLinkCatalog.Create(mode));
                _pendingProbe = null;
                _state = new(_state.IsPresenting);
                _autoFollow = false;
                _mode = mode;
                _providerChanged = false;
                Publish(new(SlideShowAvailability.Unknown, "正在连接演示程序。"));
            }

            var runner = _runner!;
            var task = _pendingProbe ??= runner.ProbeAsync();
            SlideShowLinkReport report;
            try
            {
                report = await task.WaitAsync(TimeSpan.FromSeconds(2));
                _pendingProbe = null;
            }
            catch (TimeoutException)
            {
                // Keep the same outstanding task: a stalled RPC must not accumulate polling jobs.
                report = new(SlideShowAvailability.TemporarilyUnavailable, "演示程序暂时没有响应，正在重新连接。批注已保留。");
            }
            catch (Exception ex)
            {
                _pendingProbe = null;
                AppLog.Write("放映", $"联动读取失败：{ex.GetType().Name}: {ex.Message}");
                report = new(SlideShowAvailability.TemporarilyUnavailable, "暂时无法读取放映状态，正在重新连接。");
            }
            if (_disposed || !ReferenceEquals(runner, _runner)) return;
            if (report.Availability == SlideShowAvailability.Ready && !report.IsLive)
                report = new(SlideShowAvailability.TemporarilyUnavailable, "放映状态尚未准备好，正在重新连接。");
            var transition = _state.Accept(report);
            var automatic = AppPreferences.Current.SlideShowAutoFollow;
            if (automatic && report.IsLive && (transition.Started || !_autoFollow))
                _toolbar.EnterSlideShowOnShowStarted();
            _autoFollow = automatic;
            Publish(report);
            if (transition.Ended) _toolbar.LeaveSlideShowOnShowEnded();
            _timer.Interval = TimeSpan.FromMilliseconds(_state.IsPresenting ? 200 : 700);
        }
        finally { _sampling = false; }
    }

    private void Publish(SlideShowLinkReport report)
    {
        _report = report;
        var status = $"{report.Availability}: {report.Detail}";
        if (status != _lastStatusLogged)
        {
            _lastStatusLogged = status;
            AppLog.Write("放映", $"监听状态 {status}");
        }
        SlideShowStatus.Update(report);
        _toolbar.ApplySlideShowReport(report);
    }

    private async Task<SlideShowCommandResult> ExecuteAsync(SlideShowCommand command)
    {
        if (_disposed || _runner is null || !_report.IsLive)
            return SlideShowCommandResult.Failure("尚未连接到放映。");
        if (_report.DeckId != command.DeckId || _report.SessionId != command.SessionId)
            return SlideShowCommandResult.Failure("放映已切换，请等待页面同步。");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            var result = await _runner.ExecuteAsync(command, cancellation.Token).WaitAsync(cancellation.Token);
            if (!_disposed) Tick();
            return result;
        }
        catch (OperationCanceledException)
        {
            return SlideShowCommandResult.Failure("演示程序暂时没有响应，请稍后重试。");
        }
        catch (Exception ex)
        {
            AppLog.Write("放映", $"控制失败：{ex.GetType().Name}: {ex.Message}");
            return SlideShowCommandResult.Failure("暂时无法控制放映，请等待重新连接。");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _toolbar.Closed -= OnToolbarClosed;
        SlideShowLinkProviders.Changed -= OnProvidersChanged;
        _toolbar.SlideShowCommandHandler = null;
        _runner?.Dispose();
        // Observe late RPC failures after shutdown, without waiting on the UI thread.
        if (_pendingProbe is { } pending)
            _ = pending.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }
}

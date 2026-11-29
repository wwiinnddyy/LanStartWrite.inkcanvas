using System.Diagnostics;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Controls.Primitives;
using Jalium.UI.Interop;
using Jalium.UI.Threading;
using LanStartWrite.Inkcanvas;
using LanStartWrite.Inkcanvas.Slideshow;

internal static partial class Program
{
    private static int CheckWatcherUi(bool realHost = false)
    {
        if (realHost && Process.GetProcessesByName("POWERPNT").Length > 0)
        { Console.WriteLine("SKIP: Existing PowerPoint user windows are left alone."); return 0; }
        using var office = realHost ? new OfficeHost() : null;
        var render = RenderContext.GetOrCreateCurrent(RenderBackend.Auto);
        render.DefaultRenderingEngine = RenderingEngine.Impeller;
        Jalium.UI.Markup.ThemeLoader.Initialize();
        var app = new Application();
        AppPreferences.Initialize(Path.Combine(TestDirectory, "watcher-preferences.json"));
        FluentTheme.Initialize(app);
        var host = realHost ? null : new Window
        {
            Left = 100, Top = 100, Width = 1000, Height = 700, WindowStyle = WindowStyle.None,
            IsShowTitleBar = false, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false,
        };
        host?.SetResourceReference(Window.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        host?.Show();
        var hostHandle = office?.Handle ?? host!.Handle;
        var rect = NativeWindowZOrder.WindowRect(hostHandle)!.Value;
        var report = Live() with { Bounds = new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top) };
        var adapter = new MutableAdapter(report);
        SlideShowLinkProviders.Register(SlideShowLinkMode.PowerLink, () => adapter);
        AppPreferences.Update(AppPreferences.Current with
        { SlideShowLinkMode = SlideShowLinkMode.PowerLink, ReduceMotion = true });
        var memory = new SlideShowInkMemory(Path.Combine(TestDirectory, "watcher-ink"));
        var toolbar = new AnnotationToolbarWindow
        {
            Left = -16000, Top = 0, ShowActivated = false, ShowInTaskbar = false, SlideShowMemoryForProbe = memory,
        };
        app.MainWindow = toolbar;
        toolbar.Show();
        using var watcher = new SlideShowWatcher(toolbar);
        var steps = new Queue<(Func<bool> Ready, Action Check)>();
        var elapsed = Stopwatch.StartNew();
        TimeSpan switchedAt = default;
        steps.Enqueue((() => toolbar.SlideShowForProbe is { IsPreview: false } && SlideShowStatus.Current.IsLive, () =>
        {
            var show = toolbar.SlideShowForProbe!;
            show.ForceRenderFrame();
            Check(CanvasSceneState.Active == CanvasScene.Slideshow, "The monitor automatically enters a detected show");
            show.Surface.Document.Commit(Ink());
            show.SetWriting(false);
            show.ForceRenderFrame();
            var actual = NativeWindowZOrder.WindowRect(show.Handle)!.Value;
            Check(actual.Left == rect.Left && actual.Top == rect.Top
                && actual.Right == rect.Right && actual.Bottom == rect.Bottom, "The canvas follows the host's actual physical bounds");
            var hit = NativeWindowZOrder.WindowHitTest((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
            Check(hit == hostHandle, $"Mouse-mode hit testing reaches the underlying host window (hit=0x{hit:X}, host=0x{hostHandle:X}, overlay=0x{show.Handle:X}, writing={show.IsWriting}, external={realHost})");
            var control = (Grid)show.FindName("PageControlHost")!;
            var origin = control.TransformToVisual(show)!.Transform(new Point(0, 0));
            var scale = SlideShowPlacement.DpiScale(show.Handle);
            var controlHit = NativeWindowZOrder.WindowHitTest(rect.Left + (int)((origin.X + 10) * scale),
                rect.Top + (int)((origin.Y + 10) * scale));
            Check(controlHit == show.Handle, "The page controller remains interactive during mouse pass-through");
            ((Button)show.FindName("NextPageButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }));
        steps.Enqueue((() => toolbar.SlideShowForProbe?.ActivePageIndex == 1, () =>
        {
            Check(adapter.Commands.Any(c => c.Kind == SlideShowCommandKind.Next),
                "UI navigation is delivered through the monitor's adapter");
            Check(toolbar.SlideShowForProbe!.Surface.Document.Count == 0, "Host acknowledgement activates the next page's ink");
            adapter.Update(report);
        }));
        steps.Enqueue((() => toolbar.SlideShowForProbe?.ActivePageIndex == 0, () =>
        {
            Check(toolbar.SlideShowForProbe!.Surface.Document.Count == 1, "An external page change restores remembered ink through the monitor");
            adapter.Update(new(SlideShowAvailability.TemporarilyUnavailable, "busy"));
        }));
        steps.Enqueue((() => SlideShowStatus.Current.Availability == SlideShowAvailability.TemporarilyUnavailable, () =>
        {
            Check(CanvasSceneState.Active == CanvasScene.Slideshow && toolbar.SlideShowForProbe!.Surface.Document.Count == 1,
                "A transient adapter failure preserves the scene and its ink");
            adapter.Update(report);
        }));
        steps.Enqueue((() => SlideShowStatus.Current.IsLive, () =>
        {
            CanvasSceneState.Active = CanvasScene.ScreenAnnotation;
            switchedAt = elapsed.Elapsed;
        }));
        steps.Enqueue((() => elapsed.Elapsed - switchedAt > TimeSpan.FromSeconds(1), () =>
        {
            Check(CanvasSceneState.Active == CanvasScene.ScreenAnnotation,
                "A running show does not pull the user back after they switch scenes");
            adapter.Update(new(SlideShowAvailability.NotPresenting, "ended"));
        }));
        steps.Enqueue((() => SlideShowStatus.Current.Availability == SlideShowAvailability.NotPresenting
            && elapsed.Elapsed - switchedAt > TimeSpan.FromSeconds(2), () => adapter.Update(report)));
        steps.Enqueue((() => CanvasSceneState.Active == CanvasScene.Slideshow && SlideShowStatus.Current.IsLive, () =>
        {
            Check(toolbar.SlideShowForProbe!.Surface.Document.Count == 1, "A subsequent show automatically re-enters with remembered ink");
            ((Button)toolbar.SlideShowForProbe.FindName("AddPageButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }));
        steps.Enqueue((() => CanvasSceneState.Active != CanvasScene.Slideshow, () =>
        {
            Check(adapter.Commands.Any(c => c.Kind == SlideShowCommandKind.EndShow), "Exit controls the host before dismissing the annotation layer");
            watcher.Dispose();
            toolbar.Close();
            host?.Close();
            memory.FlushAsync().GetAwaiter().GetResult();
            SlideShowLinkProviders.Unregister(SlideShowLinkMode.PowerLink);
            Console.WriteLine($"PASS: {_checks} presentation checks including monitor and native hit testing.");
            app.Shutdown(0);
        }));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            try
            {
                if (elapsed.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException($"Watcher stage {steps.Count} did not complete.");
                if (steps.Count > 0 && steps.Peek().Ready()) steps.Dequeue().Check();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                timer.Stop(); watcher.Dispose(); toolbar.Close(); host?.Close();
                SlideShowLinkProviders.Unregister(SlideShowLinkMode.PowerLink);
                app.Shutdown(1);
            }
        };
        watcher.Start();
        timer.Start();
        return app.Run();
    }

    private sealed class OfficeHost : IDisposable
    {
        private readonly ComLease _lease = new();
        private readonly Microsoft.Office.Interop.PowerPoint.Application _app;
        private readonly Microsoft.Office.Interop.PowerPoint.Presentation _deck;
        private readonly Microsoft.Office.Interop.PowerPoint.SlideShowView _view;
        internal IntPtr Handle { get; }
        internal OfficeHost()
        {
            _app = _lease.Own(new Microsoft.Office.Interop.PowerPoint.Application());
            _app.Visible = Microsoft.Office.Core.MsoTriState.msoTrue;
            var decks = _lease.Own(_app.Presentations);
            _deck = _lease.Own(decks.Add(Microsoft.Office.Core.MsoTriState.msoTrue));
            var slides = _lease.Own(_deck.Slides);
            for (var i = 1; i <= 3; i++) _lease.Own(slides.Add(i, Microsoft.Office.Interop.PowerPoint.PpSlideLayout.ppLayoutBlank));
            var settings = _lease.Own(_deck.SlideShowSettings);
            var show = _lease.Own(settings.Run());
            _view = _lease.Own(show.View);
            Handle = new IntPtr(show.HWND);
        }
        public void Dispose()
        {
            try { _view.Exit(); } catch (System.Runtime.InteropServices.COMException) { }
            try { _deck.Saved = Microsoft.Office.Core.MsoTriState.msoTrue; _deck.Close(); } catch (System.Runtime.InteropServices.COMException) { }
            try { if (_app.Presentations.Count == 0) _app.Quit(); } catch (System.Runtime.InteropServices.COMException) { }
            _lease.Dispose();
        }
        internal void GoTo(int slide) => _view.GotoSlide(slide);
        internal void End() => _view.Exit();
    }

    private static int CheckBuiltinWatcherUi()
    {
        if (Process.GetProcessesByName("POWERPNT").Length > 0)
        { Console.WriteLine("SKIP: Existing user presentations are left alone."); return 0; }
        using var office = new OfficeHost();
        var render = RenderContext.GetOrCreateCurrent(RenderBackend.Auto);
        render.DefaultRenderingEngine = RenderingEngine.Impeller;
        Jalium.UI.Markup.ThemeLoader.Initialize();
        var app = new Application();
        AppPreferences.Initialize(Path.Combine(TestDirectory, "builtin-preferences.json"));
        FluentTheme.Initialize(app);
        AppPreferences.Update(AppPreferences.Current with { SlideShowLinkMode = SlideShowLinkMode.BuiltIn });
        var toolbar = new AnnotationToolbarWindow
        {
            ShowActivated = false, ShowInTaskbar = false,
            SlideShowMemoryForProbe = new(Path.Combine(TestDirectory, "builtin-ink")),
        };
        app.MainWindow = toolbar;
        toolbar.Show();
        using var watcher = new SlideShowWatcher(toolbar);
        var steps = new Queue<(Func<bool> Ready, Action Check)>();
        var elapsed = Stopwatch.StartNew();
        steps.Enqueue((() => toolbar.SlideShowForProbe is { IsPreview: false } && SlideShowStatus.Current.IsLive, () =>
        {
            Check(CanvasSceneState.Active == CanvasScene.Slideshow && SlideShowStatus.Current.HostName == "PowerPoint",
                "The built-in COM adapter on its production STA worker actually enters the live scene");
            toolbar.SlideShowForProbe!.Surface.Document.Commit(Ink());
            office.GoTo(2);
        }));
        steps.Enqueue((() => toolbar.SlideShowForProbe?.ActivePageIndex == 1, () =>
        {
            Check(SlideShowStatus.Current.CurrentSlide == 2 && toolbar.SlideShowForProbe!.Surface.Document.Count == 0,
                "An actual external Office page change reaches the live canvas");
            ((Button)toolbar.SlideShowForProbe!.FindName("PreviousPageButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }));
        steps.Enqueue((() => toolbar.SlideShowForProbe?.ActivePageIndex == 0, () =>
        {
            Check(toolbar.SlideShowForProbe!.Surface.Document.Count == 1,
                "The built-in command queue changes the actual Office page and restores that page's ink");
            office.End();
        }));
        steps.Enqueue((() => CanvasSceneState.Active != CanvasScene.Slideshow, () =>
        {
            Check(SlideShowStatus.Current.Availability == SlideShowAvailability.NotPresenting,
                "Actual Office slideshow termination dismisses the live annotation scene");
            watcher.Dispose();
            toolbar.Close();
            Console.WriteLine($"PASS: {_checks} checks including the real built-in COM-to-UI path.");
            app.Shutdown(0);
        }));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            try
            {
                if (elapsed.Elapsed > TimeSpan.FromSeconds(20))
                    throw new TimeoutException($"Built-in stage {steps.Count}: {SlideShowStatus.Current.Availability} {SlideShowStatus.Current.Detail}");
                if (steps.Count > 0 && steps.Peek().Ready()) steps.Dequeue().Check();
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); timer.Stop(); watcher.Dispose(); toolbar.Close(); app.Shutdown(1); }
        };
        watcher.Start();
        timer.Start();
        return app.Run();
    }


    private sealed class MutableAdapter(SlideShowLinkReport report) : ISlideShowLink
    {
        private SlideShowLinkReport _current = report;
        internal System.Collections.Concurrent.ConcurrentBag<SlideShowCommand> Commands { get; } = [];
        public string DisplayName => "monitor fixture";
        internal void Update(SlideShowLinkReport report) => Volatile.Write(ref _current, report);
        public SlideShowLinkReport Probe() => Volatile.Read(ref _current);
        public SlideShowCommandResult Execute(SlideShowCommand command)
        {
            Commands.Add(command);
            var current = Probe();
            if (command.Kind == SlideShowCommandKind.EndShow) Update(new(SlideShowAvailability.NotPresenting, "ended"));
            else if (command.Kind == SlideShowCommandKind.Next)
                Update(current with { CurrentSlide = 2, SlideId = current.SlideIds![1] });
            return SlideShowCommandResult.Success;
        }
        public void Dispose() { }
    }
}

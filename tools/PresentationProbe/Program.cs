using System.Runtime.InteropServices;
using Dusk.Ink.Document;
using Dusk.Ink.Model;
using Dusk.Ink.Primitives;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Controls.Primitives;
using Jalium.UI.Interop;
using Jalium.UI.Threading;
using LanStartWrite.Inkcanvas;
using LanStartWrite.Inkcanvas.Slideshow;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static partial class Program
{
    private static int _checks;
    private static readonly string TestDirectory = Path.Combine(AppContext.BaseDirectory, "test-state", Guid.NewGuid().ToString("N"));
    [STAThread]
    private static int Main(string[] args)
    {
        Directory.CreateDirectory(TestDirectory);
        try
        {
            CheckCom();
            CheckConnection();
            CheckMemory();
            CheckRunner().GetAwaiter().GetResult();
            CheckProviders();
            if (args.Contains("--builtin-watch-ui")) return CheckBuiltinWatcherUi();
            if (args.Contains("--office-watch-ui")) return CheckWatcherUi(true);
            if (args.Contains("--watcher-ui")) return CheckWatcherUi();
            if (args.Contains("--ui")) return CheckUi();
            Console.WriteLine($"PASS: {_checks} presentation checks.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static SlideShowLinkReport Live(string deck = "deck-a", int current = 1, string[]? ids = null)
    {
        ids ??= ["slide:101", "slide:102", "slide:103"];
        return new(SlideShowAvailability.Ready, "", ids.Length, current, deck)
        {
            SlideId = ids[current - 1], SlideIds = Array.AsReadOnly(ids), SessionId = "session:" + deck,
            CanPersist = true, SlideWidth = 1200, SlideHeight = 675,
        };
    }
    private static InkingStroke Ink(double x = 10)
    {
        var attributes = new DrawingAttributes
        {
            Color = new InkColor(12, 34, 56, 78), Width = 3, Height = 5,
            Kind = StrokeKind.Uniform, LineStyle = InkLineStyle.Dash,
            DashLength = 7, DashGap = 3, DotGap = 2,
        };
        var stroke = new InkingStroke(InkId.NewId(), attributes) { PatternStartArc = 2.5 };
        stroke.Append(new(x, 20, .7f, 123) { TiltX = 12, TiltY = 3, ContactWidth = 4, ContactHeight = 5 });
        stroke.Append(new(x + 10, 30, .6f, 144));
        stroke.AttachTipSnapshot(new(["tip-a"], [0.42], true));
        return stroke;
    }

    private static void CheckCom()
    {
        var office = new FakeApplication();
        var wps = new FakeApplication();
        var show = wps.Start(5, 4);
        // A custom show position deliberately differs from the document index.
        show.View.CurrentShowPosition = 1;
        using var link = new ComSlideShowLink(new FakeApplications([new("Office", office), new("WPS", wps)]));
        var report = link.Probe();
        Check(report.IsLive && report.HostName == "WPS" && report.CurrentSlide == 4,
            "Idle Office cannot mask live WPS; custom-show position is not treated as a document page");
        Check(report.SlideId == "slide:104" && report.SlideIds!.Count == 5,
            "Late binding obtains stable IDs from objects without Microsoft PIA interfaces");
        Check(!link.Execute(new(SlideShowCommandKind.Next, "other-deck", report.SessionId)).Succeeded
            && show.View.NextCalls == 0, "A stale deck cannot control a different presentation");
        Check(!link.Execute(new(SlideShowCommandKind.Next, report.DeckId, "other-session")).Succeeded
            && show.View.NextCalls == 0, "A stale session cannot control a different show");
        show.View.AnimationSteps = 1;
        Check(link.Execute(new(SlideShowCommandKind.Next, report.DeckId, report.SessionId)).Succeeded
            && link.Probe().CurrentSlide == 4, "Next delegates animation steps to the host without inventing a page change");
        Check(link.Execute(new(SlideShowCommandKind.GoToSlide, report.DeckId, report.SessionId, 2)).Succeeded
            && link.Probe().CurrentSlide == 2, "Go-to-page commands reach the host");
        Check(!link.Execute(new(SlideShowCommandKind.GoToSlide, report.DeckId, report.SessionId, 99)).Succeeded,
            "Out-of-range jumps are rejected");
        Check(link.Execute(new(SlideShowCommandKind.Previous, report.DeckId, report.SessionId)).Succeeded
            && link.Probe().CurrentSlide == 1, "Previous reaches the host");
        Check(link.Execute(new(SlideShowCommandKind.EndShow, report.DeckId, report.SessionId)).Succeeded
            && link.Probe().Availability == SlideShowAvailability.NotPresenting, "End-show closes only the show");

        var broken = new BrokenApplication();
        wps.Start(3, 2);
        using var tolerant = new ComSlideShowLink(new FakeApplications([new("busy", broken), new("WPS", wps)]));
        Check(tolerant.Probe().IsLive, "A busy candidate does not block another host");
        using var fallback = new ComSlideShowLink(new FakeApplications([new("Office", office)], [new("ROT WPS", wps)]));
        Check(fallback.Probe().IsLive, "Document ROT discovery recovers when ProgID discovery finds only an idle instance");
        using var absent = new ComSlideShowLink(new FakeApplications([]));
        Check(absent.Probe().Availability == SlideShowAvailability.HostUnreachable, "Missing hosts are distinguished from idle hosts");
        using var busy = new ComSlideShowLink(new FakeApplications([new("busy", broken)]));
        Check(busy.Probe().Availability == SlideShowAvailability.TemporarilyUnavailable, "Busy COM responses are recoverable");
    }

    private static void CheckConnection()
    {
        var state = new SlideShowConnectionState();
        Check(state.Accept(Live()).Started, "A live show produces one start transition");
        Check(!state.Accept(Live()).Started, "Repeated live snapshots do not repeatedly enter slideshow mode");
        var busy = new SlideShowLinkReport(SlideShowAvailability.TemporarilyUnavailable, "busy");
        for (var i = 0; i < 5; i++) Check(!state.Accept(busy).Ended && state.IsPresenting, "Temporary failure preserves the active session");
        var idle = new SlideShowLinkReport(SlideShowAvailability.NotPresenting, "idle");
        Check(!state.Accept(idle).Ended && state.IsPresenting, "One transient idle snapshot does not end the show");
        Check(state.Accept(idle).Ended && !state.IsPresenting, "Two confirmed idle snapshots end the show");
        Check(state.Accept(Live()).Started, "A subsequent show starts normally");
        Check(!(Live() with { CurrentSlide = 0 }).IsLive && !(Live() with { DeckId = "" }).IsLive
            && !(Live() with { SlideWidth = double.NaN }).IsLive, "Incomplete snapshots cannot claim a usable connection");
    }

    private static void CheckMemory()
    {
        var memory = new SlideShowInkMemory(TestDirectory);
        var doc = new InkDocument();
        var original = Ink();
        doc.Commit(original);
        memory.Capture("deck-a", "slide:101", doc, true);
        original.Append(new(777, 888));
        var copy = new InkDocument();
        memory.Restore("deck-a", "slide:101", copy, true);
        Check(copy.Count == 1 && copy.Strokes[0].PointCount == 2, "Memory owns detached point data");
        memory.FlushAsync().GetAwaiter().GetResult();
        var reopened = new SlideShowInkMemory(TestDirectory);
        reopened.Restore("deck-a", "slide:101", copy, true);
        var stroke = copy.Strokes.Single();
        Check(stroke.Points[0].Pressure == .7f && stroke.Points[0].Timestamp == 123
            && stroke.Points[0].TiltX == 12 && stroke.Points[0].ContactWidth == 4, "Restart restores pressure, timing, tilt and contact data");
        Check(stroke.Attributes.Color == original.Attributes.Color && stroke.Attributes.Width == 3
            && stroke.Attributes.LineStyle == InkLineStyle.Dash && stroke.PatternStartArc == 2.5
            && stroke.TipSnapshot!.GetValue("tip-a") == .42, "Restart restores stroke appearance and tip metadata");
        Check(InkId.NewId().Value > stroke.Id.Value, "Loaded IDs are reserved before further writing");
        reopened.Restore("deck-b", "slide:101", copy, true);
        Check(copy.Count == 0, "Same slide IDs in different decks never share ink");
        doc.Clear();
        reopened.Capture("deck-a", "slide:101", doc, true);
        reopened.FlushAsync().GetAwaiter().GetResult();
        new SlideShowInkMemory(TestDirectory).Restore("deck-a", "slide:101", copy, true);
        Check(copy.Count == 0, "Clearing ink persists an empty page instead of resurrecting old strokes");
        doc.Commit(Ink());
        memory.Capture("unsaved://session/doc", "slide:1", doc, false);
        memory.FlushAsync().GetAwaiter().GetResult();
        Check(!File.Exists(memory.PathFor("unsaved://session/doc")), "Unsaved documents are remembered only in the session");
        var corruptPath = memory.PathFor("broken");
        File.WriteAllText(corruptPath, "bad json");
        var corrupt = new SlideShowInkMemory(TestDirectory);
        corrupt.Restore("broken", "slide:1", copy, true);
        corrupt.Capture("broken", "slide:1", doc, true);
        corrupt.FlushAsync().GetAwaiter().GetResult();
        Check(corrupt.Error is not null && File.ReadAllText(corruptPath) == "bad json", "Unreadable memory is reported and its original file is retained");
        File.WriteAllText(memory.PathFor("null-page"), """{"Version":1,"DeckId":"null-page","Pages":{"slide:1":null}}""");
        corrupt.Restore("null-page", "slide:1", copy, true);
        Check(corrupt.Error is not null, "Malformed page records do not crash restoration");
    }

    private static async Task CheckRunner()
    {
        var adapter = new RecordingAdapter();
        using (var runner = new SlideShowLinkRunner(() => adapter))
        {
            var uiThread = Environment.CurrentManagedThreadId;
            await runner.ProbeAsync();
            var tasks = Enumerable.Range(1, 6).Select(i => runner.ExecuteAsync(
                new(SlideShowCommandKind.GoToSlide, "deck", "session", i), CancellationToken.None)).ToArray();
            await Task.WhenAll(tasks);
            Check(adapter.Threads.Distinct().Count() == 1 && adapter.Threads[0] != uiThread
                && adapter.Apartments.All(a => a == ApartmentState.STA), "Reads and commands execute on one dedicated STA");
            Check(adapter.Pages.SequenceEqual(Enumerable.Range(1, 6)), "Commands execute serially in submission order");
        }
        Check(adapter.Disposed.Wait(2000), "Adapter disposal runs after the queued calls");
        var blocking = new RecordingAdapter { Block = true };
        using var blockedRunner = new SlideShowLinkRunner(() => blocking);
        var probe = blockedRunner.ProbeAsync();
        Check(blocking.Entered.Wait(2000), "A blocked probe is isolated from the caller");
        using var cancellation = new CancellationTokenSource();
        var command = blockedRunner.ExecuteAsync(new(SlideShowCommandKind.Next, "deck", "session"), cancellation.Token);
        cancellation.Cancel();
        blocking.Release.Set();
        await probe;
        try { await command; throw new Exception("Canceled command was executed."); }
        catch (OperationCanceledException) { Check(blocking.Pages.Count == 0, "Canceled queued commands are never delivered late"); }
    }

    private static void CheckProviders()
    {
        using (var missing = SlideShowLinkCatalog.Create(SlideShowLinkMode.PowerLink))
            Check(missing.Probe().Availability == SlideShowAvailability.NotImplemented, "Missing Power Link never falls back to built-in COM");
        SlideShowLinkProviders.Register(SlideShowLinkMode.Pptmon, () => new RecordingAdapter());
        using (var adapter = SlideShowLinkCatalog.Create(SlideShowLinkMode.Pptmon))
            Check(adapter is RecordingAdapter, "pptmon's registered factory is used");
        SlideShowLinkProviders.Unregister(SlideShowLinkMode.Pptmon);
        Check((int)SlideShowLinkMode.PowerLink == 1 && (int)SlideShowLinkMode.Pptmon == 2, "Existing saved mode values are retained");
        var fit = SlideShowPlacement.Fit(1600, 1200, 1200, 675);
        Check(fit.Scale == 1600.0 / 1200 && fit.Left == 0 && fit.Top == 150, "Slide fitting accounts for letterboxing");
    }

    private static int CheckUi()
    {
        var render = RenderContext.GetOrCreateCurrent(RenderBackend.Auto);
        render.DefaultRenderingEngine = RenderingEngine.Impeller;
        Jalium.UI.Markup.ThemeLoader.Initialize();
        var app = new Application();
        AppPreferences.Initialize(Path.Combine(TestDirectory, "preferences.json"));
        FluentTheme.Initialize(app);
        AppPreferences.Update(AppPreferences.Current with { ReduceMotion = true });
        var memory = new SlideShowInkMemory(Path.Combine(TestDirectory, "ui-ink"));
        var show = new SlideShowWindow(new SyntheticSlideThumbnails(3), memory)
        {
            WindowState = WindowState.Normal, Left = -16000, Top = 0, Width = 1200, Height = 800,
            ShowInTaskbar = false, ShowActivated = false,
        };
        app.MainWindow = show;
        show.Show();
        var steps = new Queue<Action>();
        CanvasSurface? first = null;
        var commands = new List<SlideShowCommand>();
        show.CommandHandler = command => { commands.Add(command); return Task.FromResult(SlideShowCommandResult.Success); };
        var report = Live();
        steps.Enqueue(() =>
        {
            show.ApplyReport(report);
            show.ForceRenderFrame();
            Check(show.Background is null && show.PageCount == 3 && show.ActivePageIndex == 0, "Live overlay stays transparent and uses host page count");
            first = show.Surface;
            first.Document.Commit(Ink());
            show.SetWriting(false);
            var host = (Grid)show.FindName("InkHost")!;
            Check(host.Visibility == Visibility.Visible && !host.IsHitTestVisible && first.Document.Count == 1,
                "Mouse mode retains visible ink and stops intercepting canvas input");
            show.ApplyReport(report with { State = SlideShowState.BlackScreen });
            Check(host.Visibility == Visibility.Collapsed && first.Document.Count == 1, "Black screen hides ink without discarding it");
            show.ApplyReport(Live(current: 2));
            Check(show.Surface.Document.Count == 0, "External navigation switches to that slide's independent ink");
            show.Surface.Document.Commit(Ink(99));
            show.ApplyReport(report);
            Check(ReferenceEquals(first, show.Surface) && show.Surface.Document.Count == 1, "Returning to a slide restores the same ink document");
            show.Surface.History.Undo();
            Check(show.Surface.Document.Count == 0, "Undo uses this slide's history");
            show.Surface.History.Redo();
            Check(show.Surface.Document.Count == 1, "Redo restores this slide's ink");
            show.ApplyReport(Live("deck-b"));
            Check(show.Surface.Document.Count == 0, "Switching to an equally sized deck cannot reuse another deck's ink");
            show.ApplyReport(report);
            Check(show.Surface.Document.Count == 1, "Switching back restores the original deck's memory");
            first = show.Surface;
            show.ApplyReport(Live(current: 2, ids: ["slide:103", "slide:101", "slide:102"]));
            Check(ReferenceEquals(first, show.Surface) && show.Surface.Document.Count == 1, "Reordered slides retain their stable-ID ink and history");
            show.ApplyReport(Live(current: 2, ids: ["slide:103", "slide:101"]));
            Check(show.PageCount == 2 && show.Surface.Document.Count == 1, "Removing a slide retains surviving slide ink");
            show.ApplyReport(new(SlideShowAvailability.TemporarilyUnavailable, "busy"));
            Check(ReferenceEquals(first, show.Surface) && show.Surface.Document.Count == 1, "Temporary disconnection does not dispose the ink document");
            show.ApplyReport(report);
            show.SetWriting(true);
            show.ForceRenderFrame();
            var fit = SlideShowPlacement.Fit(host.ActualWidth, host.ActualHeight, report.SlideWidth, report.SlideHeight);
            var origin = show.Surface.View.Viewport.WorldToScreen(new Point2D(0, 0));
            Check(Math.Abs(origin.X - fit.Left) < .01 && Math.Abs(origin.Y - fit.Top) < .01,
                "Ink coordinates remain aligned with the slide's fitted content");
            Check(Jalium.UI.Automation.AutomationProperties.GetName((Button)show.FindName("AddPageButton")!) == "退出放映批注",
                "Page refresh preserves the exit button's accessible name");
            ((Button)show.FindName("NextPageButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(commands.Last().Kind == SlideShowCommandKind.Next && show.ActivePageIndex == 0,
                "Next is sent to the host and the overlay waits for an actual page snapshot");
        });
        steps.Enqueue(() =>
        {
            show.ApplyReport(Live(current: 2));
            Check(show.ActivePageIndex == 1 && show.Surface.Document.Count == 1, "The acknowledged host page activates its remembered ink");
            show.FlushMemoryForProbe();
            ((Button)show.FindName("AddPageButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(commands.Last().Kind == SlideShowCommandKind.EndShow, "Exit sends an end-show command to the host");
        });
        steps.Enqueue(() =>
        {
            show.Close();
            memory.FlushAsync().GetAwaiter().GetResult();
            Console.WriteLine($"PASS: {_checks} presentation checks including UI.");
            app.Shutdown(0);
        });
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            try { if (steps.Count > 0) steps.Dequeue()(); else timer.Stop(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); timer.Stop(); show.Close(); app.Shutdown(1); }
        };
        timer.Start();
        return app.Run();
    }
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + description);
        _checks++;
        Console.WriteLine("PASS: " + description);
    }

    private sealed class FakeApplications(ComApplication[] active, ComApplication[]? running = null) : IComApplicationSource
    {
        public IEnumerable<ComApplication> ActiveApplications() => active;
        public IEnumerable<ComApplication> RunningApplications() => running ?? [];
    }
    public sealed class BrokenApplication { public object SlideShowWindows => throw new COMException("busy", unchecked((int)0x80010001)); }
    public sealed class FakeApplication
    {
        public ShowCollection SlideShowWindows { get; } = new();
        public FakeShow Start(int count, int current)
        {
            var show = new FakeShow(this, count, current);
            SlideShowWindows.Shows.Add(show);
            return show;
        }
    }
    public sealed class ShowCollection
    {
        public List<FakeShow> Shows { get; } = [];
        public int Count => Shows.Count;
        public FakeShow this[int index] => Shows[index - 1];
    }
    public sealed class FakeShow
    {
        public FakeDeck Presentation { get; }
        public FakeView View { get; }
        public int HWND => 101;
        public FakeShow(FakeApplication app, int count, int current)
        { Presentation = new(count); View = new(app, this, current); }
    }
    public sealed class FakeDeck(int count)
    {
        public string FullName => @"C:\presentations\fixture.pptx";
        public string Name => "fixture.pptx";
        public SlideCollection Slides { get; } = new(count);
        public FakeSetup PageSetup { get; } = new();
        public FakeShowSettings SlideShowSettings { get; } = new();
    }
    public sealed class FakeShowSettings { public int RangeType => 1; }
    public sealed class FakeSetup { public double SlideWidth => 960; public double SlideHeight => 540; }
    public sealed class SlideCollection(int count)
    {
        public int Count => count;
        public FakeSlide this[int index] => new(index);
    }
    public sealed class FakeSlide(int index) { public int SlideIndex => index; public int SlideID => 100 + index; }
    public sealed class FakeView(FakeApplication app, FakeShow show, int current)
    {
        private int _current = current;
        public int CurrentShowPosition { get; set; }
        public int State => 1;
        public FakeSlide Slide => new(_current);
        public int NextCalls { get; private set; }
        public int AnimationSteps { get; set; }
        public void Next() { NextCalls++; if (AnimationSteps > 0) AnimationSteps--; else _current++; }
        public void Previous() => _current = Math.Max(1, _current - 1);
        public void GotoSlide(int index, int reset = -1) => _current = index;
        public void Exit() => app.SlideShowWindows.Shows.Remove(show);
    }
    private sealed class RecordingAdapter : ISlideShowLink
    {
        public List<int> Threads { get; } = [];
        public List<ApartmentState> Apartments { get; } = [];
        public List<int> Pages { get; } = [];
        public ManualResetEventSlim Disposed { get; } = new();
        public ManualResetEventSlim Entered { get; } = new();
        public ManualResetEventSlim Release { get; } = new();
        public bool Block { get; init; }
        public string DisplayName => "recording";
        public SlideShowLinkReport Probe()
        {
            RecordThread();
            Entered.Set();
            if (Block) Release.Wait();
            return Live();
        }
        public SlideShowCommandResult Execute(SlideShowCommand command)
        { RecordThread(); Pages.Add(command.SlideNumber); return SlideShowCommandResult.Success; }
        public void Dispose() => Disposed.Set();
        private void RecordThread() { Threads.Add(Environment.CurrentManagedThreadId); Apartments.Add(Thread.CurrentThread.GetApartmentState()); }
    }
}

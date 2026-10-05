using System.Diagnostics;
using System.Runtime.InteropServices;
using LanStartWrite.Inkcanvas.Slideshow;
using Microsoft.Office.Core;
using PowerPoint = Microsoft.Office.Interop.PowerPoint;

internal static class Program
{
    private static int _checks;
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--shot") return Shot(args[1]);
        if (args.Contains("--observe"))
        {
            using var observer = new ComSlideShowLink();
            var report = observer.Probe();
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(report));
            return 0;
        }
        // This probe never kills processes or closes pre-existing presentations.
        if (Process.GetProcessesByName("POWERPNT").Length > 0)
        {
            Console.WriteLine("SKIP: PowerPoint is already running; existing user presentations are left alone. Use --observe for a read-only snapshot.");
            return 0;
        }
        using var lease = new ComLease();
        PowerPoint.Application? app = null;
        PowerPoint.Presentation? deck = null;
        try
        {
            app = lease.Own(new PowerPoint.Application());
            app.Visible = MsoTriState.msoTrue;
            var presentations = lease.Own(app.Presentations);
            deck = lease.Own(presentations.Add(MsoTriState.msoTrue));
            var slides = lease.Own(deck.Slides);
            for (var i = 1; i <= 5; i++)
            {
                var slide = lease.Own(slides.Add(i, PowerPoint.PpSlideLayout.ppLayoutTitleOnly));
                var shapes = lease.Own(slide.Shapes);
                var shape = lease.Own(shapes[1]);
                var frame = lease.Own(shape.TextFrame);
                var text = lease.Own(frame.TextRange);
                text.Text = $"LanStartWrite integration fixture {i}";
            }
            var artifacts = Path.Combine(AppContext.BaseDirectory, "test-state", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(artifacts);
            deck.SaveAs(Path.Combine(artifacts, "fixture.pptx"), PowerPoint.PpSaveAsFileType.ppSaveAsOpenXMLPresentation);
            var settings = lease.Own(deck.SlideShowSettings);
            settings.RangeType = PowerPoint.PpSlideShowRangeType.ppShowSlideRange;
            settings.StartingSlide = 3;
            settings.EndingSlide = 5;
            using var link = new ComSlideShowLink();
            var show = lease.Own(settings.Run());
            var view = lease.Own(show.View);
            if (args.Length >= 2 && args[0] == "--hold")
            {
                var until = DateTime.UtcNow.AddSeconds(int.Parse(args[1]));
                var next = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < until)
                {
                    if (DateTime.UtcNow >= next) { view.Next(); next = DateTime.UtcNow.AddSeconds(3); }
                    Thread.Sleep(200);
                }
                view.Exit();
                return 0;
            }

            var live = WaitFor(link, r => r.IsLive);
            Check(live.IsLive, $"Connects to a real running show ({live.Availability}: {live.Detail})");
            Check(live.SlideCount == 5 && live.CurrentSlide == 3,
                $"A range starting at slide 3 reports document page 3/5 ({live.CurrentSlide}/{live.SlideCount})");
            Check(live.CanPersist && !string.IsNullOrEmpty(live.SlideId) && live.SlideIds?.Distinct().Count() == 5,
                "The saved document and its stable slide IDs are available");
            Check(live.Bounds is { IsValid: true }, "The slideshow's physical window bounds are available");
            Check(!link.Execute(new(SlideShowCommandKind.Next, "stale", live.SessionId)).Succeeded,
                "Commands for a stale document are refused");
            Check(link.Execute(new(SlideShowCommandKind.Next, live.DeckId, live.SessionId)).Succeeded, "Next is accepted by PowerPoint");
            Check(WaitFor(link, r => r.CurrentSlide == 4).CurrentSlide == 4, "Next advances the real show");
            Check(link.Execute(new(SlideShowCommandKind.Previous, live.DeckId, live.SessionId)).Succeeded, "Previous is accepted");
            Check(WaitFor(link, r => r.CurrentSlide == 3).CurrentSlide == 3, "Previous returns to the real slide");
            Check(link.Execute(new(SlideShowCommandKind.GoToSlide, live.DeckId, live.SessionId, 5)).Succeeded, "Go-to-slide is accepted");
            var last = WaitFor(link, r => r.CurrentSlide == 5);
            Check(last.CurrentSlide == 5 && last.SlideId == live.SlideIds![4], "A direct jump uses the requested slide and stable ID");
            var id = last.SlideId;
            var slide5 = lease.Own(slides[5]);
            slide5.MoveTo(1);
            var rearranged = WaitFor(link, r => r.SlideIds?[0] == id);
            Check(rearranged.SlideIds?[0] == id,
                "Reordering updates document order while retaining the moved slide's stable identity");
            Check(link.Execute(new(SlideShowCommandKind.EndShow, last.DeckId, last.SessionId)).Succeeded, "End-show is accepted");
            Check(WaitFor(link, r => r.Availability == SlideShowAvailability.NotPresenting).Availability
                == SlideShowAvailability.NotPresenting, "Ending the show leaves the document open and clears live state");
            Check(deck.Slides.Count == 5, "The fixture document remains open after end-show");
            using var restartedLink = new ComSlideShowLink();
            settings.RangeType = PowerPoint.PpSlideShowRangeType.ppShowAll;
            var restarted = lease.Own(settings.Run());
            var again = WaitFor(restartedLink, r => r.IsLive);
            Check(again.IsLive && again.DeckId == live.DeckId, "A second show reconnects to the same saved document");
            Check(again.CurrentSlide == 1 && again.SlideId == id, "Restarting after reorder displays the moved slide with its original identity");
            Check(restartedLink.Execute(new(SlideShowCommandKind.EndShow, again.DeckId, again.SessionId)).Succeeded,
                "The second show can also be ended");
            var namedShows = lease.Own(settings.NamedSlideShows);
            var named = lease.Own(namedShows.Add("LanStartWrite custom fixture",
                new[] { slides[5].SlideID, slides[2].SlideID, slides[4].SlideID }));
            settings.RangeType = PowerPoint.PpSlideShowRangeType.ppShowNamedSlideShow;
            settings.SlideShowName = "LanStartWrite custom fixture";
            var custom = lease.Own(settings.Run());
            var customReport = WaitFor(restartedLink, r => r.IsLive && r.CurrentSlide == 5);
            Check(customReport.CurrentSlide == 5 && customReport.NavigationSlides?.SequenceEqual(new[] { 5, 2, 4 }) == true,
                "A custom show exposes document pages in its actual show order");
            Check(restartedLink.Execute(new(SlideShowCommandKind.GoToSlide, customReport.DeckId, customReport.SessionId, 4)).Succeeded
                && WaitFor(restartedLink, r => r.CurrentSlide == 4).CurrentSlide == 4, "Custom-show jumps map document page 4 to show position 3");
            Check(!restartedLink.Execute(new(SlideShowCommandKind.GoToSlide, customReport.DeckId, customReport.SessionId, 1)).Succeeded,
                "A document page outside a custom show is rejected");
            Check(restartedLink.Execute(new(SlideShowCommandKind.EndShow, customReport.DeckId, customReport.SessionId)).Succeeded,
                "Custom shows can be ended without closing the document");
            Console.WriteLine($"PASS: {_checks} real Office checks.");
            return 0;
        }
        catch (COMException ex) when (app is null)
        {
            Console.WriteLine($"SKIP: PowerPoint automation is unavailable: {ex.Message}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            if (deck is not null)
            {
                try { deck.Saved = MsoTriState.msoTrue; deck.Close(); }
                catch (COMException) { }
            }
            if (app is not null)
            {
                try { if (app.Presentations.Count == 0) app.Quit(); }
                catch (COMException) { }
            }
        }
    }

    private static SlideShowLinkReport WaitFor(ComSlideShowLink link, Func<SlideShowLinkReport, bool> predicate)
    {
        var until = DateTime.UtcNow.AddSeconds(6);
        var report = link.Probe();
        while (!predicate(report) && DateTime.UtcNow < until) { Thread.Sleep(150); report = link.Probe(); }
        return report;
    }
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + description);
        Console.WriteLine("PASS: " + description);
        _checks++;
    }

    private static int Shot(string path)
    {
        var width = GetSystemMetrics(0);
        var height = GetSystemMetrics(1);
        using var bitmap = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var graphics = System.Drawing.Graphics.FromImage(bitmap);
        var destination = graphics.GetHdc();
        var source = GetDC(IntPtr.Zero);
        try
        {
            // SRCCOPY | CAPTUREBLT includes layered desktop content.
            if (!BitBlt(destination, 0, 0, width, height, source, 0, 0, unchecked((int)0x40CC0020))) return 1;
        }
        finally { graphics.ReleaseHdc(destination); ReleaseDC(IntPtr.Zero, source); }
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine($"Screenshot: {path} ({width}x{height})");
        return 0;
    }
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr destination, int x, int y, int w, int h, IntPtr source, int sx, int sy, int rop);
}

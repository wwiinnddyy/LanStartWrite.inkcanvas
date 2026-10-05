namespace LanStartWrite.Inkcanvas.Slideshow;

internal static class SlideShowStatus
{
    internal static SlideShowLinkReport Current { get; private set; } =
        new(SlideShowAvailability.Unknown, "开始放映后，会在这里显示连接状态。");
    internal static event Action<SlideShowLinkReport>? Changed;
    internal static void Update(SlideShowLinkReport report) { Current = report; Changed?.Invoke(report); }
}

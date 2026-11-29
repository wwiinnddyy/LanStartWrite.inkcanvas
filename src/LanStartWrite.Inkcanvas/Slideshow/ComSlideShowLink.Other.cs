#if !WINDOWS && !WINDOWS_COM
namespace LanStartWrite.Inkcanvas.Slideshow;

internal sealed class ComSlideShowLink : ISlideShowLink
{
    public string DisplayName => "内置联动";
    public SlideShowLinkReport Probe() => new(SlideShowAvailability.HostUnreachable, "内置联动仅支持 Windows。");
    public SlideShowCommandResult Execute(SlideShowCommand command) => SlideShowCommandResult.Failure("内置联动仅支持 Windows。");
    public void Dispose() { }
}
#endif

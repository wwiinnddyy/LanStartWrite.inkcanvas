namespace LanStartWrite.Inkcanvas.Slideshow;

/// <summary>Busy/error snapshots never end a session. Two confirmed idle snapshots close it.</summary>
internal sealed class SlideShowConnectionState
{
    internal bool IsPresenting { get; private set; }
    private int _idleSamples;
    internal SlideShowConnectionState(bool presenting = false) => IsPresenting = presenting;

    internal (bool Started, bool Ended) Accept(SlideShowLinkReport report)
    {
        if (report.IsLive)
        {
            var started = !IsPresenting;
            IsPresenting = true;
            _idleSamples = 0;
            return (started, false);
        }
        if (report.Availability is SlideShowAvailability.NotPresenting
            or SlideShowAvailability.HostUnreachable or SlideShowAvailability.NotImplemented)
        {
            if (++_idleSamples >= 2 && IsPresenting)
            {
                IsPresenting = false;
                return (false, true);
            }
        }
        else _idleSamples = 0;
        return (false, false);
    }
}

namespace LanStartWrite.Inkcanvas.Slideshow;

/// <summary>
/// A presentation adapter. The host serializes calls on one STA worker; implementations must not
/// return COM objects or UI elements. Probe is a complete snapshot, including after reconnect.
/// </summary>
public interface ISlideShowLink : IDisposable
{
    string DisplayName { get; }
    SlideShowLinkReport Probe();
    SlideShowCommandResult Execute(SlideShowCommand command);
}

/// <summary>Persisted values are stable: the earlier OfficeLink/pptmo entries used 1/2.</summary>
public enum SlideShowLinkMode { BuiltIn = 0, PowerLink = 1, Pptmon = 2 }

public enum SlideShowAvailability
{
    Unknown = 0, Ready, NotPresenting, NotImplemented, HostUnreachable, TemporarilyUnavailable,
}

public enum SlideShowState { Running = 1, Paused = 2, BlackScreen = 3, WhiteScreen = 4, EndScreen = 5 }

[Flags]
public enum SlideShowCapabilities
{
    None = 0, Next = 1, Previous = 2, GoToSlide = 4, EndShow = 8,
    Navigation = Next | Previous | GoToSlide | EndShow,
}

/// <summary>Physical desktop pixels; negative origins on secondary monitors are valid.</summary>
public readonly record struct SlideShowBounds(int Left, int Top, int Width, int Height)
{
    public bool IsValid => Width > 0 && Height > 0;
}

/// <summary>
/// CurrentSlide is the 1-based index in the document, NOT CurrentShowPosition in a custom show.
/// DeckId identifies a document, SlideId survives reordering, SessionId identifies a live show.
/// SlideIds, when supplied, contains the stable ID of every document slide in document order.
/// Logical slide dimensions use the same units as the host's PageSetup (normally points).
/// </summary>
public sealed record SlideShowLinkReport(
    SlideShowAvailability Availability,
    string Detail,
    int SlideCount = 0,
    int CurrentSlide = 0,
    string DeckId = "")
{
    public string SlideId { get; init; } = "";
    public string SessionId { get; init; } = "";
    public string HostName { get; init; } = "";
    public bool CanPersist { get; init; }
    public IReadOnlyList<string>? SlideIds { get; init; }
    /// <summary>1-based document pages in the running show's order; null means all document pages.</summary>
    public IReadOnlyList<int>? NavigationSlides { get; init; }
    public double SlideWidth { get; init; } = 960;
    public double SlideHeight { get; init; } = 540;
    public SlideShowBounds? Bounds { get; init; }
    public SlideShowState State { get; init; } = SlideShowState.Running;
    public SlideShowCapabilities Capabilities { get; init; } = SlideShowCapabilities.Navigation;
    public DateTimeOffset ObservedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public bool IsLive => Availability == SlideShowAvailability.Ready
        && SlideCount is > 0 and <= 10000 && CurrentSlide >= 1 && CurrentSlide <= SlideCount
        && !string.IsNullOrWhiteSpace(DeckId) && !string.IsNullOrWhiteSpace(SlideId)
        && !string.IsNullOrWhiteSpace(SessionId)
        && double.IsFinite(SlideWidth) && double.IsFinite(SlideHeight)
        && SlideWidth > 0 && SlideHeight > 0;
}

public enum SlideShowCommandKind { Next, Previous, GoToSlide, EndShow }

/// <summary>Adapters must reject commands if the expected document or session has changed.</summary>
public sealed record SlideShowCommand(
    SlideShowCommandKind Kind, string DeckId, string SessionId, int SlideNumber = 0);

public sealed record SlideShowCommandResult(bool Succeeded, string? Error = null)
{
    public static SlideShowCommandResult Success { get; } = new(true);
    public static SlideShowCommandResult Failure(string error) => new(false, error);
}

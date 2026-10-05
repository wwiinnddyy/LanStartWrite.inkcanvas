namespace LanStartWrite.Inkcanvas.Slideshow;

/// <summary>
/// Power Link and pptmon register an adapter factory here during application startup.
/// Registration never starts a host process. Factories run on the integration STA worker.
/// </summary>
public static class SlideShowLinkProviders
{
    private static readonly object Gate = new();
    private static readonly Dictionary<SlideShowLinkMode, Func<ISlideShowLink>> Factories = [];
    public static event Action? Changed;

    public static void Register(SlideShowLinkMode mode, Func<ISlideShowLink> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (mode is not (SlideShowLinkMode.PowerLink or SlideShowLinkMode.Pptmon))
            throw new ArgumentOutOfRangeException(nameof(mode));
        lock (Gate) Factories[mode] = factory;
        Changed?.Invoke();
    }

    public static void Unregister(SlideShowLinkMode mode)
    {
        bool removed;
        lock (Gate) removed = Factories.Remove(mode);
        if (removed) Changed?.Invoke();
    }

    public static bool IsRegistered(SlideShowLinkMode mode)
    {
        lock (Gate) return Factories.ContainsKey(mode);
    }

    public static ISlideShowLink? Create(SlideShowLinkMode mode)
    {
        Func<ISlideShowLink>? factory;
        lock (Gate) Factories.TryGetValue(mode, out factory);
        return factory?.Invoke();
    }
}

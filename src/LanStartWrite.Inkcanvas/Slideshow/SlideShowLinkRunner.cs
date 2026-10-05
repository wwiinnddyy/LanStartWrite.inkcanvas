using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace LanStartWrite.Inkcanvas.Slideshow;

/// <summary>One apartment and one queue for an adapter's entire lifetime. No COM RCWs reach the UI.</summary>
internal sealed class SlideShowLinkRunner : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Func<ISlideShowLink> _factory;
    private ISlideShowLink? _link;
    private int _disposed;

    internal SlideShowLinkRunner(Func<ISlideShowLink> factory)
    {
        _factory = factory;
        var thread = new Thread(Run) { IsBackground = true, Name = "Presentation integration" };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    internal Task<SlideShowLinkReport> ProbeAsync() => Enqueue(() => Link.Probe());
    internal Task<SlideShowCommandResult> ExecuteAsync(SlideShowCommand command, CancellationToken cancellation) =>
        Enqueue(() => Link.Execute(command), cancellation);
    private ISlideShowLink Link => _link ??= _factory();

    private Task<T> Enqueue<T>(Func<T> operation, CancellationToken cancellation = default)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Volatile.Read(ref _disposed) != 0) return Task.FromException<T>(new ObjectDisposedException(nameof(SlideShowLinkRunner)));
        try
        {
            _queue.Add(() =>
            {
                if (cancellation.IsCancellationRequested) { completion.TrySetCanceled(cancellation); return; }
                try { completion.TrySetResult(operation()); }
                catch (Exception ex) { completion.TrySetException(ex); }
            });
        }
        catch (InvalidOperationException) { completion.TrySetException(new ObjectDisposedException(nameof(SlideShowLinkRunner))); }
        return completion.Task;
    }

    private void Run()
    {
        var initialized = OperatingSystem.IsWindows() && OleInitialize(IntPtr.Zero) >= 0;
        try
        {
            while (!_queue.IsCompleted)
            {
                if (_queue.TryTake(out var operation, 40)) operation();
                if (initialized) PumpMessages();
            }
        }
        finally
        {
            try { _link?.Dispose(); }
            catch (Exception ex) { LanStartWrite.Inkcanvas.Diagnostics.AppLog.Write("放映", $"联动释放失败：{ex.Message}"); }
            _queue.Dispose();
            if (initialized) OleUninitialize();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _queue.CompleteAdding();
        // Never join this thread from the UI: a busy Office RPC can be outstanding.
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Hwnd;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }
    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Message message);
    private static void PumpMessages()
    {
        while (PeekMessage(out var message, IntPtr.Zero, 0, 0, 1))
        {
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
    }
}

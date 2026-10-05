using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dusk.Ink.Document;
using Dusk.Ink.Model;
using Dusk.Ink.Primitives;

namespace LanStartWrite.Inkcanvas.Slideshow;

/// <summary>Detached ink data, indexed by document and stable slide ID. Writes are atomic and serialized.</summary>
internal sealed class SlideShowInkMemory
{
    internal static SlideShowInkMemory Shared { get; } = new();
    internal static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LanStartWrite", "PresentationInk");
    private readonly string _directory;
    private readonly Dictionary<string, DeckRecord> _decks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unreadable = new(StringComparer.Ordinal);
    private readonly HashSet<string> _diskLoaded = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _writer = new(1);
    private readonly object _gate = new();
    internal string? Error { get; private set; }

    internal SlideShowInkMemory(string? directory = null) => _directory = directory ?? DefaultDirectory;

    internal void Restore(string deckId, string slideId, InkDocument document, bool readDisk)
    {
        PageRecord? page;
        lock (_gate) GetDeck(deckId, readDisk).Pages.TryGetValue(slideId, out page);
        if (page is null) { document.Replace([]); document.History?.Clear(); return; }
        try
        {
            if (page.Strokes is null || page.Strokes.Length > 100000)
                throw new InvalidDataException("Invalid stroke collection.");
            var ids = new HashSet<int>();
            var strokes = page.Strokes.Select(record =>
            {
                if (record is null || record.Id <= 0 || record.Id >= int.MaxValue || !ids.Add(record.Id))
                    throw new InvalidDataException("Duplicate or invalid stroke ID.");
                return record.ToStroke();
            }).ToArray();
            document.Replace(strokes);
            document.History?.Clear();
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
        {
            Error = "这一页的批注记忆无法读取；原存档已保留。";
            lock (_gate) _unreadable.Add(deckId);
        }
    }

    internal void Capture(string deckId, string slideId, InkDocument document, bool persist)
    {
        if (string.IsNullOrEmpty(deckId) || string.IsNullOrEmpty(slideId)) return;
        var page = new PageRecord([.. document.Strokes.Where(s => s.Kind != StrokeKind.Laser).Select(StrokeRecord.Capture)]);
        lock (_gate)
        {
            GetDeck(deckId, persist).Pages[slideId] = page;
            if (persist && !_unreadable.Contains(deckId)) _pending.Add(deckId);
        }
    }

    internal async Task FlushAsync()
    {
        await _writer.WaitAsync().ConfigureAwait(false);
        try
        {
            DeckRecord[] decks;
            lock (_gate)
            {
                decks = _pending.Select(id => new DeckRecord
                {
                    DeckId = id, Pages = new(_decks[id].Pages, StringComparer.Ordinal),
                }).ToArray();
                _pending.Clear();
            }
            foreach (var deck in decks)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        Directory.CreateDirectory(_directory);
                        var path = PathFor(deck.DeckId);
                        var temp = path + ".tmp";
                        try
                        {
                            File.WriteAllText(temp, JsonSerializer.Serialize(deck));
                            File.Move(temp, path, overwrite: true);
                        }
                        finally { if (File.Exists(temp)) File.Delete(temp); }
                    }).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    Error = "批注记忆未能保存；本次使用期间仍可恢复。";
                    lock (_gate) _pending.Add(deck.DeckId);
                }
            }
        }
        finally { _writer.Release(); }
    }

    internal string PathFor(string deckId) => Path.Combine(_directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(deckId))) + ".json");

    private DeckRecord GetDeck(string deckId, bool readDisk)
    {
        _decks.TryGetValue(deckId, out var session);
        if (session is not null && (!readDisk || _diskLoaded.Contains(deckId))) return session;
        DeckRecord deck;
        deck = new() { DeckId = deckId };
        var path = PathFor(deckId);
        if (readDisk) _diskLoaded.Add(deckId);
        if (readDisk && File.Exists(path))
        {
            try
            {
                if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new InvalidDataException("Ink file too large.");
                var loaded = JsonSerializer.Deserialize<DeckRecord>(File.ReadAllText(path));
                if (loaded is null || loaded.Version != 1 || loaded.DeckId != deckId
                    || loaded.Pages is null || loaded.Pages.Count > 10000
                    || loaded.Pages.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value is null))
                    throw new InvalidDataException("Invalid ink document.");
                deck = loaded;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                Error = "批注记忆无法读取；原存档已保留，本次可继续书写。";
                _unreadable.Add(deckId);
            }
        }
        if (session is not null)
            foreach (var page in session.Pages) deck.Pages[page.Key] = page.Value;
        _decks[deckId] = deck;
        return deck;
    }

    internal sealed class DeckRecord
    {
        public int Version { get; init; } = 1;
        public string DeckId { get; init; } = "";
        public Dictionary<string, PageRecord> Pages { get; init; } = new(StringComparer.Ordinal);
    }
    internal sealed record PageRecord(StrokeRecord[] Strokes);
    internal sealed record PointRecord(double X, double Y, float Pressure, long Timestamp,
        float TiltX, float TiltY, float ContactWidth, float ContactHeight)
    {
        internal InkStylusPoint ToPoint()
        {
            if (!double.IsFinite(X) || !double.IsFinite(Y) || !float.IsFinite(Pressure)
                || !float.IsFinite(TiltX) || !float.IsFinite(TiltY)
                || !float.IsFinite(ContactWidth) || !float.IsFinite(ContactHeight))
                throw new InvalidDataException("Invalid ink point.");
            return new(X, Y, Pressure, Timestamp)
            { TiltX = TiltX, TiltY = TiltY, ContactWidth = ContactWidth, ContactHeight = ContactHeight };
        }
    }
    internal sealed record TipRecord(string[] Names, double[] Values, bool Enabled);
    internal sealed record StrokeRecord(int Id, StrokeKind Kind, uint Color, double Width, double Height,
        PenTipShape TipShape, bool IgnorePressure, double MinPressure, double MaxPressure,
        double PressureReference, double PressureGamma, InkLineStyle LineStyle,
        double DashLength, double DashGap, double DotGap, RadiusSource RadiusSource,
        double ContactSizeScale, double ReferenceContactSize, double PatternStartArc,
        PointRecord[] Points, TipRecord? Tip)
    {
        internal static StrokeRecord Capture(InkingStroke stroke)
        {
            var a = stroke.Attributes;
            var color = (uint)(a.Color.A << 24 | a.Color.R << 16 | a.Color.G << 8 | a.Color.B);
            return new(stroke.Id.Value, stroke.Kind, color, a.Width, a.Height, a.PenTipShape,
                a.IgnorePressure, a.MinPressureRadiusScale, a.MaxPressureRadiusScale,
                a.PressureReference, a.PressureGamma, a.LineStyle, a.DashLength, a.DashGap,
                a.DotGap, a.RadiusSource, a.ContactSizeScale, a.ReferenceContactSize, stroke.PatternStartArc,
                [.. stroke.Points.Select(p => new PointRecord(p.X, p.Y, p.Pressure, p.Timestamp,
                    p.TiltX, p.TiltY, p.ContactWidth, p.ContactHeight))],
                stroke.TipSnapshot is { } tip ? new([.. tip.Names], [.. tip.Values], tip.Enabled) : null);
        }
        internal InkingStroke ToStroke()
        {
            var numbers = new[] { Width, Height, MinPressure, MaxPressure, PressureReference, PressureGamma,
                DashLength, DashGap, DotGap, ContactSizeScale, ReferenceContactSize, PatternStartArc };
            if (Points is null || Points.Length > 1000000 || Points.Any(point => point is null) || numbers.Any(n => !double.IsFinite(n))
                || Width <= 0 || Height <= 0 || !Enum.IsDefined(Kind) || Kind == StrokeKind.Laser
                || !Enum.IsDefined(TipShape) || !Enum.IsDefined(LineStyle) || !Enum.IsDefined(RadiusSource))
                throw new InvalidDataException("Invalid ink attributes.");
            var attributes = new DrawingAttributes
            {
                Color = new InkColor((byte)(Color >> 16), (byte)(Color >> 8), (byte)Color, (byte)(Color >> 24)),
                Width = Width, Height = Height, Kind = Kind, PenTipShape = TipShape,
                IgnorePressure = IgnorePressure, MinPressureRadiusScale = MinPressure, MaxPressureRadiusScale = MaxPressure,
                PressureReference = PressureReference, PressureGamma = PressureGamma,
                LineStyle = LineStyle, DashLength = DashLength, DashGap = DashGap, DotGap = DotGap,
                RadiusSource = RadiusSource, ContactSizeScale = ContactSizeScale, ReferenceContactSize = ReferenceContactSize,
            };
            InkId.ReserveUpTo(Id);
            var stroke = new InkingStroke(new InkId(Id), attributes, Kind) { PatternStartArc = PatternStartArc };
            foreach (var point in Points) stroke.Append(point.ToPoint());
            if (Tip is not null)
            {
                if (Tip.Names is null || Tip.Values is null || Tip.Names.Length != Tip.Values.Length
                    || Tip.Values.Any(v => !double.IsFinite(v))) throw new InvalidDataException("Invalid tip snapshot.");
                stroke.AttachTipSnapshot(new StrokeTipSnapshot(Tip.Names, Tip.Values, Tip.Enabled));
            }
            return stroke;
        }
    }
}

using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;

namespace Feather.Core;

/// <summary>Counts frames second by second, only while flying, so menus and pauses don't flatter the result.</summary>
public sealed class FrameMeter
{
    private readonly List<int> _seconds = [];
    private long _second = -1;
    private int _count;
    private bool _flying, _whole;

    public int Seconds => _seconds.Count;
    /// <summary>The last whole second.</summary>
    public double Now { get; private set; }

    public void Flying(bool flying)
    {
        if (flying == _flying) return;
        _flying = flying;
        _whole = false; // A second that was only partly flown doesn't count.
    }

    /// <param name="at">Seconds since any fixed moment.</param>
    public void Frame(double at)
    {
        var second = (long)Math.Floor(at);
        if (second != _second)
        {
            if (_whole && _flying && second == _second + 1)
            {
                _seconds.Add(_count);
                Now = _count;
            }
            _whole = _flying && _second >= 0;
            _second = second;
            _count = 0;
        }
        _count++;
    }

    /// <summary>The average, and what 19 of every 20 seconds stayed above. Null for less than 20 seconds of flying.</summary>
    public (double Average, double Steady)? Result => _seconds.Count < 20 ? null
        : (_seconds.Average(), _seconds.Order().ElementAt(_seconds.Count / 20));
}

/// <summary>
/// Listens to the running sim over its own local data link, the way charts and maps do. It only reads:
/// frames as they're drawn, the aircraft's name and its position. Message layout as documented by the
/// open source node-simconnect project.
/// </summary>
public sealed class SimLink
{
    public const string SimPipe = @"Microsoft Flight Simulator\SimConnect";
    private const int Header = 12;
    private const uint FrameEvent = 1, SimEvent = 2, PauseEvent = 3;
    private readonly Lock _lock = new();
    private (double Lat, double Lon)? _last;
    private bool _inSim, _paused;

    public FrameMeter Meter { get; private set; } = new();
    public string? Aircraft { get; private set; }
    public double Miles { get; private set; }
    public bool IsLinked { get; private set; }
    public bool IsFlying { get { lock (_lock) return _inSim && !_paused; } }

    /// <summary>A second count that starts now, for measuring one stretch by itself.</summary>
    public FrameMeter Measure()
    {
        var extra = new FrameMeter();
        lock (_lock)
        {
            extra.Flying(_inSim && !_paused);
            _extra = extra;
        }
        return extra;
    }
    private FrameMeter? _extra;

    /// <summary>Connects and reads until the sim ends the link. Returns false when there was no link to open.</summary>
    public async Task<bool> Listen(string pipe, CancellationToken cancel)
    {
        await using var stream = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await stream.ConnectAsync(2000, cancel);
            var sent = 0;
            foreach (var packet in Greeting()) await stream.WriteAsync(Seal(packet, sent++), cancel);
            await stream.FlushAsync(cancel);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var size = new byte[4];
            while (true)
            {
                await stream.ReadExactlyAsync(size, cancel);
                var length = BinaryPrimitives.ReadInt32LittleEndian(size);
                if (length is < Header or > 1 << 20) throw new InvalidDataException("The sim sent something Feather doesn't understand.");
                var body = new byte[length - 4];
                await stream.ReadExactlyAsync(body, cancel);
                if (!Handle(BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4)), body.AsMemory(Header - 4), clock.Elapsed.TotalSeconds)) break;
            }
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
        {
            return IsLinked; // Not started far enough yet, or it just ended.
        }
        finally
        {
            IsLinked = false;
            lock (_lock) { _inSim = false; Meter.Flying(false); _extra?.Flying(false); }
        }
    }

    /// <summary>Takes in one message. False when the sim says goodbye.</summary>
    private bool Handle(int kind, ReadOnlyMemory<byte> data, double at)
    {
        var span = data.Span;
        switch (kind)
        {
            case 2: // Open
                IsLinked = true;
                break;
            case 3: // Quit
                return false;
            case 4 when span.Length >= 12: // Event
                var (id, value) = (BinaryPrimitives.ReadUInt32LittleEndian(span[4..]), BinaryPrimitives.ReadUInt32LittleEndian(span[8..]));
                lock (_lock)
                {
                    if (id == SimEvent) _inSim = value != 0;
                    else if (id == PauseEvent) _paused = value != 0;
                    Meter.Flying(_inSim && !_paused);
                    _extra?.Flying(_inSim && !_paused);
                }
                break;
            case 7: // A frame was drawn
                lock (_lock) { Meter.Frame(at); _extra?.Frame(at); }
                break;
            case 8 when span.Length >= 28 + 256 + 16: // The aircraft, once a second
                var title = span.Slice(28, 256);
                var end = title.IndexOf((byte)0);
                Aircraft = Encoding.UTF8.GetString(end < 0 ? title : title[..end]).Trim() is { Length: > 0 } name ? name : Aircraft;
                Move(BinaryPrimitives.ReadDoubleLittleEndian(span[(28 + 256)..]), BinaryPrimitives.ReadDoubleLittleEndian(span[(28 + 264)..]));
                break;
        }
        return true;
    }

    private void Move(double lat, double lon)
    {
        if (!IsFlying || !double.IsFinite(lat) || !double.IsFinite(lon) || Math.Abs(lat) > 90) return;
        if (_last is { } from)
        {
            var step = Distance(from, (lat, lon));
            if (step < 2) Miles += step; // More than that in a second is someone moving the aircraft on the map.
        }
        _last = (lat, lon);
    }

    /// <summary>Nautical miles between two places.</summary>
    internal static double Distance((double Lat, double Lon) a, (double Lat, double Lon) b)
    {
        static double Rad(double degrees) => degrees * Math.PI / 180;
        var h = Math.Pow(Math.Sin(Rad(b.Lat - a.Lat) / 2), 2) + Math.Cos(Rad(a.Lat)) * Math.Cos(Rad(b.Lat)) * Math.Pow(Math.Sin(Rad(b.Lon - a.Lon) / 2), 2);
        return 2 * 3440.065 * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    // --- What Feather sends ---

    private static IEnumerable<(uint Kind, byte[] Body)> Greeting()
    {
        // Version 5 is the one from Flight Simulator 2020. The 2024 sim still answers it, for the tools made back then.
        yield return (0x01, [.. Text("Feather"), .. Int(0), 0, (byte)'H', (byte)'K', 0, .. Int(11), .. Int(0), .. Int(62651), .. Int(3)]);
        yield return (0x17, [.. Int(FrameEvent), .. Text("Frame")]);
        yield return (0x17, [.. Int(SimEvent), .. Text("Sim")]);
        yield return (0x17, [.. Int(PauseEvent), .. Text("Pause")]);
        yield return Datum("TITLE", "", 9);
        yield return Datum("PLANE LATITUDE", "degrees", 4);
        yield return Datum("PLANE LONGITUDE", "degrees", 4);
        // The person's own aircraft, every second.
        yield return (0x0E, [.. Int(1), .. Int(1), .. Int(0), .. Int(4), .. Int(0), .. Int(0), .. Int(0), .. Int(0)]);
    }

    private static (uint, byte[]) Datum(string name, string units, uint type) => (0x0C, [.. Int(1), .. Text(name), .. Text(units), .. Int(type), .. Int(0), .. Int(uint.MaxValue)]);

    private static byte[] Seal((uint Kind, byte[] Body) packet, int number) =>
        [.. Int((uint)(16 + packet.Body.Length)), .. Int(5), .. Int(0xF0000000 | packet.Kind), .. Int((uint)number), .. packet.Body];

    private static byte[] Int(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Text(string text)
    {
        var bytes = new byte[256];
        Encoding.Latin1.GetBytes(text, bytes);
        return bytes;
    }
}

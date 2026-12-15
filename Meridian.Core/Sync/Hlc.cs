namespace Meridian.Core.Sync;

/// <summary>Hybrid logical clock timestamp. String form sorts lexicographically == chronologically,
/// so SQLite can compare `hlc` columns directly (TEXT comparison).</summary>
public readonly record struct Hlc(long WallMs, int Counter, string Node) : IComparable<Hlc>
{
    public int CompareTo(Hlc o)
    {
        var c = WallMs.CompareTo(o.WallMs); if (c != 0) return c;
        c = Counter.CompareTo(o.Counter); if (c != 0) return c;
        return string.CompareOrdinal(Node, o.Node);
    }
    public static bool operator <(Hlc a, Hlc b) => a.CompareTo(b) < 0;
    public static bool operator >(Hlc a, Hlc b) => a.CompareTo(b) > 0;
    public static bool operator <=(Hlc a, Hlc b) => a.CompareTo(b) <= 0;
    public static bool operator >=(Hlc a, Hlc b) => a.CompareTo(b) >= 0;

    public override string ToString() => $"{WallMs:D15}-{Counter:X4}-{Node}";

    public static Hlc Parse(string s)
    {
        var p = s.Split('-', 3);
        if (p.Length != 3 || p[2].Length == 0) throw new FormatException($"Bad HLC '{s}'");
        return new Hlc(long.Parse(p[0]), Convert.ToInt32(p[1], 16), p[2]);
    }
}

public sealed class HlcClock
{
    private readonly object _gate = new();
    private readonly Func<long> _physicalMs;
    private readonly long _maxDriftMs;
    private Hlc _last;

    public string Node { get; }

    public HlcClock(string nodeId, Func<long>? physicalMs = null, long maxDriftMs = 3_600_000)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) throw new ArgumentException("nodeId required");
        Node = nodeId;
        _physicalMs = physicalMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _maxDriftMs = maxDriftMs;
        _last = new Hlc(0, 0, nodeId);
    }

    /// <summary>Timestamp for a local event/write.</summary>
    public Hlc Now()
    {
        lock (_gate)
        {
            var pt = _physicalMs();
            _last = pt > _last.WallMs ? new Hlc(pt, 0, Node) : Bump(_last.WallMs, _last.Counter + 1);
            return _last;
        }
    }

    /// <summary>Merge a remote timestamp so our next write sorts after everything we've seen.</summary>
    public Hlc Receive(Hlc remote)
    {
        lock (_gate)
        {
            var pt = _physicalMs();
            if (remote.WallMs - pt > _maxDriftMs) throw new InvalidOperationException("Remote clock too far ahead.");
            var l = Math.Max(Math.Max(_last.WallMs, remote.WallMs), pt);
            int c;
            if (l == _last.WallMs && l == remote.WallMs) c = Math.Max(_last.Counter, remote.Counter) + 1;
            else if (l == _last.WallMs) c = _last.Counter + 1;
            else if (l == remote.WallMs) c = remote.Counter + 1;
            else c = 0;
            _last = Bump(l, c);
            return _last;
        }
    }

    private Hlc Bump(long wall, int counter) => counter > 0xFFFF ? new Hlc(wall + 1, 0, Node) : new Hlc(wall, counter, Node);
}

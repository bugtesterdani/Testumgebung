namespace Testumgebung.Persistence.Results;

/// <summary>Fixed-size ring of unformatted references, ordered oldest to newest on snapshot.</summary>
public sealed class FlightRecorderBuffer
{
    private readonly object?[] _entries;
    private readonly object _gate = new();
    private int _next, _count;
    private bool _closed;

    public FlightRecorderBuffer(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _entries = new object[capacity];
    }

    public void Add(object entry)
    {
        lock (_gate)
        {
            if (_closed) return;
            _entries[_next] = entry;
            _next = (_next + 1) % _entries.Length;
            if (_count < _entries.Length) _count++;
        }
    }

    public object[] Snapshot()
    {
        lock (_gate)
        {
            var result = new object[_count];
            var start = (_next + _entries.Length - _count) % _entries.Length;
            var first = Math.Min(_count, _entries.Length - start);
            Array.Copy(_entries, start, result, 0, first);
            Array.Copy(_entries, 0, result, first, _count - first);
            return result;
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            Array.Clear(_entries);
            _count = _next = 0;
        }
    }
}

/// <summary>Rolling hour limit shared by all runs at a station; no disk access.</summary>
public sealed class FlightRecorderRateLimit(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Queue<DateTimeOffset> _recent = new();
    private int _suppressed;

    public bool TryReserve(out int suppressed)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            while (_recent.TryPeek(out var oldest) && now - oldest >= TimeSpan.FromHours(1)) _recent.Dequeue();
            if (_recent.Count >= 20)
            {
                if (_suppressed < int.MaxValue) _suppressed++;
                suppressed = 0;
                return false;
            }
            _recent.Enqueue(now);
            suppressed = _suppressed;
            _suppressed = 0;
            return true;
        }
    }
}

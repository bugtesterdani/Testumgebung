using System.Text;
using System.Text.Json;

namespace Testumgebung.Engine;

public sealed record OperatorViewMessage(string Type, string Json);

public enum OperatorViewPostResult
{
    Accepted,
    DroppedOldest,
    Closed,
    Invalid,
    RateLimited,
}

/// <summary>Messages are data only, owned by one opened view and consumed by the engine.</summary>
public sealed class OperatorViewInbox(TimeProvider? clock = null)
{
    public const int Capacity = 1000;
    public const int MaximumBytes = 256 * 1024;
    public const int MaximumPerSecond = 50;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly List<OperatorViewMessage> _messages = [];
    private readonly Queue<long> _accepted = new();
    private TaskCompletionSource _changed = NewSignal();
    private bool _closed;

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public OperatorViewPostResult Post(string type, string json)
    {
        if (!ValidType(type) || !ValidJson(json)) return OperatorViewPostResult.Invalid;
        lock (_gate)
        {
            if (_closed) return OperatorViewPostResult.Closed;
            if (!AcceptRate()) return OperatorViewPostResult.RateLimited;
            var overflow = _messages.Count == Capacity;
            if (overflow) _messages.RemoveAt(0);
            _messages.Add(new(type, json));
            Signal();
            return overflow ? OperatorViewPostResult.DroppedOldest : OperatorViewPostResult.Accepted;
        }
    }

    public static bool ValidType(string? type)
        => type is { Length: > 0 and <= 64 } && type.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool ValidJson(string? json)
    {
        if (json is null || Encoding.UTF8.GetByteCount(json) > MaximumBytes) return false;
        try { using var parsed = JsonDocument.Parse(json); return true; }
        catch (JsonException) { return false; }
    }

    private bool AcceptRate()
    {
        var now = _clock.GetTimestamp();
        while (_accepted.TryPeek(out var oldest) && _clock.GetElapsedTime(oldest, now) >= TimeSpan.FromSeconds(1))
            _accepted.Dequeue();
        if (_accepted.Count >= MaximumPerSecond) return false;
        _accepted.Enqueue(now);
        return true;
    }

    private void Signal()
    {
        var signal = _changed;
        _changed = NewSignal();
        signal.TrySetResult();
    }

    public async Task<OperatorViewMessage?> WaitAsync(IReadOnlySet<string> types, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (timeout < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        var start = _clock.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task changed;
            lock (_gate)
            {
                if (_closed) return null;
                var index = _messages.FindIndex(message => types.Contains(message.Type));
                if (index >= 0)
                {
                    var message = _messages[index];
                    _messages.RemoveAt(index);
                    return message;
                }
                changed = _changed.Task;
            }
            var remaining = timeout - _clock.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero) return null;
            try { await changed.WaitAsync(remaining, _clock, cancellationToken).ConfigureAwait(false); }
            catch (TimeoutException) { return null; }
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _messages.Clear();
            Signal();
        }
    }
}

using System.Collections.Concurrent;
using Testumgebung.Engine;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation;

/// <summary>Ein UI-Auftrag je Ansicht, begrenzte Zeitscheiben und unveränderte Reihenfolge an Ereignisgrenzen.</summary>
public sealed class EngineEventPump(IUiDispatcher dispatcher, Action<EngineEvent> handle, TimeProvider? timeProvider = null) : IDisposable
{
    private const int MaxEvents = 2000;
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(15);
    private readonly ConcurrentQueue<object> _queue = new();
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly Queue<object> _pending = new();
    private int _scheduled;
    private int _disposed;
    private int _pendingCount;
    private int _queuedCount;
    /// <summary>Thread-safe diagnostic count, including the coalesced UI batch.</summary>
    public int Backlog => Volatile.Read(ref _disposed) != 0 ? 0 :
        Math.Max(0, Volatile.Read(ref _queuedCount)) + Volatile.Read(ref _pendingCount);
    /// <summary>Rückstau des aktuell angezeigten Stapels; nur im UI-Handler auswerten.</summary>
    public bool IsBacklogged { get; private set; }
    /// <summary>Im UI-Kontext: alle Ereignisse und Folgeanzeigen sind abgearbeitet.</summary>
    public bool IsIdle => Volatile.Read(ref _scheduled) == 0 && _queue.IsEmpty;
    /// <summary>Meldet im UI-Kontext, dass auch Abschlussanzeigen abgearbeitet sind.</summary>
    public event Action? Drained;

    public void Enqueue(EngineEvent item) => Add(item);
    /// <summary>Abschlussanzeige nach allen davor eingereihten Ereignissen.</summary>
    public void Post(Action action) => Add(action);
    private void Add(object item)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Interlocked.Increment(ref _queuedCount);
        _queue.Enqueue(item);
        Schedule(false);
    }
    private void Schedule(bool delayed)
    {
        if (Interlocked.CompareExchange(ref _scheduled, 1, 0) != 0) return;
        if (delayed) dispatcher.PostBackground(Drain, TimeSpan.FromMilliseconds(100));
        else dispatcher.PostBackground(Drain);
    }
    private void Drain()
    {
        var started = _clock.GetTimestamp();
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (_pending.Count == 0) ReadBatch(started);
            do
            {
                if (!_pending.TryDequeue(out var item)) break;
                Interlocked.Decrement(ref _pendingCount);
                if (item is EngineEvent engineEvent) handle(engineEvent);
                else ((Action)item)();
            } while (Volatile.Read(ref _disposed) == 0 && _clock.GetElapsedTime(started) < Budget);
        }
        finally
        {
            Interlocked.Exchange(ref _scheduled, 0);
            if (Volatile.Read(ref _disposed) == 0 && (_pending.Count > 0 || !_queue.IsEmpty)) Schedule(true);
            else if (Volatile.Read(ref _disposed) == 0) Drained?.Invoke();
        }
    }
    private void ReadBatch(long started)
    {
        IsBacklogged = _queue.Count > 1000;
        var batch = new EngineEventBatch(IsBacklogged);
        var count = 0;
        while (count++ < MaxEvents && _clock.GetElapsedTime(started) < Budget / 2 && _queue.TryDequeue(out var item))
        {
            Interlocked.Decrement(ref _queuedCount);
            batch.Add(item);
        }
        foreach (var item in batch.Items())
        {
            _pending.Enqueue(item);
            Interlocked.Increment(ref _pendingCount);
        }
    }
    /// <summary>Eine ersetzte Laufanzeige erhält keine verspäteten Ereignisse des vorherigen Laufs.</summary>
    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
        _queue.Clear();
    }
}

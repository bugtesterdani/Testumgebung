using Testumgebung.Contracts;

namespace Testumgebung.Instruments;

/// <summary>Retains the old resource and lock in the interrupted execution context, including late continuations.</summary>
internal sealed class PreemptibleSession<T>(Func<T> open, Action<T, string> interrupt, bool requiresClosed = false) where T : class
{
    private int _closing;
    private sealed class Generation
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal T? Resource;
        internal int Interrupted;
        internal int Opening;
        internal int Closing;
        internal readonly object OpenGate = new();
    }
    private Generation _current = new();
    private readonly AsyncLocal<Generation?> _operation = new();
    private Generation Current => _operation.Value ?? Volatile.Read(ref _current);
    internal SemaphoreSlim Gate => Current.Gate;
    internal IDisposable Enter()
    {
        var previous = _operation.Value;
        _operation.Value = previous ?? Volatile.Read(ref _current);
        return new Scope(() => _operation.Value = previous);
    }
    internal void Check()
    {
        if (Volatile.Read(ref Current.Interrupted) != 0 || !ReferenceEquals(Current, Volatile.Read(ref _current)))
            throw new InstrumentException("Gerätesitzung durch Notabschaltung unterbrochen.");
    }
    internal T Value
    {
        get
        {
            Check();
            if (requiresClosed && Volatile.Read(ref _closing) != 0)
                throw new InstrumentException("Freigabe der vorherigen Gerätesitzung noch nicht bestätigt.");
            var generation = Current;
            lock (generation.OpenGate)
            {
                Interlocked.Increment(ref generation.Opening);
                try
                {
                    Check();
                    var resource = generation.Resource ??= open();
                    Check();
                    return resource;
                }
                finally
                {
                    EndOpen(generation);
                }
            }
        }
    }
    /// <summary>Track native initialization as well as resource construction, so fixed channel handles cannot overlap generations.</summary>
    internal void OpenNative(Action<T> initialize)
    {
        using var access = Enter();
        var generation = Current;
        lock (generation.OpenGate)
        {
            Interlocked.Increment(ref generation.Opening);
            try { Check(); initialize(Value); Check(); }
            finally { EndOpen(generation); }
        }
    }
    private void EndOpen(Generation generation)
    {
        if (Interlocked.Decrement(ref generation.Opening) == 0)
            CompleteClose(generation, "Verbindungsaufbau während Notabschaltung");
    }
    internal void Preempt(string reason)
    {
        Interlocked.Increment(ref _closing);
        var old = Interlocked.Exchange(ref _current, new Generation());
        Interlocked.Exchange(ref old.Interrupted, 1);
        Interlocked.Exchange(ref old.Closing, 1);
        if (Volatile.Read(ref old.Opening) == 0) CompleteClose(old, reason);
    }
    private void CompleteClose(Generation generation, string reason)
    {
        if (Interlocked.CompareExchange(ref generation.Closing, 2, 1) != 1) return;
        if (Interlocked.Exchange(ref generation.Resource, null) is { } resource) interrupt(resource, reason);
        Interlocked.Decrement(ref _closing);
    }
    internal void DisposeCurrent(Action<T> dispose)
    {
        if (Volatile.Read(ref _current.Resource) is { } resource) dispose(resource);
    }
    private sealed class Scope(Action restore) : IDisposable { public void Dispose() => restore(); }
}

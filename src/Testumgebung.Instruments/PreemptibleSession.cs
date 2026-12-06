using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Testumgebung.Instruments;

/// <summary>Retains the old resource and lock in the interrupted execution context, including late continuations.</summary>
internal sealed class PreemptibleSession<T>(Func<T> open, Action<T, string> interrupt, bool requiresClosed = false) where T : class
{
    private int _closing;
    private readonly ConcurrentDictionary<Generation, string> _pending = new();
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
    internal T? Existing => Volatile.Read(ref _current.Resource);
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
        var previous = _pending.ToArray();
        Interlocked.Increment(ref _closing);
        var old = Interlocked.Exchange(ref _current, new Generation());
        _pending[old] = reason;
        Interlocked.Exchange(ref old.Interrupted, 1);
        Interlocked.Exchange(ref old.Closing, 1);
        var errors = new List<Exception>();
        TryClose(old, reason, errors);
        foreach (var pending in previous) TryClose(pending.Key, pending.Value, errors);
        ThrowFailures(errors);
    }
    internal void RetryPending()
    {
        var errors = new List<Exception>();
        foreach (var pending in _pending.ToArray()) TryClose(pending.Key, pending.Value, errors);
        if (errors.Count == 0 && !_pending.IsEmpty)
            errors.Add(new InstrumentException("Gerätefreigabe noch nicht bestätigt; nativer Verbindungsaufbau oder Freigabe läuft."));
        ThrowFailures(errors);
    }
    private void TryClose(Generation generation, string reason, List<Exception> errors)
    {
        if (Volatile.Read(ref generation.Opening) != 0) return;
        try { CompleteClose(generation, reason); }
        catch (Exception ex) { errors.Add(ex); }
    }
    private void CompleteClose(Generation generation, string reason)
    {
        if (Interlocked.CompareExchange(ref generation.Closing, 2, 1) != 1) return;
        try
        {
            if (Volatile.Read(ref generation.Resource) is { } resource) interrupt(resource, reason);
            Volatile.Write(ref generation.Resource, null);
            Volatile.Write(ref generation.Closing, 3);
            _pending.TryRemove(generation, out _);
            Interlocked.Decrement(ref _closing);
        }
        catch { Volatile.Write(ref generation.Closing, 1); throw; }
    }
    internal void DisposeCurrent(Action<T> dispose)
    {
        var errors = new List<Exception>();
        try { RetryPending(); } catch (Exception ex) { errors.Add(ex); }
        var current = Volatile.Read(ref _current);
        if (Volatile.Read(ref current.Resource) is { } resource)
        {
            try { dispose(resource); Volatile.Write(ref current.Resource, null); }
            catch (Exception ex) { errors.Add(ex); }
        }
        ThrowFailures(errors);
    }
    private static void ThrowFailures(List<Exception> errors)
    {
        if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors.Count > 1) throw new InstrumentException("Nicht alle Gerätesitzungen konnten freigegeben werden: " + string.Join("; ", errors.Select(error => error.Message)), new AggregateException(errors));
    }
    private sealed class Scope(Action restore) : IDisposable { public void Dispose() => restore(); }
}

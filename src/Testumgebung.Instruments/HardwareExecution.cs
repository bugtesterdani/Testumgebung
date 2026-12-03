namespace Testumgebung.Instruments;

/// <summary>Emergency device workers execute native operations inline instead of queuing to a possibly exhausted pool.</summary>
public static class HardwareExecution
{
    private static readonly AsyncLocal<bool> Emergency = new();
    public static bool IsEmergency => Emergency.Value;
    public static IDisposable EnterEmergency()
    {
        var previous = Emergency.Value;
        Emergency.Value = true;
        return new Scope(previous);
    }
    private sealed class Scope(bool previous) : IDisposable { public void Dispose() => Emergency.Value = previous; }
    public static Task<T> Run<T>(Func<T> operation, CancellationToken token)
    {
        if (!IsEmergency) return Task.Run(operation, token);
        try { token.ThrowIfCancellationRequested(); return Task.FromResult(operation()); }
        catch (Exception ex) { return Task.FromException<T>(ex); }
    }
    public static Task Run(Action operation, CancellationToken token)
        => Run(() => { operation(); return true; }, token);

    public static Task StartEmergency(Func<Task> operation)
    {
        // WhenAll must also complete on these dedicated threads while the pool is exhausted.
        var completed = new TaskCompletionSource();
        new Thread(() =>
        {
            using var scope = EnterEmergency();
            try { operation().GetAwaiter().GetResult(); completed.TrySetResult(); }
            catch (Exception ex) { completed.TrySetException(ex); }
        }) { IsBackground = true, Name = "Geräte-Notabschaltung" }.Start();
        return completed.Task;
    }
}

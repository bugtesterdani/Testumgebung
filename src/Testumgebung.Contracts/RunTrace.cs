namespace Testumgebung.Contracts;

/// <summary>Non-blocking diagnostic sink. Implementations must not perform I/O in Record.</summary>
public interface IRunTraceSink
{
    void Record(RunTraceEntry entry);
}

/// <summary>Context captured at the source, before asynchronous serialization.</summary>
public sealed record RunTraceEntry(DateTimeOffset Time, string Kind, string? Node, string? Path,
    int Iteration, object Payload);

public static class RunTrace
{
    private sealed record Context(IRunTraceSink Sink, string? Node, string? Path, int Iteration, string? User, Func<DateTimeOffset>? Clock = null, string? Resource = null, string? Device = null);
    private static readonly AsyncLocal<Context?> CurrentContext = new();
    public static IRunTraceSink? Current => CurrentContext.Value?.Sink;
    public static string? User => CurrentContext.Value?.User;
    public static string? Resource => CurrentContext.Value?.Resource;
    public static string? Device => CurrentContext.Value?.Device;

    public static IDisposable? Enter(IRunTraceSink? sink, Func<DateTimeOffset>? clock = null)
        => sink is null ? null : Change(new Context(sink, null, null, 0, null, clock));

    public static IDisposable? EnterDevice(string resource, string device)
        => CurrentContext.Value is { } current ? Change(current with { Resource = resource, Device = device }) : null;

    public static IDisposable? EnterNode(string node, string path, int iteration)
        => CurrentContext.Value is { } current ? Change(current with { Node = node, Path = path, Iteration = iteration }) : null;

    public static IDisposable? EnterUser(IRunTraceSink? sink, string user)
        => sink is null ? null : Change((CurrentContext.Value ?? new Context(sink, null, null, 0, null)) with { User = user });

    public static void Record(IRunTraceSink sink, string kind, object payload)
    {
        var context = CurrentContext.Value;
        try { sink.Record(new(context?.Clock?.Invoke() ?? DateTimeOffset.Now, kind, context?.Node, context?.Path, context?.Iteration ?? 0, payload)); }
        catch (Exception) { /* Diagnostics cannot change the run. */ }
    }

    private static IDisposable Change(Context value)
    {
        var previous = CurrentContext.Value;
        CurrentContext.Value = value;
        return new Restore(previous);
    }

    private sealed class Restore(Context? previous) : IDisposable
    {
        public void Dispose() => CurrentContext.Value = previous;
    }
}

public sealed record VariableTraceValue(string Group, string Name, string Type, object? Old, object? New, string? User)
{
    /// <summary>Stable definition ID of the owning group, independent of its display name or runtime scope instance.</summary>
    public string? GroupId { get; init; }
}

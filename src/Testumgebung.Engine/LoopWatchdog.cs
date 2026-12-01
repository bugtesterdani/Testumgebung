using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Expressions;
using Testumgebung.Domain.Scopes;

namespace Testumgebung.Engine;

/// <summary>AsyncLocal-Kette; parallele Kinder markieren dieselben atomaren Elternframes.</summary>
internal sealed class IterationProgressTracker
{
    private readonly AsyncLocal<Frame?> _current = new();
    internal sealed class Frame(IterationProgressTracker tracker, Frame? parent) : IDisposable
    {
        private int _progress;
        public Frame? Parent { get; } = parent;
        public bool HasProgress => Volatile.Read(ref _progress) != 0;
        public void Mark() => Interlocked.Exchange(ref _progress, 1);
        public void Dispose() => tracker._current.Value = Parent;
    }
    public Frame Enter()
    {
        var frame = new Frame(this, _current.Value);
        _current.Value = frame;
        return frame;
    }
    public void Mark() => Mark(_current.Value);
    public Action Capture()
    {
        var frame = _current.Value;
        return () => Mark(frame);
    }
    private static void Mark(Frame? current)
    { for (var frame = current; frame is not null; frame = frame.Parent) frame.Mark(); }
}

/// <summary>Fortschritt einer Runde, unabhängig davon, ob diese Gruppe überwacht wird.</summary>
internal sealed class IterationProgressSnapshot(Scope scope, Expression? expression, IClock clock)
{
    private readonly string[] _names = expression?.ReferencedNames.ToArray() ?? [];
    private object?[] _before = [];
    private DateTimeOffset _started;
    public void BeginRound()
    {
        _started = clock.Now;
        _before = _names.Select(Value).ToArray();
    }
    private object? Value(string name) => scope.TryLookup(name, out var variable, out _) ? variable.Value : null;
    public bool HasProgress(bool marked)
        => marked || clock.Now - _started >= TimeSpan.FromMilliseconds(10) || VariablesChanged();
    private bool VariablesChanged() => _names.Where((name, index) => !Equals(Value(name), _before[index])).Any();
}

internal enum WatchdogDecision { Continue, Error, Warn, Delay }

/// <summary>Ein Wächter je aktiver Wiederholung; künstliche Warnpausen zählen nicht für die eigene Runde.</summary>
internal sealed class LoopWatchdog(LoopWatchdogOptions options, Expression? expression)
{
    private readonly string[] _names = expression?.ReferencedNames.ToArray() ?? [];
    private int _empty;
    private bool _warned;
    public WatchdogDecision EndRound(bool hadProgress)
    {
        if (hadProgress)
        {
            _empty = 0;
            return WatchdogDecision.Continue;
        }
        _empty = Math.Min(options.Runden, _empty + 1);
        if (_warned) return WatchdogDecision.Delay;
        if (_empty < options.Runden) return WatchdogDecision.Continue;
        if (options.Reaktion == LoopWatchdogReaction.ERROR) return WatchdogDecision.Error;
        _warned = true;
        return WatchdogDecision.Warn;
    }
    public string Message => $"Endlosschleife ohne Fortschritt: {options.Runden} Runden ohne Bewertung, Gerätezugriff, Werkereingabe, Wartezeit oder Änderung von "
        + (_names.Length == 0 ? "Bedingungsvariablen (keine vorhanden)." : string.Join(", ", _names) + ".");

    public static LoopWatchdog? Create(GroupDefinition group, Repetition repetition, LoopWatchdogOptions global, Expression? expression)
    {
        if (repetition.Mode is not (RepeatMode.While or RepeatMode.Until or RepeatMode.Endless) || group.LoopWatchdogRounds == 0) return null;
        if (group.LoopWatchdogRounds is null && !global.Aktiv) return null;
        var selected = global with { Runden = group.LoopWatchdogRounds ?? global.Runden };
        selected.Validate();
        return new(selected, expression);
    }
}

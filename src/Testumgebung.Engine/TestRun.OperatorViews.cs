using System.Text.Json;
using System.Text.Json.Nodes;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;

namespace Testumgebung.Engine;

public enum OperatorViewLifetime { Group, Run, Manual }
public enum OperatorViewTarget { Step, Program, Current }

public sealed record OperatorViewOpened(string Name, string DisplayId, OperatorViewLifetime Lifetime,
    bool LiveData, string Json) : EngineEvent
{
    public bool IsProgramView { get; init; }
}
public sealed record OperatorViewUpdated(string DisplayId, string Json, bool Merge) : EngineEvent;
public sealed record OperatorViewClosed(string DisplayId) : EngineEvent;

public sealed partial class TestRun
{
    private sealed class ViewSession(string name, string id, OperatorViewLifetime lifetime, string? scopeId, string json)
    {
        public string Name { get; } = name;
        public string Id { get; } = id;
        public OperatorViewLifetime Lifetime { get; } = lifetime;
        public string? ScopeId { get; } = scopeId;
        public string Json { get; set; } = json;
        public OperatorViewInbox Inbox { get; } = new();
        public long LastWarning;
    }

    private readonly object _viewGate = new();
    private ViewSession? _programView;
    private ViewSession? _stepView;

    private void OpenProgramView()
    {
        if (Definition.ProgramOperatorView is { Length: > 0 } name)
            OpenView(name, OperatorViewLifetime.Run, Definition.ProgramOperatorViewLiveData, "{}", null, true);
    }

    internal string OpenView(string name, OperatorViewLifetime lifetime, bool liveData, string json, string? scopeId, bool program = false)
    {
        CheckEmergencyAccess();
        var definition = Definition.OperatorViews.SingleOrDefault(view => OperatorViewValidation.SameName(view.Name, name))
            ?? throw new InvalidOperationException($"Werkeransicht '{name}' fehlt.");
        ValidateViewObject(json);
        var session = new ViewSession(definition.Name, Guid.NewGuid().ToString("N"), lifetime, scopeId, json);
        lock (_eventGate)
        {
            CheckEmergencyAccess();
            CloseView(program ? OperatorViewTarget.Program : OperatorViewTarget.Step);
            lock (_viewGate)
            {
                if (program) _programView = session;
                else _stepView = session;
            }
            Emit(new OperatorViewOpened(name, session.Id, lifetime, liveData, json)
                { IsProgramView = program, Time = Clock.Now, RunId = RunId });
        }
        return session.Id;
    }

    private IDisposable? BeginConfiguredStepView(StepDefinition step, string scopeId)
    {
        if (step.BlockType == OperatorViewValidation.OpenBlockType || string.IsNullOrEmpty(step.OperatorView)) return null;
        var id = OpenView(step.OperatorView, OperatorViewLifetime.Group, true, "{}", scopeId);
        return new Callback(() =>
        {
            lock (_eventGate)
                if (ViewFor(OperatorViewTarget.Step)?.Id == id) CloseView(OperatorViewTarget.Step);
        });
    }

    internal void UpdateView(OperatorViewTarget target, string json, bool merge)
    {
        CheckEmergencyAccess();
        ValidateViewObject(json);
        lock (_eventGate)
        {
            CheckEmergencyAccess();
            var session = ViewFor(target) ?? throw new InvalidOperationException("Keine Werkeransicht geöffnet.");
            var next = merge ? MergeViewObjects(session.Json, json) : json;
            ValidateViewObject(next);
            session.Json = next;
            Emit(new OperatorViewUpdated(session.Id, json, merge) { Time = Clock.Now, RunId = RunId });
        }
    }

    private static void ValidateViewObject(string json)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(json) > OperatorViewInbox.MaximumBytes)
            throw new ArgumentException("HTML-Daten überschreiten 256 KiB.", nameof(json));
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("HTML-Daten müssen ein JSON-Objekt sein.", nameof(json));
    }

    public static string MergeViewObjects(string previous, string update)
    {
        var result = JsonNode.Parse(previous)!.AsObject();
        foreach (var pair in JsonNode.Parse(update)!.AsObject()) result[pair.Key] = pair.Value?.DeepClone();
        return result.ToJsonString();
    }

    private ViewSession? ViewFor(OperatorViewTarget target)
    {
        lock (_viewGate) return target switch
        {
            OperatorViewTarget.Program => _programView,
            OperatorViewTarget.Current => _stepView ?? _programView,
            _ => _stepView,
        };
    }

    internal void CloseView(OperatorViewTarget target)
    {
        lock (_eventGate)
        {
            ViewSession? session;
            lock (_viewGate)
            {
                session = target == OperatorViewTarget.Program ? _programView : _stepView;
                if (target == OperatorViewTarget.Program) _programView = null;
                else _stepView = null;
            }
            if (session is null) return;
            session.Inbox.Close();
            Emit(new OperatorViewClosed(session.Id) { Time = Clock.Now, RunId = RunId });
        }
    }

    private void CloseGroupView(string scopeId)
    {
        lock (_eventGate)
        {
            if (ViewFor(OperatorViewTarget.Step) is { Lifetime: OperatorViewLifetime.Group } step && step.ScopeId == scopeId)
                CloseView(OperatorViewTarget.Step);
        }
    }

    internal void CloseAllViews()
    {
        CloseView(OperatorViewTarget.Step);
        CloseView(OperatorViewTarget.Program);
    }

    public OperatorViewPostResult PostViewMessage(string displayId, string type, string json)
    {
        if (!IsExecuting || (Options.EmergencyRegistry is { } registry && registry.Epoch != EmergencyEpoch)) return OperatorViewPostResult.Closed;
        ViewSession? session;
        lock (_viewGate)
            session = _stepView?.Id == displayId ? _stepView : _programView?.Id == displayId ? _programView : null;
        if (session is null || IsEmergencyStopped) return OperatorViewPostResult.Closed;
        var result = session.Inbox.Post(type, json);
        if (result is OperatorViewPostResult.Invalid or OperatorViewPostResult.RateLimited or OperatorViewPostResult.DroppedOldest)
            WarnViewMessage(session, result);
        return result;
    }

    private void WarnViewMessage(ViewSession session, OperatorViewPostResult result)
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref session.LastWarning);
        if (last != 0 && now - last < 1000) return;
        if (Interlocked.CompareExchange(ref session.LastWarning, now, last) == last)
            Emit(new Diagnostic(null, $"Werkeransicht {session.Name}: Nachricht verworfen ({result}).") { Time = Clock.Now, RunId = RunId });
    }

    /// <summary>Raised synchronously after resolving the actual wait session, before polling its inbox.</summary>
    public event Action<string, string>? OperatorViewWaiting;

    internal async Task<OperatorViewMessage?> WaitViewMessageAsync(string stepId, OperatorViewTarget target, IReadOnlySet<string> types,
        TimeSpan timeout, CancellationToken token)
    {
        CheckEmergencyAccess();
        var session = ViewFor(target) ?? throw new InvalidOperationException("Keine Werkeransicht geöffnet.");
        OperatorViewWaiting?.Invoke(stepId, session.Id);
        var message = await session.Inbox.WaitAsync(types, timeout, token).ConfigureAwait(false);
        CheckEmergencyAccess();
        if (message is not null)
        {
            var detail = TruncateMessage(message.Json);
            Emit(new Diagnostic(null, $"Werkeransicht {session.Name}: {message.Type}: {detail}") { Time = Clock.Now, RunId = RunId });
        }
        return message;
    }

    private static string TruncateMessage(string json)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        return bytes.Length <= 4096 ? json : System.Text.Encoding.UTF8.GetString(bytes, 0, 4090) + "…";
    }
}

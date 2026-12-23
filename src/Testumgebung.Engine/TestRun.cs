/**
 * @file
 * @brief Orchestriert Gruppen, Wiederholungen und Exit-Abläufe; Ereignisse trennen Ausführung von Darstellung und Speicherung.
 */

using System.Collections.Concurrent;
using Testumgebung.Contracts;
using Testumgebung.Engine.Blocks;
using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Expressions;
using Testumgebung.Domain.Results;
using Testumgebung.Domain.Scopes;
using Testumgebung.Hardware;

namespace Testumgebung.Engine;

public sealed class TestRunOptions
{
    public IRunTraceSink? Trace { get; init; }
    public IFlightRecorder? FlightRecorder { get; init; }
    public string? TraceFile { get; init; }
    public Func<bool>? TraceIsAvailable { get; init; }
    public LoopWatchdogOptions LoopWatchdog { get; init; } = new();
    public StepLimitOptions StepLimit { get; init; } = new();
    public EmergencyStopOptions EmergencyStop { get; init; } = new();
    public EmergencyRunRegistry? EmergencyRegistry { get; init; }
    public Testumgebung.Workers.ProcessCatalog? ProcessCatalog { get; init; }
    public IClock Clock { get; init; } = SystemClock.Instance;
    public TimeProvider SafetyTimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Gemeinsame Ressourcenvermittlung aller Prüfplätze. Ohne Angabe: eigene Instanz.</summary>
    public IResourceManager? Resources { get; init; }

    public HardwareRegistry? Hardware { get; init; }

    /// <summary>Gemeinsames Zugriffsprotokoll aller Prüfplätze (Nachweis: kein widersprüchlicher Gerätezugriff).</summary>
    public HardwareAccessJournal? AccessJournal { get; init; }
    public Action<ResourceBinding>? OnDeviceAccess { get; init; }

    public IOperatorInterface? Operator { get; init; }
    public DebugController? Debugger { get; init; }
    public string StationName { get; init; } = "Prüfplatz 01";

    /// <summary>Bausteinkatalog (für Run-Patches). Standard: <see cref="Blocks.BlockCatalog.Default"/>.</summary>
    public Blocks.BlockCatalog? Catalog { get; init; }

    /// <summary>Worker für C#-/Python-CodeBlocks (Etappe 4).</summary>
    public Testumgebung.Domain.Code.ICodeRuntime? CodeRuntime { get; init; }

    /// <summary>Python-Umgebung aus dem Auswahlprogramm (höchste Priorität).</summary>
    public string? PythonVenv { get; init; }
    public string? ExpectedPythonFingerprint { get; init; }
    public PairedStationContext? PairedStation { get; init; }

    /// <summary>
    /// Auswahl-/Auftragsablauf (Abschnitt 5): höchstens so viele Prüflinge, danach keine weiteren Wiederholungen –
    /// der Lauf endet regulär über die Finalization. null = unbegrenzt.
    /// </summary>
    public int? DutLimit { get; init; }
    public Func<bool>? CanBeginDut { get; init; }
    public Func<string?>? ReserveDutUsage { get; init; }

    public bool ContinuousLoop { get; init; }
    public bool ReferenceRun { get; init; }
    public IReadOnlyDictionary<string, object?>? SessionPresets { get; init; }

    /// <summary>
    /// Vorbelegung aus der Auswahl (Kennung, Auftrag, Prüfparameter): beim Eintritt in den Prüflingstest werden sichtbare
    /// Variablen gleichen Namens gesetzt; Werkereingaben mit dieser Zielvariable übernehmen den Wert ohne erneute Abfrage.
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Presets { get; init; }

    /// <summary>Neue freigegebene Version: wird nur beim Eintritt in den nächsten Prüflingstest übernommen (V01).</summary>
    public IVersionSource? VersionSource { get; init; }
    public int EventHistoryLimit { get; init; } = int.MaxValue;
    public bool RetainWaveformsInHistory { get; init; } = true;
    public bool DevelopmentRun { get; init; }
    /// <summary>Ohne Drucker werden Etiketten als Vorschau zurückgegeben.</summary>
    public ILabelPrinter? LabelPrinter { get; init; }
}

/// <summary>
/// Liefert beim Eintritt in einen Prüflingstest ggf. eine neuere Version. Die Engine übernimmt sie nur dort –
/// ein laufender Prüfling behält seine gestartete Version. Die Quelle prüft die Verträglichkeit
/// (Init, Finalization, Loop außerhalb des Prüflings und Hauptablauf-Variablen unverändert).
/// </summary>
public interface IVersionSource
{
    Task<TestDefinition?> NextDefinitionAsync(TestDefinition current, CancellationToken cancellationToken);
}

/// <summary>Eintrag des Ausführungsstacks (konkrete Verschachtelung statt globaler Statusvariable).</summary>
public sealed record ExecutionFrame(string NodeId, string Name, string Path, int Iteration, bool IsExit, bool IsGroup, string? ScopeId)
{
    internal string Branch { get; init; } = "";
}

/// <summary>Ergebnis einer gezielten Ausführung im Debugkontext.</summary>
public sealed record TargetedExecutionResult(bool Executed, ResultRating Rating, string? RefusalReason);

/// <summary>
/// Ein Lauf eines Prüfplatzablaufs: Init → Loop (bis Werkerabbruch) → Finalization.
/// Mehrere Läufe (Prüfplätze) sind unabhängig und teilen sich nur die <see cref="IResourceManager"/>.
/// </summary>
public sealed partial class TestRun
{
    internal AsyncLocal<string?> ProcessOwnerOverride { get; } = new();
    internal Testumgebung.Domain.Curves.EnvelopeRecordings Recordings { get; } = new();
    internal Testumgebung.Workers.ProcessSession Processes { get; }
    private static int _runCounter;

    private readonly object _gate = new();
    private readonly object _eventGate = new();
    private readonly ConcurrentDictionary<string, IResourceLease> _scopeReservations = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _debugGate = new(1, 1);
    internal AsyncLocal<string?> ExecutionBranch { get; } = new();
    private readonly List<EngineEvent> _events = [];
    private readonly List<ExecutionFrame> _stack = [];
    private readonly List<EngineState> _transient = [];
    private readonly AbortCoordinator _abort = new();
    private long _sequence;
    private int _started;
    private EngineState _lastPublishedState = EngineState.Idle;
    private bool _completed;
    private readonly RunPatcher _patcher;

    public TestRun(TestDefinition definition, TestRunOptions? options = null, string? runId = null)
    {
        Definition = definition;
        Options = options ?? new TestRunOptions();
        Processes = new(checkAccess: CheckEmergencyAccess, catalog: Options.ProcessCatalog ?? Options.EmergencyRegistry?.Processes);
        Options.LoopWatchdog.Validate();
        Options.StepLimit.Validate();
        Options.EmergencyStop.Validate();
        IsDevelopmentRun = Options.DevelopmentRun;
        Clock = Options.Clock;
        Resources = Options.Resources ?? new ResourceManager(Clock);
        if (!Resources.SupportsParallelBranches && definition.EnabledNodes().OfType<GroupDefinition>().Any(group => group.Parallel))
            throw new ArgumentException("Die Ressourcenvermittlung unterstützt keine parallelen Ausführungszweige.", nameof(options));
        RunId = runId ?? $"Run-{Interlocked.Increment(ref _runCounter):D3}";
        _patcher = new RunPatcher(this, Options.Catalog ?? Blocks.BlockCatalog.Default);
        if (Options.Debugger is { } dbg) dbg.Run = this;
        if (Options.FlightRecorder is not null) EventRaised += RecordFlightEvent;
        Options.EmergencyRegistry?.Register(this);
    }

    /// <summary>Aktive Definition; wechselt nur an der Grenze zwischen zwei Prüflingstests (siehe <see cref="IVersionSource"/>).</summary>
    public TestDefinition Definition { get; private set; }
    public TestRunOptions Options { get; }
    public IClock Clock { get; }
    public IResourceManager Resources { get; }
    public string RunId { get; }

    /// <summary>Lauf enthält Entwicklereingriffe (Variablenänderung, Patch, gezielte Ausführung).</summary>
    public bool IsDevelopmentRun { get; private set; }

    public bool OperatorAborted => EmergencyCause is { } cause ? cause.OperatorInitiated : _abort.OperatorAborted;

    public event Action<EngineEvent>? EventRaised;

    public IReadOnlyList<EngineEvent> Events
    {
        get { lock (_gate) return _events.ToList(); }
    }

    public IReadOnlyList<ExecutionFrame> ExecutionStack
    {
        get { lock (_gate) return _stack.ToList(); }
    }

    public EngineState State
    {
        get { lock (_gate) return ComputeState(); }
    }

    /// <summary>Startet den Hauptablauf und liefert Bewertung plus WERROR-Kennzeichen.</summary>
    public async Task<RunStatus> RunAsync()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) throw new InvalidOperationException("Lauf wurde bereits gestartet.");
        var execution = StartIsolatedExecution(RunCoreAsync);
        _ = execution.ContinueWith(ObserveDetachedCompletion,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        await Task.WhenAny(execution, _emergencyCompletion.Task).ConfigureAwait(false);
        if (IsEmergencyStopped) return await _emergencyCompletion.Task.ConfigureAwait(false);
        return await ObserveFlightExecutionAsync(execution).ConfigureAwait(false);
    }

    private async Task<RunStatus> RunCoreAsync()
    {
        using var trace = Options.Trace is { } sink ? RunTrace.Enter(sink, () => Clock.Now) : null;
        var diagnostics = Definition.Validate();
        if (diagnostics.Count > 0)
            throw new InvalidOperationException("Ablauf ungültig: " + string.Join(" ", diagnostics));

        var total = new ResultAccumulator();
        PublishState();
        try
        {
            OpenProgramView();
            await ExecuteNodeAsync(Definition.Root, null, _abort.Regular, total, "", 1, forceEnter: false).ConfigureAwait(false);
        }
        finally
        {
            CloseAllViews();
            Processes.Dispose();
        }
        lock (_gate) _completed = true;
        PublishState();
        return new RunStatus(total.Rating, _abort.OperatorAborted);
    }

    /// <summary>Anzahl angewendeter Run-Patches.</summary>
    public int PatchCount => _patcher.PatchCount;

    /// <summary>Run-Patch prüfen, ohne ihn anzuwenden („Patch prüfen“).</summary>
    public PatchResult ValidatePatch(IReadOnlyList<PatchChange> changes) => _patcher.Validate(changes);

    /// <summary>Run-Patch im pausierten Lauf anwenden („Änderungen übernehmen“). Gilt nur für diesen Lauf.</summary>
    public PatchResult ApplyPatch(IReadOnlyList<PatchChange> changes, string user) => _patcher.Apply(changes, user);

    /// <summary>Werkerabbruch (nummeriertes Ereignis). Wirkung siehe <see cref="AbortCoordinator"/>.</summary>
    public void RequestAbort()
    {
        BeginAbortPublication();
        try
        {
            ReportOperatorAbort();
            var (number, effect, _) = _abort.RequestAbort();
            Emit(new OperatorAbortRequested(number, effect) { Time = Clock.Now, RunId = RunId });
        }
        finally { EndAbortPublication(); }
    }

    // ------------------------------------------------------------------ gezielte Ausführung (Abschnitt 6.3)

    /// <summary>
    /// Einzelnen Schritt gezielt ausführen – unabhängig von Bedingungen der umgebenden Gruppen.
    /// Fehlende Kontextwerte können über <paramref name="context"/> vorgegeben werden.
    /// </summary>
    public async Task<TargetedExecutionResult> ExecuteStepTargetedAsync(string stepId, IReadOnlyDictionary<string, object>? context = null, string user = "")
        => await EmergencyTargetedAsync(() => ExecuteStepTargetedCoreAsync(stepId, context, user)).ConfigureAwait(false);

    private async Task<TargetedExecutionResult> ExecuteStepTargetedCoreAsync(string stepId, IReadOnlyDictionary<string, object>? context, string user)
    {
        using var trace = Options.Trace is { } sink ? RunTrace.Enter(sink, () => Clock.Now) : null;
        CheckEmergencyAccess();
        if (Definition.Find(stepId) is not StepDefinition step) throw new KeyNotFoundException($"Schritt '{stepId}' nicht gefunden.");
        using var traceNode = Options.Trace is null ? null : RunTrace.EnterNode(stepId, PathOf(stepId), 1);
        if (Definition.IsDisabled(stepId)) return new(false, ResultRating.NResult, "Element oder übergeordnete Gruppe ist deaktiviert.");
        var scope = BuildDebugContext(stepId, context);
        MarkDevelopmentRun();
        Emit(new DevelopmentEvent(user, "Schritt gezielt ausgeführt", step.Name) { Time = Clock.Now, RunId = RunId });
        using var phase = new ExecutionPhase("gezielt", isExit: false);
        using var processScope = BeginTargetedProcessScope();
        var rating = await ExecuteStepAsync(step, scope, phase, PathOf(stepId), 1).ConfigureAwait(false);
        return new TargetedExecutionResult(rating is not null, rating ?? ResultRating.NResult, null);
    }

    /// <summary>Gruppe gezielt ausführen – nur wenn ihre Ausführungsbedingung erfüllt ist; sonst verweigert mit Ursache.</summary>
    public async Task<TargetedExecutionResult> ExecuteGroupTargetedAsync(string groupId, IReadOnlyDictionary<string, object>? context = null, string user = "")
        => await EmergencyTargetedAsync(() => ExecuteGroupTargetedCoreAsync(groupId, context, user)).ConfigureAwait(false);

    private async Task<TargetedExecutionResult> ExecuteGroupTargetedCoreAsync(string groupId, IReadOnlyDictionary<string, object>? context, string user)
    {
        using var trace = Options.Trace is { } sink ? RunTrace.Enter(sink, () => Clock.Now) : null;
        CheckEmergencyAccess();
        if (Definition.Find(groupId) is not GroupDefinition group) throw new KeyNotFoundException($"Gruppe '{groupId}' nicht gefunden.");
        using var traceNode = Options.Trace is null ? null : RunTrace.EnterNode(groupId, PathOf(groupId), 1);
        if (Definition.IsDisabled(groupId)) return new(false, ResultRating.NResult, "Element oder übergeordnete Gruppe ist deaktiviert.");
        var parentScope = BuildDebugContext(groupId, context);
        if (group.ParsedEntryCondition is { } condition)
        {
            var probe = Scope.CreateFor(group, parentScope, Options.StationName);
            string? refusal = null;
            try
            {
                if (!condition.EvaluateBool(probe)) refusal = $"Bedingung nicht erfüllt: {condition.Source}";
            }
            catch (Exception ex) when (ex is ExpressionException or VariableNotFoundException or TypeMismatchException)
            {
                refusal = $"Bedingung nicht auswertbar: {ex.Message}";
            }
            if (refusal is not null)
            {
                Emit(new Diagnostic(groupId, $"Gezielte Ausführung verweigert – {refusal}") { Time = Clock.Now, RunId = RunId });
                return new TargetedExecutionResult(false, ResultRating.NResult, refusal);
            }
        }
        MarkDevelopmentRun();
        Emit(new DevelopmentEvent(user, "Gruppe gezielt ausgeführt", group.Name) { Time = Clock.Now, RunId = RunId });
        using var phase = new ExecutionPhase("gezielt", isExit: false);
        var parentPath = string.Join(" > ", Definition.AncestorsOf(groupId).Skip(1).Select(group2 => group2.Name));
        using var processScope = BeginTargetedProcessScope();
        var result = await ExecuteGroupAsync(group, parentScope, phase, parentPath, 1, forceEnter: false, isExit: false).ConfigureAwait(false);
        return new TargetedExecutionResult(result is not null, result?.Rating ?? ResultRating.NResult, null);
    }

    private IDisposable BeginTargetedProcessScope()
    {
        var owner = RunId + "/debug/" + Guid.NewGuid().ToString("N");
        ProcessOwnerOverride.Value = owner;
        return new TargetedProcessScope(this, owner);
    }
    private sealed class TargetedProcessScope(TestRun run, string owner) : IDisposable
    {
        public void Dispose() { run.Recordings.CloseOwner(owner); run.Processes.CloseOwner(owner); run.ProcessOwnerOverride.Value = null; }
    }

    private Scope BuildDebugContext(string nodeId, IReadOnlyDictionary<string, object>? context)
    {
        Scope? scope = null;
        if (Definition.OwningGroupBlock(nodeId) is { } block) scope = PortScope(block, new Dictionary<string, object?>());
        foreach (var ancestor in Definition.AncestorsOf(nodeId))
        {
            scope = Scope.CreateFor(ancestor, scope, Options.StationName);
            if (ancestor.Resources.Count > 0 && !scope.TryGetLocal(ResourcesAcquiredVariable, out _))
                scope.Define(ResourcesAcquiredVariable, VarType.Bool, false);
        }
        if (context is not null)
            foreach (var (name, value) in context) scope!.Set(name, value);
        return scope!;
    }

    /// <summary>Schnittstellen-Scope eines grafischen Bausteins: Ports als Variablen, Grenze für die Namenssuche.</summary>
    private static Scope PortScope(GroupBlockDefinition block, IReadOnlyDictionary<string, object?> inputs)
    {
        var scope = new Scope($"Baustein {block.Name}", null, isInterfaceBoundary: true, groupId: block.Id);
        foreach (var port in block.Ports)
            scope.Define(port.Name, port.Type, inputs.TryGetValue(port.Name, out var value) ? value : null);
        return scope;
    }

    /// <summary>
    /// Führt den Körper eines grafischen Bausteins in der Phase des aufrufenden Schritts aus
    /// (Werkerabbruch, Exit-Gruppen und Haltepunkte gelten wie im Hauptablauf).
    /// Ein eigenes Zeitlimit des Aufrufers begrenzt den Körper, ohne die äußere Phase abzubrechen.
    /// Die reguläre Exit-Abfolge verwendet weiterhin separat verwaltete Exit-Phasen.
    /// </summary>
    internal async Task<(ResultRating Rating, IReadOnlyDictionary<string, object?> Outputs)> ExecuteGroupBlockAsync(
        GroupBlockDefinition block, IReadOnlyDictionary<string, object?> inputs, ExecutionPhase phase, string callerPath, int iteration, StepDeadline? deadline)
    {
        using var callingStep = EnterCallingStep(deadline);
        using var nestedPhase = deadline is null ? null : new ExecutionPhase(phase.Name, phase.IsExit, phase.ExitNodeId, deadline);
        var scope = PortScope(block, inputs);
        var accumulator = new ResultAccumulator();
        await ExecuteNodeAsync(block.Body, scope, nestedPhase ?? phase, accumulator, callerPath, iteration, forceEnter: false).ConfigureAwait(false);
        var outputs = block.Ports.Where(port => port.IsOutput).ToDictionary(port => port.Name, port => (object?)scope.Get(port.Name), StringComparer.Ordinal);
        return (accumulator.Rating, outputs);
    }

    private string PathOf(string nodeId)
    {
        var parents = Definition.AncestorsOf(nodeId).Skip(1).Select(group => group.Name);
        return string.Join(" > ", parents.Append(Definition.Find(nodeId)!.Name));
    }

    // ------------------------------------------------------------------ Ausführung

    /// <summary>Name der eingebauten Variable mit dem Erwerbsstatus der Gruppenressourcen.</summary>
    public const string ResourcesAcquiredVariable = "RessourcenErhalten";

    /// <summary>„ – belegt von Prüfplatz 02“ für die Meldung (aktueller Stand der Vermittlung).</summary>
    private string Holders(IEnumerable<string> names)
    {
        var keys = LockKeys(names);
        var owners = Resources.Snapshot().Where(ownership => keys.Contains(ownership.Resource) && ownership.OwnerRunId is not null && ownership.OwnerRunId != RunId)
            .Select(ownership => ownership.OwnerName ?? ownership.OwnerRunId!).Distinct().ToList();
        return owners.Count == 0 ? "" : " – belegt von " + string.Join(", ", owners);
    }

    /// <summary>Prüft den tatsächlichen Besitz einer Vorfahrengruppe, unabhängig von Geschwisterzweigen.</summary>
    internal bool HasScopeReservation(string scopeId, string key)
        => _scopeReservations.TryGetValue(scopeId, out var lease) && lease.Request.Resources.Contains(key);

    /// <summary>Abstrakte Namen → Sperrschlüssel der Prüfplatzkonfiguration (gleiches Gerät = gleiche Sperre).</summary>
    internal IReadOnlyList<string> LockKeys(IEnumerable<string> names)
        => names.Select(name => Options.Hardware?.LockKeyOf(name) ?? name).Distinct(StringComparer.Ordinal).ToList();

    private sealed record NodeResult(ResultRating Rating, ScopeSnapshot? Snapshot);

    private sealed class DutFlow
    {
        public volatile bool ExitRequested;
    }

    private readonly AsyncLocal<DutFlow?> _dutFlow = new();
    private readonly IterationProgressTracker _iterationProgress = new();
    internal void ReportProgress() => _iterationProgress.Mark();
    internal Action CaptureProgressReporter() => _iterationProgress.Capture();
    private readonly AsyncLocal<string?> _resultScope = new();

    private bool DutExitPending(ExecutionPhase phase) => !phase.IsExit && _dutFlow.Value?.ExitRequested == true;

    private bool CanContinue(ExecutionPhase phase) => !IsEmergencyStopped && phase.CallerDeadline?.CheckLimit() != true && !phase.IsCancelled && !DutExitPending(phase);

    private bool ShouldFinishIteration(Repetition repetition, ExecutionPhase phase, Expression? condition,
        Scope scope, GroupDefinition group, ResultAccumulator accumulator)
        => repetition.Mode == RepeatMode.Until && CanContinue(phase)
            && (!TryEvaluate(condition!, scope, group, accumulator, out var done) || done);

    /// <summary>
    /// Führt ein Element aus und überträgt seine Bewertung an die Eltern – bei Haltepunkt erst nach dem Fortsetzen.
    /// </summary>
    private async Task ExecuteNodeAsync(
        NodeDefinition node, Scope? parentScope, ExecutionPhase phase, ResultAccumulator parent,
        string parentPath, int parentIteration, bool forceEnter, bool isExit = false)
    {
        if (IsEmergencyStopped || DutExitPending(phase)) return;
        using var traceNode = RunTrace.EnterNode(node.Id, Combine(parentPath, node.Name), parentIteration);
        if (node.Disabled)
        {
            Emit(new NodeSkipped("Deaktiviert") { Time = Clock.Now, RunId = RunId, NodeId = node.Id, Path = Combine(parentPath, node.Name), Iteration = parentIteration });
            return;
        }
        var pending = new PendingResult();
        var executions = 0;
        while (true)
        {
            NodeResult? result = node switch
            {
                StepDefinition step => await ExecuteStepAsync(step, parentScope!, phase, Combine(parentPath, step.Name), parentIteration).ConfigureAwait(false) is { } rating
                    ? new NodeResult(rating, null)
                    : null,
                GroupDefinition group => await ExecuteGroupAsync(group, parentScope, phase, parentPath, parentIteration, forceEnter, isExit).ConfigureAwait(false),
                _ => throw new NotSupportedException(node.GetType().Name),
            };
            if (result is null) return; // nicht ausgeführt / nicht betreten
            executions++;
            pending.Replace(result.Rating);

            // Haltepunkt: nach Ausführung (Ausgänge wirksam), vor Bewertungsrückgabe.
            if (await PauseAfterNodeAsync(node, parentScope, phase, parentPath, parentIteration, pending, parent, executions, result).ConfigureAwait(false))
            {
                MarkDevelopmentRun();
                continue;
            }
            break;
        }
        pending.CommitTo(parent);
    }

    private async Task<bool> PauseAfterNodeAsync(NodeDefinition node, Scope? parentScope, ExecutionPhase phase, string parentPath,
        int iteration, PendingResult pending, ResultAccumulator parent, int executions, NodeResult result)
    {
        if (Options.Debugger is not { } dbg || parentScope is null || phase.IsCancelled || DutExitPending(phase)) return false;
        var info = new PauseInfo(node.Id, node.Name, Combine(parentPath, node.Name), iteration, node is GroupDefinition,
            pending.Rating, parent.Rating, executions, result.Snapshot);
        // Decide once at arrival. False conditions must not wait behind a paused sibling.
        if (!dbg.ShouldPause(info, parentScope)) return false;
        await _debugGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (phase.IsCancelled || !dbg.ShouldPause(node.Id, info.Path)) return false;
            dbg.ClearStep();
            var waiting = dbg.BeginPause(info, parentScope);
            Emit(new Paused(info) { Time = Clock.Now, RunId = RunId });
            DebugCommand command;
            using (EnterTransientState(EngineState.PausedBeforeResultReturn))
                command = await dbg.WaitAsync(waiting, info, phase.Token).ConfigureAwait(false);
            Emit(new Resumed(command) { Time = Clock.Now, RunId = RunId });
            return command == DebugCommand.Rerun && !phase.IsCancelled;
        }
        finally { _debugGate.Release(); }
    }

    private async Task ExecuteParallelChildrenAsync(GroupDefinition group, Scope scope, ExecutionPhase phase,
        ResultAccumulator accumulator, string path, int iteration)
    {
        var parentBranch = ExecutionBranch.Value ?? "";
        var started = Clock.Now;
        var tasks = group.Children.ToArray().Select(child => Task.Run(async () =>
        {
            using var clockBranch = (Clock as IParallelClock)?.BeginBranch(started);
            ExecutionBranch.Value = parentBranch + "/" + Guid.NewGuid().ToString("N");
            try { await ExecuteNodeAsync(child, scope, phase, accumulator, path, iteration, forceEnter: false).ConfigureAwait(false); }
            finally { ExecutionBranch.Value = parentBranch; }
        })).ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task<ResultRating?> ExecuteStepAsync(StepDefinition step, Scope scope, ExecutionPhase phase, string path, int iteration)
    {
        if (!CanContinue(phase)) return null;

        if (!phase.IsExit) RecordRegularStepStart();
        Emit(new StepStarted { Time = Clock.Now, RunId = RunId, NodeId = step.Id, Path = path, Iteration = iteration });
        PushFrame(new ExecutionFrame(step.Id, step.Name, path, iteration, phase.IsExit, false, null));
        StepOutcome outcome;
        var cancelled = false;
        StepDeadline? deadline = null;
        try
        {
            using (EnterTransientState(EngineState.Executing))
            {
                deadline = BeginStepDeadline(step, path, phase);
                using var configuredView = BeginConfiguredStepView(step, scope.Id);
                await using var context = new StepContext(this, step, path, scope, phase, iteration, deadline);
                outcome = await step.Action.ExecuteAsync(context).ConfigureAwait(false)
                          ?? StepOutcome.Error("Baustein lieferte kein Ergebnis.");
            }
        }
        catch (OperationCanceledException) when (phase.IsCancelled)
        {
            outcome = CancelledStepOutcome(phase);
            cancelled = true;
        }
        catch (Exception ex)
        {
            outcome = StepOutcome.Error(ex.Message);
        }
        finally
        {
            await EndStepDeadlineAsync(deadline).ConfigureAwait(false);
            PopFrame(step.Id);
        }

        if (deadline?.Expired == true) { outcome = StepOutcome.Error(deadline.Message) with { ExitDut = true }; cancelled = false; }
        outcome = ValidateRating(outcome);
        if (outcome.Rating != ResultRating.NResult && !outcome.IsPropagatedGroupResult) ReportProgress();
        Emit(new StepCompleted(outcome.Rating, outcome.Value, outcome.Unit, outcome.LowLimit, outcome.HighLimit, outcome.Message, cancelled)
        {
            Time = Clock.Now,
            RunId = RunId,
            NodeId = step.Id,
            Path = path,
            Iteration = iteration,
            GroupScopeId = scope.Id,
        });
        if (!phase.IsExit && _dutFlow.Value is { } flow &&
            (outcome.ExitDut || (Options.Catalog ?? BlockCatalog.Default).RequestsErrorExit(step, outcome.Rating)))
            flow.ExitRequested = true;
        return outcome.Rating;
    }

    /// <summary>Ungültige Grenzwerte dürfen weder bewertet noch als numerische Grenzen aufgezeichnet werden.</summary>
    private static StepOutcome ValidateRating(StepOutcome outcome)
    {
        var low = FiniteLimit(outcome.LowLimit);
        var high = FiniteLimit(outcome.HighLimit);
        var invalidValue = outcome.Rating is ResultRating.Pass or ResultRating.Fail && IsNonFinite(outcome.Value);
        if (low == outcome.LowLimit && high == outcome.HighLimit && !invalidValue) return outcome;
        return outcome with
        {
            Rating = ResultRating.Error,
            Value = invalidValue ? null : outcome.Value,
            LowLimit = low,
            HighLimit = high,
            Message = $"Nicht endlicher Wert oder Grenzwert (Wert: {outcome.Value}, Untergrenze: {outcome.LowLimit}, Obergrenze: {outcome.HighLimit}). {outcome.Message}".TrimEnd(),
        };
    }

    private static double? FiniteLimit(double? value) => value is { } number && !double.IsFinite(number) ? null : value;

    private static bool IsNonFinite(object? value) => value switch
    {
        double d => !double.IsFinite(d),
        float f => !float.IsFinite(f),
        _ => false,
    };

    private static StepOutcome CancelledStepOutcome(ExecutionPhase phase)
        => StepOutcome.Unrated(message: phase.IsLimitCancellation ? "Durch Zeitlimit des aufrufenden Schritts abgebrochen" : "Durch Werkerabbruch abgebrochen");

    /// <summary>Versionswechsel ausschließlich vor Beginn eines Prüflingstests.</summary>
    private int _dutsCompleted;
    private int _activeDut;

    /// <summary>Abgeschlossene Prüflingstests dieses Laufs.</summary>
    public int DutsCompleted => Volatile.Read(ref _dutsCompleted);

    /// <summary>Vorbelegung: sichtbare Variablen gleichen Namens setzen (Text wird in den Variablentyp umgewandelt).</summary>
    private void ApplyPresets(GroupDefinition group, Scope scope, IReadOnlyDictionary<string, object?> presets)
    {
        foreach (var (name, value) in presets)
        {
            if (value is null || !scope.TryLookup(name, out var variable, out _)) continue;
            try
            {
                variable.Set(value is string text && variable.Type != VarType.String ? TypedValue.Parse(text, variable.Type) : value);
                Emit(new Diagnostic(group.Id, $"Aus der Auswahl übernommen: {name} = {TypedValue.Format(variable.Value)}") { Time = Clock.Now, RunId = RunId });
            }
            catch (Exception ex) when (ex is TypeMismatchException or FormatException or InvalidOperationException)
            {
                Emit(new Diagnostic(group.Id, $"Vorbelegung {name} = {value} nicht übernommen: {ex.Message}") { Time = Clock.Now, RunId = RunId });
            }
        }
    }

    private async Task<GroupDefinition> ActivateVersionAtDutStartAsync(GroupDefinition group, CancellationToken ct)
    {
        if (Options.VersionSource is { } source
            && await source.NextDefinitionAsync(Definition, ct).ConfigureAwait(false) is { } next && !ReferenceEquals(next, Definition)
            && next.Find(group.Id) is GroupDefinition { IsDutRun: true })
        {
            var from = Definition.Version;
            Definition = next;
            Emit(new VersionActivated(from, next.Version) { Time = Clock.Now, RunId = RunId });
        }
        // Der Loop stammt ggf. noch aus der Vorversion: immer den Prüfling der aktiven Definition ausführen.
        return ReferenceEquals(Definition.Find(group.Id), group) ? group : Definition.Find(group.Id) as GroupDefinition ?? group;
    }

    private bool CanEnterGroup(GroupDefinition group, ExecutionPhase phase, string parentPath, int parentIteration, bool forceEnter, bool isExit)
    {
        if ((phase.IsCancelled || DutExitPending(phase)) && !forceEnter) return false;
        return !group.IsDutRun || isExit || CanEnterDut(group, parentPath, parentIteration);
    }

    private bool CanEnterDut(GroupDefinition group, string parentPath, int parentIteration)
    {
        if (Options.CanBeginDut?.Invoke() == false) return false;
        if (Options.DutLimit is { } limit && Volatile.Read(ref _dutsCompleted) >= limit)
        {
            Emit(new GroupNotEntered($"Prüflingsanzahl {limit} erreicht") { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = Combine(parentPath, group.Name), Iteration = parentIteration });
            return false;
        }
        return true;
    }

    private string? OrderOf(Scope scope)
        => Options.SessionPresets?.GetValueOrDefault("Auftrag") as string
            ?? (scope.TryLookup("Auftrag", out var order, out _) ? order.Value as string : null);

    private void ApplyDutPresets(GroupDefinition group, Scope scope, bool isExit)
    {
        if (group.IsDutRun && !isExit && Options.Presets is { Count: > 0 } presets) ApplyPresets(group, scope, presets);

    }

    private async Task<NodeResult?> ExecuteGroupAsync(
        GroupDefinition group, Scope? parentScope, ExecutionPhase phase, string parentPath, int parentIteration, bool forceEnter, bool isExit)
    {
        if (!CanEnterGroup(group, phase, parentPath, parentIteration, forceEnter, isExit)) return null;
        if (!group.IsDutRun) return await ExecuteGroupCoreAsync(group, parentScope, phase, parentPath, parentIteration, forceEnter, isExit).ConfigureAwait(false);
        if (Interlocked.CompareExchange(ref _activeDut, 1, 0) != 0)
        {
            Emit(new Diagnostic(group.Id, "Ein Prüflingsdurchlauf ist bereits aktiv. Parallele Schritte innerhalb eines Prüflings oder getrennte Prüfplätze verwenden.") { Time = Clock.Now, RunId = RunId });
            return new NodeResult(ResultRating.Error, null);
        }
        try
        {
            if (!isExit)
            {
                group = await ActivateVersionAtDutStartAsync(group, phase.Token).ConfigureAwait(false);
                if (phase.IsCancelled || IsEmergencyStopped) return null;
            }
            return await ExecuteGroupCoreAsync(group, parentScope, phase, parentPath, parentIteration, forceEnter, isExit).ConfigureAwait(false);
        }
        finally { Volatile.Write(ref _activeDut, 0); }
    }

    private string? DutUsageRefusal(GroupDefinition group, bool isExit)
        => group.IsDutRun && !isExit ? Options.ReserveDutUsage?.Invoke() : null;

    private async Task<NodeResult?> ExecuteGroupCoreAsync(
        GroupDefinition group, Scope? parentScope, ExecutionPhase phase, string parentPath, int parentIteration, bool forceEnter, bool isExit)
    {
        if (!CanEnterGroup(group, phase, parentPath, parentIteration, forceEnter, isExit)) return null;
        var path = group == Definition.Root ? group.Name : Combine(parentPath, group.Name);
        var childPath = group == Definition.Root ? "" : path;

        var scope = InitializeScope();
        if (scope is null) return new NodeResult(ResultRating.Error, null);

        Scope? InitializeScope()
        {
            // 1. Scope initialisieren
            try
            {
                var initialized = Scope.CreateFor(group, parentScope, Options.StationName);
                if (group == Definition.Root && Options.SessionPresets is { Count: > 0 } sessionPresets)
                    ApplyPresets(group, initialized, sessionPresets);
                if (group.Resources.Count > 0 && !initialized.TryGetLocal(ResourcesAcquiredVariable, out _))
                    initialized.Define(ResourcesAcquiredVariable, VarType.Bool, false);
                return initialized;
            }
            catch (Exception ex) when (ex is TypeMismatchException or InvalidOperationException or ArgumentException)
            {
                Emit(new Diagnostic(group.Id, $"Variableninitialisierung fehlgeschlagen: {ex.Message}") { Time = Clock.Now, RunId = RunId });
                return null;
            }

        }

        var (entered, entryResult) = EvaluateEntry();
        if (!entered) return entryResult;

        (bool Entered, NodeResult? Result) ReserveUsageForEntry()
        {
            if (DutUsageRefusal(group, isExit) is not { } refusal) return (true, null);
            scope.Discard();
            Emit(new Diagnostic(group.Id, refusal) { Time = Clock.Now, RunId = RunId });
            return (false, new NodeResult(ResultRating.Error, null));
        }

        (bool Entered, NodeResult? Result) EvaluateEntry()
        {
            // 2. Eintrittsbedingung (in der Abbruchfolge für Exit-Gruppen ignoriert)
            if (!forceEnter && group.ParsedEntryCondition is { } condition)
            {
                bool enter;
                try
                {
                    enter = EvaluateTracedCondition(condition, scope, "Eintritt");
                }
                catch (Exception ex) when (ex is ExpressionException or VariableNotFoundException or TypeMismatchException)
                {
                    scope.Discard();
                    Emit(new Diagnostic(group.Id, $"Bedingung '{condition.Source}': {ex.Message}") { Time = Clock.Now, RunId = RunId });
                    Emit(new GroupNotEntered($"Bedingungsfehler: {ex.Message}") { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = parentIteration });
                    return (false, new NodeResult(ResultRating.Error, null));
                }
                if (!enter)
                {
                    scope.Discard();
                    Emit(new GroupNotEntered($"Bedingung nicht erfüllt: {condition.Source}") { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = parentIteration });
                    return (false, null);
                }
            }

            return ReserveUsageForEntry();
        }

        ApplyDutPresets(group, scope, isExit);

        PushFrame(new ExecutionFrame(group.Id, group.Name, path, parentIteration, isExit, true, scope.Id));
        Emit(new GroupEntered(scope.Id, isExit) { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = parentIteration, ParentScopeId = _resultScope.Value });

        // Engine und lesbare Systemvariable verwenden denselben Live-Akkumulator.
        var accumulator = scope.GroupResult;
        var dutRunId = group.IsDutRun ? $"PT-{Guid.NewGuid():N}"[..15] : null;
        var dutStarted = Clock.Now;
        var abortsAtEntry = _abort.AbortCount;
        if (dutRunId is not null)
        {
            _emergencyDutIds[dutRunId] = () => scope.TryLookup(group.DutIdVariable, out var variable, out _) ? variable.Value as string ?? "" : "";
            Emit(new DutRunStarted(dutRunId) { ScopeId = scope.Id, Order = OrderOf(scope), Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = parentIteration });
            PublishTraceDiagnostic(group.Id, path, parentIteration);
        }

        IResourceLease? lease = null;
        var iterations = 0;

        async Task<bool> AcquireGroupResourcesAsync()
        {
            // 3. Ressourcen atomar erwerben
            var regularAllowed = true;
            if (group.Resources.Count > 0)
            {
                Emit(new ResourceWaitStarted(group.Resources.ToList()) { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = parentIteration });
                try
                {
                    using (EnterTransientState(EngineState.WaitingResource))
                        lease = await Resources.AcquireAsync(new ResourceRequest(RunId, scope.Id, LockKeys(group.Resources), Options.StationName, group.Name) { Branch = ExecutionBranch.Value ?? "" },
                            group.ResourceTimeout, phase.Token).ConfigureAwait(false);
                    _scopeReservations[scope.Id] = lease;
                    scope.Set(ResourcesAcquiredVariable, true);
                    Emit(new ResourceAcquired(group.Resources.ToList()) { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = parentIteration });
                }
                catch (Exception ex) when (ex is ResourceTimeoutException or ResourceDeadlockException)
                {
                    regularAllowed = false;
                    accumulator.Merge(ResultRating.Error);
                    var reason = ex is ResourceTimeoutException
                        ? $"Zeitlimit {group.ResourceTimeout?.TotalSeconds:0.###} s beim Warten auf {string.Join(", ", group.Resources)} überschritten{Holders(group.Resources)}."
                        : ex.Message;
                    Emit(new ResourceNotAcquired(group.Resources.ToList(), reason) { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = parentIteration });
                }
                catch (OperationCanceledException) when (phase.IsCancelled)
                {
                    regularAllowed = false;
                    Emit(new ResourceNotAcquired(group.Resources.ToList(), phase.IsLimitCancellation ? "Zeitlimit des aufrufenden Schritts während des Wartens" : "Werkerabbruch während des Wartens") { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = parentIteration });
                }
            }

            return regularAllowed;
        }

        var previousDutFlow = _dutFlow.Value;
        var previousResultScope = _resultScope.Value;
        _resultScope.Value = scope.Id;
        if (dutRunId is not null) _dutFlow.Value = new DutFlow();
        try
        {
            var regularAllowed = await AcquireGroupResourcesAsync();
            // 4. Reguläre Wiederholungen
            if (regularAllowed)
                iterations = await RunIterationsAsync(group, scope, phase, accumulator, path, childPath).ConfigureAwait(false);

            await ExecuteExitGroupAsync().ConfigureAwait(false);
        }
        finally
        {
            _dutFlow.Value = previousDutFlow;
            _resultScope.Value = previousResultScope;
            FinishRecordings(group, scope.Id, path, parentIteration, accumulator);
            if (group.IsDutRun) Processes.CloseOwner(scope.Id);
            // 6. Sperren freigeben (nach Exit), Prüflingstest abschließen, Scope verwerfen
            if (lease is not null)
            {
                Emit(new ResourceReleased(group.Resources.ToList()) { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = parentIteration });
                _scopeReservations.TryRemove(scope.Id, out _);
                lease.Dispose();
            }
        }

        if (dutRunId is not null)
        {
            CompleteDutRun();
        }

        async Task ExecuteExitGroupAsync()
        {
            // 5. Exit-Gruppe: nach allen Wiederholungen bzw. in der Abbruchfolge (dann ohne Eintrittsbedingung)
            if (group.ExitGroup is { } exitGroup)
            {
                if (IsEmergencyStopped)
                {
                    EmitEmergency(new NodeSkipped("Notabschaltung") { Time = Clock.Now, RunId = RunId, NodeId = exitGroup.Id, Path = Combine(childPath, exitGroup.Name) });
                    return;
                }
                var abortSequence = phase.IsCancelled;
                var exitPhase = _abort.PushExit(exitGroup.Id, exitGroup.Name);
                try
                {
                    await ExecuteNodeAsync(exitGroup, scope, exitPhase, accumulator, childPath, Math.Max(iterations, 1), forceEnter: abortSequence, isExit: true).ConfigureAwait(false);
                    if (exitPhase.IsCancelled)
                        Emit(new ExitGroupAborted { Time = Clock.Now, RunId = RunId, NodeId = exitGroup.Id, Path = Combine(childPath, exitGroup.Name), Iteration = iterations });
                }
                finally
                {
                    _abort.Pop(exitPhase); // kein Dispose: asynchrone Cancel-Callbacks könnten noch laufen
                }
            }
        }

        void CompleteDutRun()
        {
            if (IsEmergencyStopped) return;
            var dutId = scope.TryLookup(group.DutIdVariable, out var idVar, out _) ? idVar.Value as string : null;
            if (string.IsNullOrWhiteSpace(dutId))
            {
                accumulator.Merge(ResultRating.Error);
                Emit(new Diagnostic(group.Id, $"Prüflingskennung '{group.DutIdVariable}' fehlt – Kennung ist verpflichtend.") { Time = Clock.Now, RunId = RunId });
            }
            Interlocked.Increment(ref _dutsCompleted);
            var werror = _abort.AbortCount > abortsAtEntry;
            Emit(new DutRunCompleted(dutRunId!, dutId ?? "", new RunStatus(accumulator.Rating, werror), dutStarted, Definition.Version)
            {
                Time = Clock.Now,
                RunId = RunId,
                NodeId = group.Id,
                Path = path,
                Iteration = parentIteration,
                Order = OrderOf(scope),
            });
        }

        CloseGroupView(scope.Id);
        Emit(new OperatorContentCleared(scope.Id) { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = parentIteration });
        var snapshot = scope.Snapshot();
        scope.Discard();
        PopFrame(group.Id);
        Emit(new GroupCompleted(accumulator.Rating, iterations, isExit) { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = parentIteration, ScopeId = scope.Id });
        return new NodeResult(accumulator.Rating, snapshot);
    }

    private Repetition MainLoopRepetition(Repetition configured)
    {
        if (Options.ReferenceRun) return Repetition.Once;
        return Options.ContinuousLoop ? Repetition.Endless : configured;
    }

    private async Task<int> RunIterationsAsync(GroupDefinition group, Scope scope, ExecutionPhase phase, ResultAccumulator accumulator, string path, string childPath)
    {
        var isMainLoop = ReferenceEquals(group, Definition.Loop);
        var repetition = isMainLoop ? MainLoopRepetition(group.Repetition) : group.Repetition;
        var repeatExpression = repetition.Expression is { } errorText ? Expression.Parse(errorText) : null;
        var watchdog = LoopWatchdog.Create(group, repetition, Options.LoopWatchdog, repeatExpression);
        var progressSnapshot = new IterationProgressSnapshot(scope, repeatExpression, Clock);
        var start = Clock.Now;
        var iteration = 0;

        async Task ExecuteIterationChildrenAsync()
        {
            if (group.Parallel)
            {
                await ExecuteParallelChildrenAsync(group, scope, phase, accumulator, childPath, iteration).ConfigureAwait(false);
                return;
            }
            var first = true;
            foreach (var child in group.Children)
            {
                if (!CanContinue(phase)) break;
                if (!first && repetition is { Mode: RepeatMode.Duration, StopWithinIteration: true } && Clock.Now - start >= repetition.Duration)
                {
                    Emit(new Diagnostic(group.Id, $"Zeitspanne {repetition.Duration.TotalSeconds:0.###} s abgelaufen – restliche Schritte von Iteration {iteration} übersprungen.")
                    {
                        Time = Clock.Now,
                        RunId = RunId,
                    });
                    break;
                }
                first = false;
                await ExecuteNodeAsync(child, scope, phase, accumulator, childPath, iteration, forceEnter: false).ConfigureAwait(false);
            }

        }

        bool CanRepeat()
        {
            if (isMainLoop && Options.CanBeginDut?.Invoke() == false) return false;
            if (iteration > 0 && Options.DutLimit is { } dutLimit && Volatile.Read(ref _dutsCompleted) >= dutLimit) return false;
            if (iteration > 0)
            {
                var more = repetition.Mode switch
                {
                    RepeatMode.Once => false,
                    RepeatMode.Count => iteration < repetition.Count,
                    RepeatMode.Duration => Clock.Now - start < repetition.Duration,
                    _ => true,
                };
                if (!more) return false;
            }

            return true;
        }

        while (CanContinue(phase))
        {
            if (!CanRepeat()) break;

            using var traceIteration = RunTrace.EnterNode(group.Id, path, iteration + 1);
            if (repetition.Mode == RepeatMode.While)
            {
                if (!TryEvaluate(repeatExpression!, scope, group, accumulator, out var whileValue) || !whileValue) break;
            }

            if (iteration > 0)
            {
                if (group.ResultBeforeRepeat == RepeatResultPolicy.ResetToNResult) accumulator.Reset();
                await Task.Yield(); // Endlosschleifen ohne await dürfen den Thread nicht blockieren
            }

            iteration++;
            UpdateFrameIteration(group.Id, iteration);
            Emit(new GroupIterationStarted(iteration) { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = iteration,
                ScopeId = scope.Id, ResultReset = iteration > 1 && group.ResultBeforeRepeat == RepeatResultPolicy.ResetToNResult });

            var decision = await ExecuteTrackedIterationAsync(watchdog, progressSnapshot, ExecuteIterationChildrenAsync).ConfigureAwait(false);

            if (!CanContinue(phase) || ShouldFinishIteration(repetition, phase, repeatExpression, scope, group, accumulator)) break;
            if (await ApplyWatchdogAsync(watchdog, decision, group, phase, accumulator).ConfigureAwait(false)) break;
        }
        return iteration;
    }

    private async Task<bool> ApplyWatchdogAsync(LoopWatchdog? watchdog, WatchdogDecision decision, GroupDefinition group, ExecutionPhase phase, ResultAccumulator accumulator)
    {
        if (Options.Trace is { } trace) RunTrace.Record(trace, "watchdog", new { Group = group.Id, Decision = decision });
        if (decision is WatchdogDecision.Error or WatchdogDecision.Warn)
        {
            ReportSafetyIncident("schleifenwaechter", group.Id, watchdog!.Message);
            Emit(new Diagnostic(group.Id, watchdog.Message) { Time = Clock.Now, RunId = RunId });
        }
        if (decision == WatchdogDecision.Error)
        {
            accumulator.Merge(ResultRating.Error);
            if (!phase.IsExit && _dutFlow.Value is { } flow) flow.ExitRequested = true;
            return true;
        }
        if (decision == WatchdogDecision.Delay)
        {
            try { await Clock.Delay(TimeSpan.FromMilliseconds(10), phase.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (phase.IsCancelled) { return true; }
        }
        return false;
    }

    private async Task<WatchdogDecision> ExecuteTrackedIterationAsync(LoopWatchdog? watchdog, IterationProgressSnapshot snapshot, Func<Task> execute)
    {
        using var progress = _iterationProgress.Enter();
        snapshot.BeginRound();
        await execute().ConfigureAwait(false);
        var hadProgress = snapshot.HasProgress(progress.HasProgress);
        if (hadProgress) ReportProgress();
        return watchdog?.EndRound(hadProgress) ?? WatchdogDecision.Continue;
    }

    private bool TryEvaluate(Expression expression, Scope scope, GroupDefinition group, ResultAccumulator accumulator, out bool value)
    {
        try
        {
            value = EvaluateTracedCondition(expression, scope, "Wiederholung");
            return true;
        }
        catch (Exception ex) when (ex is ExpressionException or VariableNotFoundException or TypeMismatchException)
        {
            value = false;
            accumulator.Merge(ResultRating.Error);
            Emit(new Diagnostic(group.Id, $"Wiederholungsausdruck '{expression.Source}': {ex.Message}") { Time = Clock.Now, RunId = RunId });
            return false;
        }
    }

    private bool EvaluateTracedCondition(Expression expression, Scope scope, string kind)
    {
        if (Options.Trace is not { } trace) return expression.EvaluateBool(scope);
        var resolver = new TraceConditionResolver(scope, expression.ReferencedNames);
        bool? result = null;
        try
        {
            result = expression.EvaluateBool(resolver);
            return result.Value;
        }
        finally
        {
            RunTrace.Record(trace, "condition", new { Kind = kind, Expression = expression.Source, Result = result, Values = resolver.Values });
        }
    }

    private sealed class TraceConditionResolver : IValueResolver
    {
        private readonly Scope _scope;
        public Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);

        public TraceConditionResolver(Scope scope, IReadOnlyList<string> names)
        {
            _scope = scope;
            // Supplement short-circuited names; actual reads below replace these initial values.
            foreach (var name in names)
                if (scope.TryLookup(name, out var variable, out _)) Values[name] = variable.Value;
        }

        public object Resolve(string name)
        {
            var value = _scope.Get(name);
            Values[name] = value;
            return value;
        }
    }

    private void PublishTraceDiagnostic(string nodeId, string path, int iteration)
    {
        if (Options.TraceFile is { } traceFile && Options.TraceIsAvailable?.Invoke() != false)
            Emit(new Diagnostic(nodeId, $"Ablaufaufzeichnung aktiv: {traceFile} (Platz {Options.StationName})")
            { Time = Clock.Now, RunId = RunId, Path = path, Iteration = iteration });
    }

    private static string Combine(string parentPath, string name) => string.IsNullOrEmpty(parentPath) ? name : $"{parentPath} > {name}";

    // ------------------------------------------------------------------ Zustand & Ereignisse

    internal void MarkDevelopmentRun() => IsDevelopmentRun = true;

    private void FinishRecordings(GroupDefinition group, string scopeId, string path, int iteration, ResultAccumulator accumulator)
    {
        if (!group.IsDutRun && !ReferenceEquals(group, Definition.Root)) return;
        var owner = group.IsDutRun ? scopeId : RunId;
        foreach (var unfinished in Recordings.CloseOwner(owner))
        {
            accumulator.Merge(ResultRating.Error);
            Emit(new StepCompleted(ResultRating.Error, unfinished.Data, null, null, null, "Aufzeichnung ohne abschließende Bewertung beendet; unvollständig.", OperatorAborted)
                { Time = Clock.Now, RunId = RunId, NodeId = group.Id, Path = path, Iteration = iteration, GroupScopeId = scopeId });
        }
    }
    public void ReportTraceFailure(string message) => Emit(new Diagnostic(null, message) { Time = Clock.Now, RunId = RunId });

    internal void Emit(EngineEvent e) => EmitCore(e, false);

    private void EmitCore(EngineEvent e, bool emergency)
    {
        // Assign and deliver events in one order, without holding the execution-stack gate during callbacks.
        lock (_eventGate)
        {
            if (IsEmergencyStopped && !emergency) return;
            if (e is DutRunStarted start) _emergencyDuts[start.DutRunId] = start;
            if (e is DutRunCompleted end) { _emergencyDuts.TryRemove(end.DutRunId, out _); _emergencyDutIds.TryRemove(end.DutRunId, out _); }
            lock (_gate)
            {
                e.Sequence = ++_sequence;
                var historyEvent = !Options.RetainWaveformsInHistory && e is StepCompleted { Value: WaveformSet or Waveform } step
                    ? step with { Value = step.Value.ToString() } : e;
                if (e is not TraceUpdated) _events.Add(historyEvent);
                if (_events.Count > Options.EventHistoryLimit)
                    _events.RemoveRange(0, _events.Count - Math.Max(0, Options.EventHistoryLimit));
            }
            EventRaised?.Invoke(e);
        }
    }

    internal IDisposable EnterTransientState(EngineState state)
    {
        lock (_gate) _transient.Add(state);
        PublishState();
        return new Callback(() =>
        {
            lock (_gate) _transient.Remove(state);
            PublishState();
        });
    }

    private void PushFrame(ExecutionFrame frame)
    {
        lock (_gate)
        {
            _stack.Add(frame with { Branch = ExecutionBranch.Value ?? "" });
            PublishSafetyStack();
        }
        PublishState();
    }

    private void PopFrame(string nodeId)
    {
        lock (_gate)
        {
            var index = _stack.FindLastIndex(frame => frame.NodeId == nodeId && frame.Branch == (ExecutionBranch.Value ?? ""));
            if (index >= 0) _stack.RemoveAt(index);
            PublishSafetyStack();
        }
        PublishState();
    }

    private void UpdateFrameIteration(string nodeId, int iteration)
    {
        lock (_gate)
        {
            var index = _stack.FindLastIndex(frame => frame.NodeId == nodeId && frame.Branch == (ExecutionBranch.Value ?? ""));
            if (index >= 0) _stack[index] = _stack[index] with { Iteration = iteration };
            PublishSafetyStack();
        }
    }

    private EngineState ComputeState()
    {
        if (IsEmergencyStopped) return EngineState.Completed;
        if (_completed) return EngineState.Completed;
        if (_transient.Count > 0) return _transient[^1];
        if (_stack.Count == 0) return _started == 1 ? EngineState.Initializing : EngineState.Idle;
        if (_stack.Any(frame => frame.NodeId == Definition.Finalization.Id)) return EngineState.Finalizing;
        if (_stack.Any(frame => frame.IsExit)) return EngineState.Exiting;
        if (_stack.Any(frame => frame.NodeId == Definition.Init.Id)) return EngineState.Initializing;
        return EngineState.Testing;
    }

    private void PublishState()
    {
        EngineState state;
        lock (_gate)
        {
            state = ComputeState();
            if (state == _lastPublishedState) return;
            _lastPublishedState = state;
        }
        Emit(new StateChanged(state) { Time = Clock.Now, RunId = RunId });
    }

    private sealed class Callback(Action action) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) action();
        }
    }
}

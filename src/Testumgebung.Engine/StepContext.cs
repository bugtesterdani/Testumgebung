/**
 * @file
 * @brief Vermittelt einem Schritt seine Variablen, Geräte, Werkerinteraktion und Abbruchsignale.
 */

using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Scopes;
using Testumgebung.Hardware;

namespace Testumgebung.Engine;

/// <summary>Anbindung der Werkeroberfläche an Werkerinteraktionen.</summary>
public interface IOperatorInterface
{
    Task<object?> AskAsync(string runId, OperatorPrompt prompt, CancellationToken cancellationToken);

    /// <summary>Report the actual pending answer task only once the interactive prompt is presented.
    /// A host without this capability does not exempt the wait from the abort watchdog.</summary>
    Task<object?> AskAsync(string runId, OperatorPrompt prompt, CancellationToken cancellationToken, Action<Task> presented)
        => AskAsync(runId, prompt, cancellationToken);
}

/// <summary>Laufzeitkontext eines Schritts – Variablen des Ordners, Hardware über abstrakte Namen.</summary>
internal sealed class StepContext(
    TestRun run,
    StepDefinition step,
    string path,
    Scope scope,
    ExecutionPhase phase,
    int iteration,
    StepDeadline? deadline = null) : IStepContext, IAsyncDisposable
{
    // Worker-Rückrufe laufen auf fremden Leser-Tasks: die aktuelle Frame-Kette festhalten.
    private readonly Action _reportProgress = run.CaptureProgressReporter();
    private readonly StepDeadline[] _callingDeadlines = run.CallingStepDeadlines;
    private readonly ParallelStepAccess? _parallelAccess = run.ExecutionBranch.Value is { Length: > 0 } branch
        ? new ParallelStepAccess(run, branch, scope.Id, step.Name, deadline?.Token ?? phase.Token) : null;
    private CancellationToken token => _parallelAccess?.Token ?? deadline?.Token ?? phase.Token;
    public ValueTask DisposeAsync() => _parallelAccess?.DisposeAsync() ?? ValueTask.CompletedTask;

    private static long _displayCounter;

    public Testumgebung.Domain.Processes.IProcessSession Processes { get { run.CheckEmergencyAccess(); return run.Processes; } }
    public string ProcessOwner
    {
        get
        {
            if (run.ProcessOwnerOverride.Value is { } owner) return owner;
            for (var current = scope; current is not null; current = current.Parent)
                if (current.GroupId is { } id && run.Definition.Find(id) is GroupDefinition { IsDutRun: true }) return current.Id;
            return run.RunId;
        }
    }
    public Testumgebung.Domain.Curves.EnvelopeRecordings Recordings => run.Recordings;
    public bool IsOperatorAborted => run.OperatorAborted;
    public void ReportTrace(WaveformSet data) => ReportTraceCore(data, null);
    public void ReportTrace(WaveformSet data, bool hasEnvelopeViolation) => ReportTraceCore(data, hasEnvelopeViolation);
    private void ReportTraceCore(WaveformSet data, bool? hasEnvelopeViolation) => run.Emit(new TraceUpdated(data) { Time = run.Clock.Now, RunId = run.RunId, NodeId = step.Id, Path = path, Iteration = iteration, HasEnvelopeViolation = hasEnvelopeViolation });
    public string RunId => run.RunId;
    public IReadOnlyList<Testumgebung.Domain.Code.ManagedAssembly> ManagedAssemblies => run.Definition.Assemblies;
    public string StepId => step.Id;
    public string Path => path;
    public CancellationToken CancellationToken => token;
    public IClock Clock => deadline ?? phase.CallerDeadline ?? run.Clock;

    internal VarType OperatorViewTargetType(string name)
    {
        var variable = scope.Lookup(name);
        if (variable.IsReadOnly) throw new InvalidOperationException($"Systemvariable '{name}' ist schreibgeschützt.");
        return variable.Type;
    }

    public object Get(string name) => scope.Get(name);
    public void ReportProgress() => _reportProgress();

    public async Task<bool> PrintLabelAsync(LabelPrintRequest request)
    {
        run.CheckEmergencyAccess();
        if (run.Options.LabelPrinter is not { } printer) return false;
        await printer.SendAsync(request, CancellationToken).ConfigureAwait(false);
        return true;
    }

    public object? Preset(string name) => run.Options.Presets is { } entries && entries.TryGetValue(name, out var value) ? value
        : run.Options.SessionPresets is { } entries2 && entries2.TryGetValue(name, out var sv) ? sv : null;

    public void Set(string name, object? value) => scope.Set(name, value);

    public async Task<double> ReadAsync(string resource)
    {
        var binding = await CheckAccessAsync(resource).ConfigureAwait(false);
        using (Track(binding, "lesen"))
            return await binding.Adapter.ReadAsync(binding.Channel, token).ConfigureAwait(false);
    }

    public async Task WriteAsync(string resource, double value)
    {
        var binding = await CheckAccessAsync(resource).ConfigureAwait(false);
        using (Track(binding, "schreiben"))
            await binding.WriteAsync(value, token).ConfigureAwait(false);
    }

    public async Task<T> UseDeviceAsync<T>(string resource, string operation, Func<IHardwareAdapter, string, CancellationToken, Task<T>> action)
    {
        var binding = await CheckAccessAsync(resource).ConfigureAwait(false);
        using (Track(binding, operation))
            return await action(binding.Adapter, binding.Channel, token).ConfigureAwait(false);
    }

    public async Task<T[]> UseIndependentDevicesAsync<T>(IReadOnlyList<string> resources, string operation,
        Func<string, IHardwareAdapter, string, CancellationToken, Task<T>> action)
    {
        var bindings = resources.Select(CheckAccess).ToArray();
        var result = new T[bindings.Length];
        if (!CanPartitionReads(bindings))
        {
            for (var index = 0; index < bindings.Length; index++)
                result[index] = await ReadOneAsync(index).ConfigureAwait(false);
            return result;
        }

        // Reserve the entire set atomically for a step in an existing parallel group.
        if (_parallelAccess is not null) await _parallelAccess.AcquireAsync(bindings.Select(binding => binding.Key)).ConfigureAwait(false);
        var started = run.Clock.Now;
        var groups = Enumerable.Range(0, bindings.Length).GroupBy(index => bindings[index].ParallelReadEndpoint).ToArray();
        await Task.WhenAll(groups.Select(group => Task.Run(async () =>
        {
            using var branch = (run.Clock as IParallelClock)?.BeginBranch(started);
            foreach (var index in group)
                result[index] = await ReadOneAsync(index).ConfigureAwait(false);
        }, token))).ConfigureAwait(false);
        return result;

        Task<T> ReadOneAsync(int index)
        {
            var resource = resources[index];
            return UseDeviceAsync(resource, operation, (adapter, channel, ct) => action(resource, adapter, channel, ct));
        }
    }

    private static bool CanPartitionReads(ResourceBinding[] bindings)
    {
        if (bindings.Any(binding => binding.ParallelReadEndpoint is null)) return false;
        // Never split aliases of the same adapter or reservation across groups.
        return bindings.GroupBy(binding => binding.Adapter, ReferenceEqualityComparer.Instance)
                .All(group => group.Select(binding => binding.ParallelReadEndpoint).Distinct().Count() == 1)
            && bindings.GroupBy(binding => binding.Key, StringComparer.Ordinal)
                .All(group => group.Select(binding => binding.ParallelReadEndpoint).Distinct().Count() == 1)
            && bindings.Select(binding => binding.ParallelReadEndpoint).Distinct().Count() > 1;
    }

    /// <summary>Zugriff im gemeinsamen Protokoll erfassen (falls vorhanden).</summary>
    private IDisposable? Track(ResourceBinding binding, string operation)
    {
        run.CheckEmergencyAccess();
        ReportProgress();
        run.Options.OnDeviceAccess?.Invoke(binding);
        var journal = run.Options.AccessJournal?.Begin(run.RunId, run.Options.StationName, binding, operation);
        if (run.Options.Trace is not { } trace) return journal;
        return new TraceAccess(trace, binding, operation, journal);
    }

    public Testumgebung.Domain.Curves.CurveDefinition? FindCurve(string id, string? version) => run.Definition.Curves.Find(id, version);

    public BusDatabaseDefinition? FindBusDatabase(string name) => run.Definition.FindBusDatabase(name);

    public async Task<OutputState> CurveOutputAsync(string resource, CurveCommand command, OutputCurve? curve)
    {
        var binding = await CheckAccessAsync(resource).ConfigureAwait(false);
        if (binding.Adapter is not IWaveformOutputAdapter output)
            throw new InvalidOperationException($"Gerät '{binding.Adapter.Name}' ({resource}) ist kein Kurvenausgang.");
        using var tracked = Track(binding, "Kurve " + command);
        switch (command)
        {
            case CurveCommand.Load:
                await output.LoadAsync(binding.Channel, curve ?? throw new ArgumentNullException(nameof(curve)), token).ConfigureAwait(false);
                break;
            case CurveCommand.Transfer:
                await output.TransferAsync(binding.Channel, token).ConfigureAwait(false);
                break;
            case CurveCommand.Start:
                if (binding.OutputActivity is not null && output is IChannelAwareWaveformOutputAdapter channelAware)
                    await channelAware.StartAsync(binding.Channel, binding.ReportCurveChannelEnabled, token).ConfigureAwait(false);
                else
                {
                    await output.StartAsync(binding.Channel, token).ConfigureAwait(false);
                    binding.ReportCurve(true);
                }
                break;
            default:
                await output.StopAsync(binding.Channel, CancellationToken.None).ConfigureAwait(false); // Stoppen auch in der Abbruchfolge
                binding.ReportCurve(false);
                break;
        }
        return output.GetOutputState(binding.Channel);
    }

    public IReadOnlyList<SuitabilityIssue> CheckOutput(string resource, OutputCurve curve)
    {
        var binding = CheckAccess(resource);
        if (binding.Adapter is not IWaveformOutputAdapter output)
            throw new InvalidOperationException($"Gerät '{binding.Adapter.Name}' ({resource}) ist kein Kurvenausgang.");
        return OutputSuitability.Check(output.GetOutputCapabilities(binding.Channel), curve);
    }

    public async Task<WaveformSet> CaptureAsync(IReadOnlyList<string> resources, double sampleRate, int samples)
    {
        if (resources.Count == 0) throw new InvalidOperationException("Keine Kanäle für die Kurvenaufnahme angegeben.");
        var bindings = resources.Select(CheckAccess).ToList();
        var adapter = bindings[0].Adapter;
        if (bindings.Any(binding => !ReferenceEquals(binding.Adapter, adapter)))
            throw new InvalidOperationException("Gemeinsame Zeitbasis: alle Kanäle einer Aufnahme müssen am selben Gerät liegen.");
        if (adapter is not IWaveformAdapter wave)
            throw new InvalidOperationException($"Gerät '{adapter.Name}' unterstützt keine Kurvenaufnahme.");
        if (_parallelAccess is not null) await _parallelAccess.AcquireAsync(bindings.Select(binding => binding.Key)).ConfigureAwait(false);
        return await CaptureMapped(wave, bindings, sampleRate, samples).ConfigureAwait(false);
    }

    private sealed class TraceAccess : IDisposable
    {
        private readonly IRunTraceSink _sink;
        private readonly ResourceBinding _binding;
        private readonly string _operation;
        private readonly IDisposable? _journal;
        private readonly IDisposable? _context;
        private readonly long _start = System.Diagnostics.Stopwatch.GetTimestamp();

        public TraceAccess(IRunTraceSink sink, ResourceBinding binding, string operation, IDisposable? journal)
        {
            _sink = sink; _binding = binding; _operation = operation; _journal = journal;
            _context = RunTrace.EnterDevice(binding.Name, binding.Adapter.Name);
            RunTrace.Record(sink, "deviceStart", new { Resource = binding.Name, Device = binding.Adapter.Name, Operation = operation });
        }

        public void Dispose()
        {
            try { _journal?.Dispose(); }
            finally
            {
                RunTrace.Record(_sink, "deviceEnd", new { Resource = _binding.Name, Device = _binding.Adapter.Name, Operation = _operation,
                    DurationMs = System.Diagnostics.Stopwatch.GetElapsedTime(_start).TotalMilliseconds });
                _context?.Dispose();
            }
        }
    }

    private async Task<WaveformSet> CaptureMapped(IWaveformAdapter wave, List<ResourceBinding> bindings, double sampleRate, int samples)
    {
        var tracked = bindings.Select(binding => Track(binding, "Kurvenaufnahme")).ToList();
        WaveformSet set;
        try
        {
            set = await wave.CaptureAsync(bindings.Select(binding => binding.Channel).ToList(), sampleRate, samples, token).ConfigureAwait(false);
        }
        finally
        {
            for (var index = tracked.Count - 1; index >= 0; index--) tracked[index]?.Dispose();
        }
        // Gerätekanal → abstrakter Name (Tests und Ergebnisse verwenden nur abstrakte Namen).
        return new WaveformSet(set.Channels.Select((waveform, index) => waveform with { Channel = bindings[index].Name }).ToList());
    }

    public async Task<object?> AskOperatorAsync(OperatorPrompt prompt)
    {
        var shown = prompt with
        {
            DisplayId = $"{step.Id}#{Interlocked.Increment(ref _displayCounter)}",
            GroupScopeId = scope.Id,
            StepName = step.Name,
        };
        run.Emit(new OperatorContentShown(shown) { Time = run.Clock.Now, RunId = run.RunId, NodeId = step.Id, Path = path, Iteration = iteration });

        // „Ablauf fortsetzen“: Inhalt anzeigen, nicht auf Antwort warten.
        if (!shown.WaitForAnswer) return shown.ExpectsValue ? shown.DefaultValue : null;
        ReportProgress();

        var ui = run.Options.Operator ?? throw new InvalidOperationException("Keine Werkeroberfläche angebunden.");
        object? answer;
        using (TestRun.PauseCallingSteps(_callingDeadlines, deadline))
        using (run.EnterTransientState(EngineState.AwaitingOperator))
        using (var wait = run.BeginExitOperatorWait(step, phase, token))
            answer = await (wait is null ? ui.AskAsync(run.RunId, shown, token)
                : ui.AskAsync(run.RunId, shown, token, wait.Presented)).ConfigureAwait(false);

        var (value, error) = shown.Validate(answer);
        if (error is not null) throw new InvalidOperationException($"Werkereingabe ungültig: {error}");
        run.Emit(new OperatorAnswered(shown.DisplayId, value) { Time = run.Clock.Now, RunId = run.RunId, NodeId = step.Id, Path = path, Iteration = iteration });
        return shown.ExpectsValue ? value : null;
    }

    internal void OpenOperatorView(string name, OperatorViewLifetime lifetime, bool liveData, string json)
        => run.OpenView(name, lifetime, liveData, json, scope.Id);

    internal void UpdateOperatorView(OperatorViewTarget target, string json, bool merge)
        => run.UpdateView(target, json, merge);

    internal void CloseOperatorView(bool all)
    {
        run.CheckEmergencyAccess();
        if (all) run.CloseAllViews();
        else run.CloseView(OperatorViewTarget.Step);
    }

    internal async Task<OperatorViewMessage?> WaitOperatorViewAsync(IReadOnlySet<string> types, TimeSpan timeout)
    {
        if (timeout > TimeSpan.Zero) ReportProgress();
        OperatorViewMessage? message;
        using (TestRun.PauseCallingSteps(_callingDeadlines, deadline))
        using (run.EnterTransientState(EngineState.AwaitingOperator))
            message = await run.WaitViewMessageAsync(step.Id, OperatorViewTarget.Current, types, timeout, token).ConfigureAwait(false);
        if (message is not null) ReportProgress();
        return message;
    }

    public IReadOnlyList<(string Name, VarType Type)> VisibleVariables()
        => scope.VisibleVariables().Select(variable => (variable.Name, variable.Type)).ToList();

    public string? ExpectedPythonFingerprint => run.Options.ExpectedPythonFingerprint;
    public string? ProgramPythonVenv => Testumgebung.Workers.PythonEnvironmentResolver.ProgramSelection(run.Options.PythonVenv, run.Definition.PythonEnvironmentId);
    public PairedStationContext? PairedStation => run.Options.PairedStation;
    public bool IsReferenceRun => run.Options.ReferenceRun;

    public Testumgebung.Domain.Code.ICodeRuntime? CodeRuntime => run.Options.CodeRuntime is { } runtime ? new EmergencyCodeRuntime(runtime, run.CheckEmergencyAccess) : null;

    public Testumgebung.Domain.Code.CodeDebugConfig CodeDebugConfig
        => run.Options.Debugger?.CodeConfigFor(step.Id) ?? Testumgebung.Domain.Code.CodeDebugConfig.Off;

    public Task<Testumgebung.Domain.Code.CodeDebugStop> CodeDebugAsync(
        Testumgebung.Domain.Code.CodeDebugEvent debugEvent, Testumgebung.Domain.Code.CodeDebugCapability capability)
        => run.Options.Debugger is { } debugger
            ? debugger.OnCodeEventAsync(step.Id, step.Name, path, iteration, capability, debugEvent, token)
            : Task.FromResult(Testumgebung.Domain.Code.CodeDebugStop.Continue);

    public Testumgebung.Domain.Code.CodeBlockDefinition? FindLibraryBlock(string id)
        => run.Definition.Library.FirstOrDefault(codeBlock => codeBlock.Id == id);

    public GroupBlockDefinition? FindGroupBlock(string id)
        => run.Definition.GroupLibrary.FirstOrDefault(groupBlock => groupBlock.Id == id);

    public Task<(ResultRating Rating, IReadOnlyDictionary<string, object?> Outputs)> ExecuteGroupBlockAsync(
        GroupBlockDefinition block, IReadOnlyDictionary<string, object?> inputs)
        => run.ExecuteGroupBlockAsync(block, inputs, phase, path, iteration, deadline);

    public void ReportLiveOutput(LiveOutputUpdate update)
    {
        token.ThrowIfCancellationRequested();
        update.Validate();
        run.Emit(new LiveOutputReported(update) { Time = run.Clock.Now, RunId = run.RunId, NodeId = step.Id, Path = path, Iteration = iteration });
    }

    public void Log(string message)
        => run.Emit(new Diagnostic(step.Id, message) { Time = run.Clock.Now, RunId = run.RunId, Path = path, Iteration = iteration });

    private async Task<ResourceBinding> CheckAccessAsync(string resource)
    {
        var binding = CheckAccess(resource);
        if (_parallelAccess is not null) await _parallelAccess.AcquireAsync([binding.Key]).ConfigureAwait(false);
        return binding;
    }

    private bool ReservedInScope(string key)
    {
        for (var current = scope; current is not null; current = current.Parent)
            if (run.HasScopeReservation(current.Id, key)) return true;
        return false;
    }

    private ResourceBinding CheckAccess(string resource)
    {
        run.CheckEmergencyAccess();
        var registry = run.Options.Hardware ?? throw new InvalidOperationException("Keine Prüfplatzkonfiguration (HardwareRegistry) gesetzt.");
        var binding = registry.Resolve(resource);
        if (binding.RequiresLock && (!run.Resources.IsHeldBy(binding.Key, run.RunId) || (_parallelAccess is not null && !ReservedInScope(binding.Key))))
            throw new UnreservedHardwareAccessException(
                $"Zugriff auf '{resource}' ohne Reservierung. Gemeinsam genutzte Hardware muss an einer Gruppe reserviert werden.");
        return binding;
    }
}

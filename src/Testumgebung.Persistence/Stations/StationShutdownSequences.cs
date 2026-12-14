using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Instruments;

namespace Testumgebung.Persistence.Stations;

public sealed partial class DevicePool
{
    internal IHardwareAdapter BeginSequenceAccess(StationSetup setup, string station, string id, TestProject? project)
    {
        var device = setup.Device(id) ?? throw new StationSetupException($"Gerät {id} fehlt.");
        var key = InstanceKey(device, station);
        lock (_gate)
        {
            if (_shutdowns.ContainsKey(key) && !_devices.ContainsKey(key)) throw new StationSetupException($"{device.Name}: Geräteaufbau läuft noch; Abschaltung nicht bestätigt.");
            _shutdowns[key] = _shutdowns.GetValueOrDefault(key) + 1;
            if (_devices.TryGetValue(key, out var existing)) return existing;
        }
        try
        {
            IHardwareAdapter created = device.IsSimulation
                ? new Testumgebung.Hardware.SimulationAdapter(device.Name) { Clock = Clock }
                : ProjectInstruments.Create(project, device);
            lock (_gate)
            {
                if (!_devices.TryGetValue(key, out var existing)) { _devices.Add(key, created); PublishAdapters(); return created; }
                if (created is IDisposable disposable)
                    new Thread(() => { try { disposable.Dispose(); } catch (Exception ex) { Trace.TraceWarning(ex.Message); } }) { IsBackground = true }.Start();
                return existing;
            }
        }
        catch { EndShutdown(key); throw; }
    }
}

public sealed partial class StationCoordinator
{
    private TestProject? _shutdownProject;
    private readonly Dictionary<string, IReadOnlyList<string>> _shutdownProblems = new(StringComparer.Ordinal);
    private readonly HashSet<string> _shutdownAcknowledgements = new(StringComparer.Ordinal);
    public bool ShutdownWasAcknowledged(string station) { lock (_gate) return _shutdownAcknowledgements.Contains(station); }
    private readonly Dictionary<string, int> _shutdownStations = new(StringComparer.Ordinal);
    public event Action<string>? SafetyChanged;
    public event Action<ShutdownStepResult>? ShutdownStepCompleted;
    public event Action<EmergencyCause>? ShutdownEmergencyRequested;
    public IReadOnlyList<string> ShutdownProblems(string station) { lock (_gate) return _shutdownProblems.GetValueOrDefault(station) ?? []; }
    public TimeSpan ShutdownRoundBudget => TimeSpan.FromSeconds(Math.Max(Setup.Sicherheit.Notabschaltung.JeGeraet,
        Setup.Stations.Select(station => station.Abschaltsequenz is { } sequence
            ? sequence.Schritte.GroupBy(step => step.Gruppe).Sum(group => group.Max(step => step.Zeitbudget)) + (sequence.AbschliessendAlleGeraete ? Setup.Sicherheit.Notabschaltung.JeGeraet : 0)
            : 0).DefaultIfEmpty().Max()));

    private bool UsedElsewhere(StationSetup setup, string station, string device)
    {
        lock (_gate) return _running.Keys.Where(other => other != station)
            .Any(other => setup.Station(other)?.Resources.Any(resource => resource.Device == device) == true);
    }

    // Called while the coordinator gate is held: registration of a run must not race a shutdown of shared hardware.
    private string? ShutdownStartRefusal(string station)
    {
        if (_shutdownStations.ContainsKey(station)) return "Abschaltsequenz läuft noch.";
        var shared = (_setup.Station(station)?.Resources ?? []).Select(resource => _setup.Device(resource.Device))
            .OfType<DeviceConfig>().Where(device => device.Shared || !device.IsSimulation).Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        if (_shutdownStations.Keys.Any(other => _setup.Station(other)?.Resources.Any(resource => shared.Contains(resource.Device)) == true))
            return "Abschaltsequenz an einem gemeinsamen Gerät läuft noch.";
        return _shutdownProblems.TryGetValue(station, out var problems)
            ? "Abschaltzustand nicht quittiert: " + string.Join(" ", problems) : null;
    }

    private static string StepDevice(StationConfig station, ShutdownStep step)
        => step.Art == ShutdownStepKind.GeraetSicher ? step.Geraet : station.Resources.First(resource => resource.Name == step.Ressource).Device;

    private double? ExecuteShutdownStep(StationSetup setup, StationConfig station, ShutdownStep step,
        CancellationToken token, Action<double> measured, Action checkAccess, TestProject? project = null)
    {
        if (step.Art == ShutdownStepKind.Warten) return ShutdownSequenceRunner.Execute(step, null, "", token, checkAccess: checkAccess);
        var id = StepDevice(station, step);
        var key = DevicePool.InstanceKey(setup.Device(id)!, station.Name);
        Pool.RegisterOutputLimits(setup);
        var adapter = Pool.BeginSequenceAccess(setup, station.Name, id, project ?? _shutdownProject);
        try
        {
            Pool.ConfigureOutputWatchdog(setup, station.Name, setup.Device(id)!, adapter);
            if (project is not null) EnsureTestProfile(setup, id, project, adapter);
            if (project is not null && adapter is Testumgebung.Hardware.SimulationAdapter simulation)
                foreach (var assignment in station.Resources.Where(resource => resource.Device == id))
                    if (Pool.FirstConfiguration(simulation, assignment.Channel))
                        StationHardware.Configure(simulation, assignment, project, new Random(1), 1);
            var channel = step.Art == ShutdownStepKind.GeraetSicher ? "" : station.Resources.First(resource => resource.Name == step.Ressource).Channel;
            var binding = ShutdownWriteBinding(setup, station, step, adapter, channel);
            var result = ShutdownSequenceRunner.Execute(step, adapter, channel, token, measured, checkAccess, binding,
                (safe, ct) => Pool.ApplySafeStateAsync(key, safe, ct));
            return result;
        }
        finally { Pool.EndShutdown(key); }
    }

    private ResourceBinding? ShutdownWriteBinding(StationSetup setup, StationConfig station, ShutdownStep step, IHardwareAdapter adapter, string channel)
    {
        if (step.Art != ShutdownStepKind.Setzen) return null;
        var assignment = station.Resources.First(resource => resource.Name == step.Ressource);
        return new ResourceBinding(step.Ressource, adapter, channel, false)
        {
            Station = station.Name, OutputActivity = Pool.OutputActivity(setup, station.Name, assignment)
        };
    }

    private static void EnsureTestProfile(StationSetup setup, string id, TestProject project, IHardwareAdapter adapter)
    {
        if (adapter is CustomTextInstrument custom && custom.ProfileSignature != ProjectInstruments.Profile(project, setup.Device(id)!.Adapter)?.Signature())
            throw new StationSetupException("Geräteprofil wurde geändert. Zuordnung ohne laufende Prüfung erneut speichern.");
    }

    private void ReportShutdownStep(ShutdownStepResult result, bool emergency)
    {
        if (ShutdownStepCompleted is { } completed)
            foreach (Action<ShutdownStepResult> subscriber in completed.GetInvocationList())
                try { subscriber(result); } catch (Exception ex) { Trace.TraceWarning("Abschaltdiagnose: " + ex.Message); }
        if (!emergency && !result.Confirmed && result.Step.BeiFehler == ShutdownFailureAction.Notabschaltung)
            ShutdownEmergencyRequested?.Invoke(new(EmergencyTrigger.Watchdog, DateTimeOffset.UtcNow, result.Station,
                $"Abschaltsequenz {result.Station}: {result.Step.Description} nicht bestätigt"));
    }

    private ShutdownSequenceRunner SequenceRunner(StationSetup setup, StationConfig station, bool emergency, bool forceShared = false)
    {
        var generation = EmergencyGeneration;
        void CheckAccess()
        {
            if (!emergency && (generation != EmergencyGeneration || EmergencyBlocked))
                throw new EmergencyStopException("Abschaltschritt durch PC-Notabschaltung abgehängt.");
        }
        return new((step, token, measured) =>
            {
                CheckAccess();
                return ExecuteShutdownStep(setup, station, step, token, measured, CheckAccess);
            },
            result => ReportShutdownStep(result, emergency), step => !emergency && !forceShared && step.Art != ShutdownStepKind.Warten &&
                setup.Device(StepDevice(station, step)) is { } device && (device.Shared || !device.IsSimulation) && UsedElsewhere(setup, station.Name, device.Id));
    }

    private void RememberShutdownProblems(string station, IReadOnlyList<string> problems)
    {
        lock (_gate)
        {
            EndStationShutdown(station);
            if (problems.Count > 0) { _shutdownProblems[station] = problems; _shutdownAcknowledgements.Remove(station); }
            RefreshHardwareWatchdogSafetyBlock();
        }
        SafetyChanged?.Invoke(station);
    }

    private void EndStationShutdown(string station)
    {
        if (_shutdownStations[station] == 1) _shutdownStations.Remove(station);
        else _shutdownStations[station]--;
    }

    private static HashSet<string> StationSafetyNetKeys(StationSetup setup, string station, bool coordinateSequences)
    {
        var config = setup.Station(station);
        var keys = StationDeviceKeys(setup, config).ToHashSet(StringComparer.Ordinal);
        if (coordinateSequences && config?.Abschaltsequenz is null)
            keys.ExceptWith(setup.Stations.Where(other => other.Abschaltsequenz is not null)
                .SelectMany(other => StationDeviceKeys(setup, other)));
        return keys;
    }

    private static IEnumerable<string> StationDeviceKeys(StationSetup setup, StationConfig? config)
        => (config?.Resources ?? []).Select(resource => setup.Device(resource.Device)).OfType<DeviceConfig>()
            .Select(device => DevicePool.InstanceKey(device, config!.Name));

    private async Task<IReadOnlyList<string>> RunStationShutdownAsync(string station, CancellationToken token, bool remember = true, bool forceShared = false, bool coordinateSequences = false)
    {
        lock (_gate) _shutdownStations[station] = _shutdownStations.GetValueOrDefault(station) + 1;
        var problems = new List<string>();
        try
        {
            var setup = Setup;
            var config = setup.Station(station);
            if (config?.Abschaltsequenz is { } sequence)
            {
                try
                {
                    sequence.Validate(setup, config);
                    var results = await SequenceRunner(setup, config, false, forceShared).RunAsync(station, sequence, token).ConfigureAwait(false);
                    problems.AddRange(results.Where(result => !result.Confirmed).Select(result => result.ToString()));
                }
                catch (Exception ex) { problems.Add(ex.Message); }
            }
            if (config?.Abschaltsequenz?.AbschliessendAlleGeraete != false)
                problems.AddRange(await SafeStateStationDevicesAsync(station, token, forceShared, coordinateSequences).ConfigureAwait(false));
        }
        catch (Exception ex) { problems.Add(ex.Message); }
        finally
        {
            if (remember) RememberShutdownProblems(station, problems);
            else lock (_gate) EndStationShutdown(station);
        }
        return problems;
    }

    public IReadOnlyList<string> SafeStateStationEmergency(string station, TimeSpan budget)
    {
        var watch = Stopwatch.StartNew();
        var setup = Setup;
        var config = setup.Station(station);
        var problems = new List<string>();
        try
        {
            if (config?.Abschaltsequenz is { } sequence)
            {
                try
                {
                    sequence.Validate(setup, config);
                    problems.AddRange(SequenceRunner(setup, config, true).Run(station, sequence, true, totalBudget: budget)
                        .Where(result => !result.Confirmed).Select(result => result.ToString()));
                }
                catch (Exception ex) { problems.Add(ex.Message); }
            }
            if (config?.Abschaltsequenz?.AbschliessendAlleGeraete != false)
            {
                var keys = StationSafetyNetKeys(setup, station, coordinateSequences: true);
                problems.AddRange(SafeStateRemainingEmergency(budget > watch.Elapsed ? budget - watch.Elapsed : TimeSpan.Zero,
                    TimeSpan.FromSeconds(setup.Sicherheit.Notabschaltung.JeGeraet), keys, include: true));
            }
        }
        catch (Exception ex) { problems.Add($"Abschaltsequenz {station}: {ex.Message}"); }
        return problems;
    }
}

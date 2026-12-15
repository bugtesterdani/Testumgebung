using Testumgebung.Contracts;

namespace Testumgebung.Persistence.Stations;

public sealed partial class DevicePool
{
    internal Task<Exception?> InitializeSafeDevice(DeviceConfig device, TestProject? project, CancellationTokenSource deadline, bool applySafe = true)
    {
        // Cover construction as well as shutdown, without holding the pool gate during driver code.
        lock (_gate) _shutdowns[device.Id] = _shutdowns.GetValueOrDefault(device.Id) + 1;
        return Task.Run(async () =>
        {
            try
            {
                IHardwareAdapter? adapter;
                lock (_gate) _devices.TryGetValue(device.Id, out adapter);
                if (adapter is null)
                {
                    adapter = ProjectInstruments.Create(project, device);
                    lock (_gate) { _devices.Add(device.Id, adapter); PublishAdapters(); }
                }
                if (applySafe && adapter is ISafeStateAdapter safe) { await ApplySafeStateAsync(device.Id, safe, deadline.Token).ConfigureAwait(false); }
                return (Exception?)null;
            }
            catch (Exception ex) { return ex; }
            finally { deadline.Dispose(); EndShutdown(device.Id); }
        });
    }
}

public sealed partial class StationCoordinator
{
    private bool _startupPending;
    private bool _startupChecked;
    private int _hardwareWatchdogSafetyBlocked;
    public bool HardwareWatchdogSafetyBlocked => Volatile.Read(ref _hardwareWatchdogSafetyBlocked) != 0;
    private Task<IReadOnlyDictionary<string, IReadOnlyList<string>>>? _startupSafetyTask;
    private readonly HashSet<string> _startupAcknowledgements = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<string>> _startupProblems = new(StringComparer.Ordinal);
    public bool StartupPending { get { lock (_gate) return _startupPending; } }
    public bool StartupChecked { get { lock (_gate) return _startupChecked; } }
    public bool StartupWasAcknowledged(string station) { lock (_gate) return _startupAcknowledgements.Contains(station); }
    public IReadOnlyList<string> StartupProblems(string station)
    {
        lock (_gate) return (_startupProblems.GetValueOrDefault(station) ?? []).Concat(_shutdownProblems.GetValueOrDefault(station) ?? []).ToArray();
    }
    public void BeginStartupSafety() { lock (_gate) { _startupPending = true; RefreshHardwareWatchdogSafetyBlock(); } }

    // Caller holds the coordinator gate; the heartbeat reads only the published flag.
    private void RefreshHardwareWatchdogSafetyBlock()
        => Volatile.Write(ref _hardwareWatchdogSafetyBlocked,
            _startupPending || _shutdownProblems.Count > 0 || _startupProblems.Values.Any(problems => problems.Count > 0) ? 1 : 0);
    public event Action<string>? StartupAcknowledged;

    public bool AcknowledgeStartup(string station, string user, string reason)
    {
        string text;
        lock (_gate)
        {
            var problems = StartupProblems(station);
            if (_startupPending || _shutdownStations.ContainsKey(station) || string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(reason) || problems.Count == 0) return false;
            text = $"{station}: {(_shutdownProblems.ContainsKey(station) ? "Abschaltzustand" : "Startprüfung")} quittiert durch {user.Trim()}; Grund: {reason.Trim()}; {string.Join("; ", problems)}";
            if (_shutdownProblems.ContainsKey(station)) _shutdownAcknowledgements.Add(station);
            else _startupAcknowledgements.Add(station);
            _startupProblems.Remove(station);
            _shutdownProblems.Remove(station);
            RefreshHardwareWatchdogSafetyBlock();
        }
        StartupAcknowledged?.Invoke(text);
        return true;
    }

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> InitializeSafeStateAsync(TestProject? project = null)
    {
        lock (_gate)
        {
            if (_startupSafetyTask is { IsCompleted: false }) return _startupSafetyTask;
            return _startupSafetyTask = InitializeSafeStateCoreAsync(project);
        }
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> InitializeSafeStateCoreAsync(TestProject? project)
    {
        BeginStartupSafety();
        _shutdownProject = project;
        var setup = Setup;
        var outputLimitProblems = RegisterStartupOutputLimits(setup);
        var sequences = setup.Stations.Any(station => station.Abschaltsequenz is not null);
        var tasks = setup.Devices.Where(device => !device.IsSimulation).Select(async device =>
            (Device: device, Problem: await InitializeDeviceAsync(device, project, !sequences).ConfigureAwait(false))).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var sequenceResults = sequences ? await Task.WhenAll(setup.Stations.Select(async station =>
            (station.Name, Problems: await RunStationShutdownAsync(station.Name, default, remember: false, coordinateSequences: true).ConfigureAwait(false)))).ConfigureAwait(false) : [];
        var assigned = setup.Stations.SelectMany(station => station.Resources).Select(resource => resource.Device).ToHashSet(StringComparer.Ordinal);
        var unassignedProblems = sequences ? await SafeStateDevicesAsync(results.Where(result => !assigned.Contains(result.Device.Id))
            .Select(result => (result.Device, result.Device.Id)), default).ConfigureAwait(false) : [];
        lock (_gate)
        {
            _startupProblems.Clear();
            _startupAcknowledgements.Clear();
            foreach (var station in setup.Stations)
                _startupProblems[station.Name] = results.Where(result => result.Problem is not null &&
                    (!assigned.Contains(result.Device.Id) || station.Resources.Any(resource => resource.Device == result.Device.Id)))
                    .Select(result => result.Problem!).Concat(sequenceResults.Where(result => result.Name == station.Name).SelectMany(result => result.Problems)).Concat(unassignedProblems).Concat(outputLimitProblems).ToArray();
            _startupPending = false;
            _startupChecked = true;
            RefreshHardwareWatchdogSafetyBlock();
            return new Dictionary<string, IReadOnlyList<string>>(_startupProblems);
        }
    }

    private IReadOnlyList<string> RegisterStartupOutputLimits(StationSetup setup)
    {
        try
        {
            // A safe-state map can itself energize an output before the first registry exists.
            Pool.RegisterOutputLimits(setup);
            return [];
        }
        catch (StationSetupException ex)
        {
            // Invalid limits must be reported, but must not prevent the physical shutdown attempts.
            return ["Startabschaltung: Einschaltdauer-Konfiguration ungültig – " + ex.Message];
        }
    }

    private async Task<string?> InitializeDeviceAsync(DeviceConfig device, TestProject? project, bool applySafe = true)
    {
        var budget = SafeStateBudget;
        var deadline = new CancellationTokenSource(budget);
        var work = Pool.InitializeSafeDevice(device, project, deadline, applySafe);
        Exception? failure;
        try { failure = await work.WaitAsync(budget).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            _ = ObserveLateSafeStateAsync(device.Name, work);
            return $"{device.Name}: Startabschaltung nicht bestätigt – Zeitlimit ({budget.TotalSeconds:0.#} s).";
        }
        if (failure is null) return null;
        return $"{device.Name}: Startabschaltung nicht bestätigt – {failure.Message}";
    }
}

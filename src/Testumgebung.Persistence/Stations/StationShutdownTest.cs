using Testumgebung.Contracts;
using Testumgebung.Instruments;

namespace Testumgebung.Persistence.Stations;

public sealed record ShutdownTestReport(DateTimeOffset Time, bool EmergencyMode, IReadOnlyList<ShutdownStepResult> Steps)
{
    public bool Success => Steps.All(result => result.Status == ShutdownStepStatus.Bestaetigt);
}

public sealed partial class StationCoordinator
{
    public string? ShutdownTestRefusal(string station)
    {
        lock (_gate)
        {
            if (EmergencyBlocked || _startupPending || LoadError is not null) return "Sicherheits- oder Konfigurationssperre aktiv.";
            if (_setup.Station(station)?.Abschaltsequenz is null) return "Keine gespeicherte Abschaltsequenz.";
            if (_running.ContainsKey(station) || _shutdownStations.Count > 0) return "Prüfung oder Abschaltung läuft.";
            if (StartupProblems(station).Count > 0) return "Abschaltabweichung nicht quittiert.";
            if (Pool.PendingShutdown(_setup, station) is { } pending) return pending;
            if ((_setup.Station(station)?.Resources ?? []).Select(resource => _setup.Device(resource.Device))
                .OfType<DeviceConfig>().Any(device => (device.Shared || !device.IsSimulation) && UsedElsewhere(_setup, station, device.Id)))
                return "Gemeinsames Gerät wird von einem laufenden Prüfplatz genutzt.";
            return null;
        }
    }

    public bool ShutdownTestUsesRealDevices(string station)
        => (Setup.Station(station)?.Resources ?? []).Any(resource => Setup.Device(resource.Device)?.IsSimulation == false);

    public async Task<ShutdownTestReport> TestShutdownAsync(string station, TestProject project, bool emergencyMode,
        bool realOutputsConfirmed, Action<StationSetup>? persist = null)
    {
        StationSetup setup;
        StationConfig config;
        long generation;
        string testedFingerprint;
        lock (_gate)
        {
            if (ShutdownTestRefusal(station) is { } refusal) throw new InvalidOperationException(refusal);
            if (ShutdownTestUsesRealDevices(station) && !realOutputsConfirmed) throw new InvalidOperationException("Reale Ausgänge müssen ausdrücklich bestätigt werden.");
            setup = _setup;
            config = setup.Station(station)!;
            config.Abschaltsequenz!.Validate(setup, config);
            foreach (var step in config.Abschaltsequenz.Schritte)
                if (ShutdownSequenceEditorValidation.StepError(setup, config, step, project) is { } error) throw new StationSetupException(error);
            testedFingerprint = ShutdownSequenceEditorValidation.Fingerprint(setup, config, project);
            generation = EmergencyGeneration;
            _shutdownStations[station] = 1;
        }
        try
        {
            var report = await Task.Run(() => RunShutdownTest(setup, config, project, emergencyMode, generation)).ConfigureAwait(false);
            if (report.Success && generation == EmergencyGeneration && !EmergencyBlocked)
                MarkShutdownTested(setup, config, project, generation, testedFingerprint, persist);
            return report;
        }
        finally
        {
            lock (_gate) EndStationShutdown(station);
            SafetyChanged?.Invoke(station);
        }
    }

    private ShutdownTestReport RunShutdownTest(StationSetup setup, StationConfig config, TestProject project, bool emergencyMode, long generation)
    {
        var sequence = config.Abschaltsequenz!;
        var steps = sequence.Schritte.ToList();
        if (sequence.AbschliessendAlleGeraete)
        {
            var group = steps.Select(step => step.Gruppe).DefaultIfEmpty(-1).Max();
            if (group == int.MaxValue) throw new StationSetupException("Gruppennummer zu groß für Sicherheitsnetz.");
            steps.AddRange(config.Resources.Select(resource => resource.Device).Distinct().Select(id => new ShutdownStep
            { Art = ShutdownStepKind.GeraetSicher, Geraet = id, Gruppe = group + 1, Zeitbudget = setup.Sicherheit.Notabschaltung.JeGeraet, Name = "Sicherheitsnetz " + id }));
        }
        void CheckAccess()
        {
            if (generation != EmergencyGeneration || EmergencyBlocked) throw new EmergencyStopException("Probelauf durch PC-Notabschaltung unterbrochen.");
        }
        var runner = new ShutdownSequenceRunner((step, token, measured) =>
        {
            CheckAccess();
            return ExecuteShutdownStep(setup, config, step, token, measured, CheckAccess, project);
        });
        var results = runner.Run(config.Name, new() { Schritte = steps }, emergencyMode,
            totalBudget: TimeSpan.FromSeconds(ShutdownSequenceEditorValidation.WorstSeconds(sequence, setup.Sicherheit.Notabschaltung.JeGeraet) + 0.1));
        return new(DateTimeOffset.UtcNow, emergencyMode, results);
    }

    private void MarkShutdownTested(StationSetup setup, StationConfig config, TestProject project, long generation, string testedFingerprint, Action<StationSetup>? persist)
    {
        lock (_gate)
        {
            if (generation != EmergencyGeneration || EmergencyBlocked) throw new EmergencyStopException("Probelauf durch PC-Notabschaltung unterbrochen.");
            if (ShutdownSequenceEditorValidation.Fingerprint(setup, config, project) != testedFingerprint)
                throw new StationSetupException("Konfiguration während des Probelaufs geändert. Erneut testen.");
            var old = config.AbschaltsequenzTestHash;
            config.AbschaltsequenzTestHash = testedFingerprint;
            try { persist?.Invoke(setup); }
            catch { config.AbschaltsequenzTestHash = old; throw; }
        }
    }
}

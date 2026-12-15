using Testumgebung.Contracts;
using Testumgebung.Instruments;
using Testumgebung.Persistence.Stations;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class ShellViewModel
{
    private HardwareHeartbeat? _hardwareHeartbeat;
    private int _heartbeatShutdown;
    private bool _heartbeatInitialized;

    private void ConnectHardwareWatchdog()
    {
        Coordinator.HardwareWatchdogRefusal = () => Volatile.Read(ref _hardwareHeartbeat)?.Ready == true
            ? null : "Hardware-Watchdog: Sicherheitskette nicht bereit oder Herzschlag nicht bestätigt.";
        Coordinator.BeforeSetupReplace = StopHeartbeatBeforeSetupReplace;
        Emergency.StopHardwareHeartbeat = () => Volatile.Read(ref _hardwareHeartbeat)?.Stop();
        Coordinator.StartupAcknowledged += message => _ui.Post(() => { if (_heartbeatInitialized) _ = InitializeHardwareWatchdogAsync(); });
        Coordinator.SetupChanged += QueueHardwareWatchdogInitialization;
        Coordinator.SetupReplaceFailed += QueueHardwareWatchdogInitialization;
        Emergency.Changed += () => _ui.Post(() =>
        {
            if (_heartbeatInitialized && !Emergency.IsActive) _ = InitializeHardwareWatchdogAsync();
        });
    }

    private void QueueHardwareWatchdogInitialization()
        => _ui.Post(() => { if (_heartbeatInitialized) _ = InitializeHardwareWatchdogAsync(); });

    private void StopHeartbeatBeforeSetupReplace()
    {
        try { Volatile.Read(ref _hardwareHeartbeat)?.Stop(); }
        catch (TimeoutException ex)
        {
            ReportHeartbeatFailure(ex.Message);
            throw new InvalidOperationException("Konfigurationswechsel gesperrt: " + ex.Message, ex);
        }
    }

    /// <summary>Called after the physical startup shutdown; never grants readiness before a completed self-test.</summary>
    public async Task InitializeHardwareWatchdogAsync()
    {
        _heartbeatInitialized = true;
        var setup = Coordinator.Setup;
        var options = setup.Sicherheit.HardwareWatchdog;
        if (!CanInitializeHardwareWatchdog(options) || !CanReplaceHardwareHeartbeat()) return;
        var heartbeat = new HardwareHeartbeat(options, () => BindHeartbeat(setup, options),
            () => _watchdog?.IsHealthy(TimeSpan.FromSeconds(Coordinator.EmergencySettings.OberflaecheOhneAntwort)) == true
                && !Emergency.IsActive && !Coordinator.EmergencyBlocked && !Coordinator.HardwareWatchdogSafetyBlocked,
            ReportHeartbeatFailure,
            message => Audit(Environment.UserName, "Hardware-Watchdog Selbsttest", message));
        Volatile.Write(ref _hardwareHeartbeat, heartbeat);
        try
        {
            var deadline = TimeSpan.FromMilliseconds(12000L + 3L * Math.Max(options.Abfallzeit, options.Halbperiode * 2));
            await heartbeat.Start().WaitAsync(deadline).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            heartbeat.Fail("Hardware-Watchdog: Start/Selbsttest nicht rechtzeitig bestätigt.");
        }
    }

    private bool CanInitializeHardwareWatchdog(HardwareWatchdogOptions options)
        => options.Aktiv && Volatile.Read(ref _heartbeatShutdown) == 0 && !Emergency.IsActive
            && !Coordinator.HardwareWatchdogSafetyBlocked && Coordinator.RunningStations.Count == 0;

    private bool CanReplaceHardwareHeartbeat()
    {
        var previous = Volatile.Read(ref _hardwareHeartbeat);
        if (previous?.Ready == true) return false;
        if (previous is null || previous.Finished) return true;
        // A previously stopped native operation must finish before another thread can generate edges.
        if (!previous.StartupPending) ReportHeartbeatFailure("Vorheriger Herzschlagzugriff noch nicht beendet.");
        return false;
    }

    private HardwareHeartbeatIo BindHeartbeat(StationSetup setup, HardwareWatchdogOptions options)
    {
        options.Validate(setup);
        var endpoints = options.Herzschlag.Concat(options.Rueckmeldung is { } input ? [input] : Array.Empty<HardwareWatchdogChannel>());
        var devices = endpoints.Select(endpoint => endpoint.Geraet).Distinct().ToDictionary(id => id,
            id => Coordinator.Pool.Get(setup, "", id) as IInstrumentDriver
                ?? throw new InvalidOperationException($"Hardware-Watchdog: Gerät {id} ist kein Instrument."));
        options.ValidateChannels(id => devices[id].Channels);
        var outputs = options.Herzschlag.Select(endpoint => (Action<bool>)(level =>
            devices[endpoint.Geraet].WriteAsync(endpoint.Kanal, level ? 1 : 0, CancellationToken.None).GetAwaiter().GetResult())).ToArray();
        Func<bool>? feedback = options.Rueckmeldung is { } single
            ? () => ReadHeartbeatFeedback(devices[single.Geraet], single.Kanal) : null;
        return new(outputs, feedback);
    }

    private static bool ReadHeartbeatFeedback(IInstrumentDriver driver, string channel)
        => driver.ReadAsync(channel, CancellationToken.None).GetAwaiter().GetResult() switch
        {
            0 => false, 1 => true, _ => throw new InvalidOperationException("Hardware-Watchdog: Rückmeldung ist kein digitaler Pegel.")
        };

    private void ReportHeartbeatFailure(string message)
    {
        Emergency.LogSafetyError(new InvalidOperationException(message));
        if (Volatile.Read(ref _heartbeatShutdown) == 0 && !Emergency.IsActive)
            Emergency.Trigger(new(EmergencyTrigger.Watchdog, DateTimeOffset.UtcNow, null, message));
    }

    public void StopHardwareWatchdog()
    {
        RequestHardwareWatchdogStop();
        try { Volatile.Read(ref _hardwareHeartbeat)?.Stop(); }
        catch (Exception ex) { Emergency.LogSafetyError(ex); }
    }

    public void RequestHardwareWatchdogStop()
    {
        Interlocked.Exchange(ref _heartbeatShutdown, 1);
        Volatile.Read(ref _hardwareHeartbeat)?.RequestStop();
    }
}

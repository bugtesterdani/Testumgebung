using Testumgebung.Instruments;

namespace Testumgebung.Persistence.Stations;

public sealed record HardwareWatchdogChannel(string Geraet = "", string Kanal = "");

/// <summary>Optional PC-wide hardware heartbeat; disabled configurations do not access hardware.</summary>
public sealed record HardwareWatchdogOptions
{
    public bool Aktiv { get; init; }
    public List<HardwareWatchdogChannel> Herzschlag { get; init; } = [];
    public int Halbperiode { get; init; } = 250;
    public HardwareWatchdogChannel? Rueckmeldung { get; init; }
    public bool BereitPegel { get; init; } = true;
    public bool Selbsttest { get; init; } = true;
    public int Abfallzeit { get; init; } = 1000;

    public void Validate(StationSetup setup)
    {
        if (!Aktiv) return;
        if (Halbperiode is < 20 or > 5000 || Abfallzeit is < 20 or > 60000)
            throw new ArgumentException("Hardware-Watchdog: Halbperiode 20–5000 ms, Abfallzeit 20–60000 ms.");
        if (Herzschlag is not { Count: > 0 })
            throw new ArgumentException("Hardware-Watchdog: mindestens einen Herzschlag-Ausgang konfigurieren.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var channel in Herzschlag)
            ValidateHeartbeat(setup, channel, seen);
        if (Rueckmeldung is { } feedback)
        {
            ValidateEndpoint(setup, feedback);
            if (seen.Contains(PhysicalKey(setup, feedback)))
                throw new ArgumentException("Hardware-Watchdog: Rückmeldung und Herzschlag müssen getrennte Kanäle sein.");
        }
    }

    private static void ValidateHeartbeat(StationSetup setup, HardwareWatchdogChannel channel, HashSet<string> seen)
    {
        var device = ValidateEndpoint(setup, channel);
        var key = PhysicalKey(device, channel.Kanal);
        if (!seen.Add(key) || setup.Stations.SelectMany(station => station.Resources)
            .Any(resource => setup.Device(resource.Device) is not null && PhysicalKey(setup, new(resource.Device, resource.Channel)) == key))
            throw new ArgumentException($"Hardware-Watchdog: {channel.Geraet}/{channel.Kanal} muss exklusiv reserviert sein.");
        if (SafeOutputAlias(setup, key) is { } alias)
            throw new ArgumentException($"Hardware-Watchdog: {channel.Kanal} darf nicht unter Sichere Ausgänge des Geräts {alias.Id} stehen.");
    }

    private static DeviceConfig ValidateEndpoint(StationSetup setup, HardwareWatchdogChannel channel)
    {
        if (setup.Device(channel.Geraet) is not { IsSimulation: false } device || string.IsNullOrWhiteSpace(channel.Kanal))
            throw new ArgumentException("Hardware-Watchdog: gültiges digitales Gerät und Kanal angeben.");
        if (device.Adapter is not (DaqmxDevice.AdapterName or InstrumentCatalog.DaqmxReplica or DaqModels.LabJack or DaqModels.RedLab or DaqModels.Simulation))
            throw new ArgumentException("Hardware-Watchdog: nur digitale DAQ-Kanäle werden unterstützt.");
        return device;
    }

    // A physical device can be configured under several IDs, including overlapping DAQmx device lists.
    private static DeviceConfig? SafeOutputAlias(StationSetup setup, string key)
    {
        foreach (var device in setup.Devices)
            if (new InstrumentOptions(device.Options).Map("Sichere Ausgänge").Keys.Any(channel => PhysicalKey(device, channel) == key))
                return device;
        return null;
    }

    private static string PhysicalKey(StationSetup setup, HardwareWatchdogChannel channel)
        => PhysicalKey(setup.Device(channel.Geraet)!, channel.Kanal);

    private static string PhysicalKey(DeviceConfig device, string channel)
        => device.Adapter is DaqmxDevice.AdapterName or InstrumentCatalog.DaqmxReplica
            ? $"{device.Adapter}|{channel}".ToUpperInvariant()
            : $"{device.Adapter}|{device.Resource?.Trim()}|{channel}".ToUpperInvariant();

    public void ValidateChannels(Func<string, IReadOnlyList<InstrumentChannel>?> channels)
    {
        if (!Aktiv) return;
        foreach (var output in Herzschlag) RequireChannel(channels(output.Geraet), output, ChannelAccess.Write);
        if (Rueckmeldung is { } feedback) RequireChannel(channels(feedback.Geraet), feedback, ChannelAccess.Read);
    }

    private static void RequireChannel(IReadOnlyList<InstrumentChannel>? channels, HardwareWatchdogChannel endpoint, ChannelAccess access)
    {
        if (channels?.Any(channel => channel.Name.Equals(endpoint.Kanal, StringComparison.OrdinalIgnoreCase)
            && channel.Unit == "bool" && channel.Access.HasFlag(access)) != true)
            throw new ArgumentException($"Hardware-Watchdog: {endpoint.Geraet}/{endpoint.Kanal} ist kein bestätigter digitaler {access}-Kanal.");
    }
}

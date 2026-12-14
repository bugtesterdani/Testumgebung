using System.Security.Cryptography;
using System.Text.Json;
using Testumgebung.Instruments;

namespace Testumgebung.Persistence.Stations;

public static class ShutdownSequenceEditorValidation
{
    public static string Fingerprint(StationSetup setup, StationConfig station, TestProject project)
    {
        var devices = station.Resources.Select(resource => setup.Device(resource.Device)).Distinct().ToArray();
        var configuration = new { station.Abschaltsequenz, station.Resources, Devices = devices, setup.Sicherheit.Notabschaltung };
        var profiles = devices.OfType<DeviceConfig>().Where(device => device.Adapter.StartsWith(CustomDeviceProfile.Prefix, StringComparison.Ordinal))
            .Select(device => new { device.Adapter, Signature = ProjectInstruments.Profile(project, device.Adapter)?.Signature() }).Distinct().ToArray();
        // Keep existing test identities for stations which do not use custom profiles.
        return profiles.Length == 0 ? Hash(configuration) : Hash(new { configuration, profiles });
    }

    private static string Hash<T>(T value)
        => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, StationSetupStore.Json)));

    public static bool NeedsTest(StationSetup setup, StationConfig station, TestProject project)
        => station.Abschaltsequenz is not null && (station.Resources.Any(InvalidOutputLimitDraft) ||
            station.AbschaltsequenzTestHash != Fingerprint(setup, station, project));

    // During editing, an invalid numeric input is represented by NaN until Check rejects it.
    // Do not attempt to serialize that unsaved draft into the shutdown fingerprint.
    private static bool InvalidOutputLimitDraft(ResourceAssignment resource)
        => resource.MaxEinschaltdauer is double seconds && !double.IsFinite(seconds) ||
            resource.EinWenn is double threshold && !double.IsFinite(threshold);

    public static double WorstSeconds(ShutdownSequence sequence, int deviceSeconds)
        => sequence.Schritte.GroupBy(step => step.Gruppe).Sum(group => group.Max(step => step.Zeitbudget))
            + (sequence.AbschliessendAlleGeraete ? deviceSeconds : 0);

    public static string? StepError(StationSetup setup, StationConfig station, ShutdownStep step, TestProject project)
    {
        try { ShutdownSequence.ValidateStep(setup, station, step); }
        catch (StationSetupException ex) { return ex.Message; }
        if (TimingError(step) is { } error) return error;
        return step.Art is ShutdownStepKind.Warten or ShutdownStepKind.GeraetSicher ? null : ChannelError(setup, station, step, project);
    }

    private static string? TimingError(ShutdownStep step)
    {
        if (step.Gruppe == int.MinValue || step.Gruppe == int.MaxValue) return "Ungültige Gruppennummer.";
        if (step.Zeitbudget < 0.1 || step.Art == ShutdownStepKind.WartenBis && step.Intervall < 0.1 ||
            step.Art == ShutdownStepKind.Warten && step.Dauer < 0.1)
            return "Zeiten müssen mindestens 0,1 Sekunden betragen.";
        return null;
    }

    private static string? ChannelError(StationSetup setup, StationConfig station, ShutdownStep step, TestProject project)
    {
        var assignment = station.Resources.First(resource => resource.Name == step.Ressource);
        var device = setup.Device(assignment.Device);
        if (device is null) return "Gerät fehlt.";
        var channel = Channel(device, assignment, project);
        if (channel is null) return "Kanalfähigkeiten nicht verfügbar.";
        var access = step.Art == ShutdownStepKind.Setzen ? ChannelAccess.Write : ChannelAccess.Read;
        if (!channel.Access.HasFlag(access)) return access == ChannelAccess.Write ? "Kanal nicht schreibbar." : "Kanal nicht lesbar.";
        return step.Wert < channel.Min || step.Wert > channel.Max ? $"Wert außerhalb des Kanalbereichs {channel.Min:g} bis {channel.Max:g} {channel.Unit}." : null;
    }

    public static InstrumentChannel? Channel(DeviceConfig device, ResourceAssignment assignment, TestProject project)
    {
        if (!device.IsSimulation) return StationHardware.ChannelsOf(device, project)?.FirstOrDefault(channel =>
            string.Equals(channel.Name, assignment.Channel, StringComparison.OrdinalIgnoreCase));
        var sim = project.Simulation.FirstOrDefault(resource => resource.Name == assignment.Name);
        if (project.SimulationComm.Any(resource => resource.Name == assignment.Name)) return null;
        var output = project.SimulationOutputs.FirstOrDefault(resource => resource.Name == assignment.Name);
        return new(assignment.Channel, sim?.Unit ?? output?.Unit ?? "", sim?.Min ?? output?.Min ?? double.MinValue, sim?.Max ?? output?.Max ?? double.MaxValue, ChannelAccess.ReadWrite, "");
    }
}

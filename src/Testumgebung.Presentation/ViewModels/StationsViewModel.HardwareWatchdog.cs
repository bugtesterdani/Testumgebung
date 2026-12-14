using System.Globalization;
using System.Text.Json;
using Testumgebung.Persistence.Stations;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class StationsViewModel
{
    private HardwareWatchdogOptions HeartbeatSettings => _draft.Sicherheit.HardwareWatchdog;

    public bool HardwareWatchdogActive
    {
        get => HeartbeatSettings.Aktiv;
        set => EditHeartbeat(settings => settings with { Aktiv = value });
    }
    public bool HardwareWatchdogSelfTest
    {
        get => HeartbeatSettings.Selbsttest;
        set => EditHeartbeat(settings => settings with { Selbsttest = value });
    }
    public bool HardwareWatchdogReadyLevel
    {
        get => HeartbeatSettings.BereitPegel;
        set => EditHeartbeat(settings => settings with { BereitPegel = value });
    }
    public string HardwareWatchdogOutputs
    {
        get => string.Join(Environment.NewLine, HeartbeatSettings.Herzschlag.Select(FormatHeartbeatChannel));
        set => EditHeartbeat(settings => settings with { Herzschlag = (value ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(ParseHeartbeatChannel).ToList() });
    }
    public string HardwareWatchdogFeedback
    {
        get => HeartbeatSettings.Rueckmeldung is { } feedback ? FormatHeartbeatChannel(feedback) : "";
        set => EditHeartbeat(settings => settings with { Rueckmeldung = string.IsNullOrWhiteSpace(value) ? null : ParseHeartbeatChannel(value) });
    }
    public string HardwareWatchdogHalfPeriod
    {
        get => HeartbeatSettings.Halbperiode.ToString(CultureInfo.InvariantCulture);
        set => EditHeartbeat(settings => settings with { Halbperiode = ParseHeartbeatTime(value) });
    }
    public string HardwareWatchdogDropTime
    {
        get => HeartbeatSettings.Abfallzeit.ToString(CultureInfo.InvariantCulture);
        set => EditHeartbeat(settings => settings with { Abfallzeit = ParseHeartbeatTime(value) });
    }

    private void EditHeartbeat(Func<HardwareWatchdogOptions, HardwareWatchdogOptions> edit)
    {
        if (!_canManage()) return;
        _draft.Sicherheit.HardwareWatchdog = edit(HeartbeatSettings);
        Edited();
        NotifyHardwareWatchdogSettings();
    }

    private static int ParseHeartbeatTime(string value)
        => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : -1;
    private static string FormatHeartbeatChannel(HardwareWatchdogChannel channel) => $"{channel.Geraet}={channel.Kanal}";
    private static HardwareWatchdogChannel ParseHeartbeatChannel(string value)
    {
        var parts = value.Split('=', 2, StringSplitOptions.TrimEntries);
        return new(parts[0], parts.Length == 2 ? parts[1] : "");
    }

    private void NotifyHardwareWatchdogSettings() => OnPropertiesChanged(nameof(HardwareWatchdogActive),
        nameof(HardwareWatchdogOutputs), nameof(HardwareWatchdogFeedback), nameof(HardwareWatchdogHalfPeriod),
        nameof(HardwareWatchdogReadyLevel), nameof(HardwareWatchdogSelfTest), nameof(HardwareWatchdogDropTime));

    private void AuditHardwareWatchdogChanges(StationSetup before, StationSetup after)
    {
        var oldValue = JsonSerializer.Serialize(before.Sicherheit.HardwareWatchdog);
        var newValue = JsonSerializer.Serialize(after.Sicherheit.HardwareWatchdog);
        if (oldValue != newValue)
            ShutdownAudited?.Invoke(_wearResetUser?.Invoke() ?? Environment.UserName, "Hardware-Watchdog geändert", $"{oldValue} → {newValue}");
    }
}

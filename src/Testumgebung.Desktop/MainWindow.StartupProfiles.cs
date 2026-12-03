using Testumgebung.Instruments;
using Testumgebung.Persistence;

namespace Testumgebung.Desktop;

public partial class MainWindow
{

    private async Task<TestProject> ResolveStartupProjectAsync()
    {
        var fallback = Shell.Editor.Project;
        var required = _coordinator.Setup.Devices.Where(device => !device.IsSimulation && device.Adapter.StartsWith(CustomDeviceProfile.Prefix, StringComparison.Ordinal))
            .Select(device => device.Adapter).ToHashSet(StringComparer.Ordinal);
        if (required.Count == 0) return fallback;
        LifecycleStatus.Text = "Geräteprofile der Produktionsprogramme werden für die Startabschaltung geladen …";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            return await _releases.LoadStartupProfilesAsync(fallback, Shell.Stations.Select(station => station.ProgramStationId), required, _faultLog, deadline.Token)
                .WaitAsync(deadline.Token);
        }
        catch (Exception ex) { _faultLog(ex); return fallback; }
    }
}

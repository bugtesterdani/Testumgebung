using System.ComponentModel;
using System.Windows;
using Testumgebung.Presentation;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop;

public partial class MainWindow
{
    private readonly TimeSpan _abortBudget;
    private readonly Action<int> _exitProcess;
    private readonly Task _startupTask;
    private readonly TaskCompletionSource _forceShutdown = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task StartupSafetyTask => _startupTask;

    private async Task InitializeStartupSafetyAsync()
    {
        try
        {
            await _coordinator.InitializeSafeStateAsync(Shell.Editor.Project);
            var incomplete = _services.Pipeline.Journal?.FindIncomplete().Count ?? 0;
            foreach (var station in Shell.Stations) station.RefreshStartupSafety(incomplete);
            if (!_closing) LifecycleOverlay.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            _ = Task.Run(() => FaultLog.Write(ex));
            // Fail closed; unexpected startup failures cannot enable any station.
            LifecycleStatus.Text = "Startabschaltung nicht abgeschlossen: " + ex.Message;
        }
    }

    private void ForceShutdown(object sender, RoutedEventArgs args) => _forceShutdown.TrySetResult();

    internal bool EmergencyShutdown(Exception? cause = null)
        => RuntimeShutdown.Emergency(() => _coordinator.SafeStateAllAsync(), error => FaultLog.Write(error), cause);

    internal void EndSession()
    {
        RequestAllAborts(Shell.Stations);
        EmergencyShutdown(new InvalidOperationException("Windows-Abmeldung/Herunterfahren: begrenzter Abschaltversuch."));
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_closeReady) { base.OnClosing(e); return; }
        e.Cancel = true;
        if (_closing || !CanClose()) return;
        _closing = true;
        foreach (var station in Shell.Stations) station.BlockForApplicationShutdown();
        LifecycleOverlay.Visibility = Visibility.Visible;
        LifecycleForceButton.Visibility = Visibility.Visible;
        LifecycleForceButton.Focus();
        _clock.Stop();
        _inactivity.Stop();
        var stations = Shell.Stations.ToArray();
        var shutdown = new RuntimeShutdown(
            () => RequestAllAborts(stations),
            () => Task.WhenAll(stations.Select(station => station.WaitForCompletionAsync()).Append(_startupTask)),
            () => _coordinator.SafeStateAllAsync(), CleanupAsync, _abortBudget);
        var result = await shutdown.RunAsync(_forceShutdown.Task, text => { Title = "Testumgebung – " + text; LifecycleStatus.Text = text; });
        LifecycleForceButton.Visibility = Visibility.Collapsed;
        if (result.Problems.Count > 0)
        {
            LifecycleStatus.Text = "Abschluss nicht vollständig bestätigt. Details im Fehlerprotokoll: " + string.Join(" ", result.Problems);
            _ = Task.Run(() => FaultLog.Write(new InvalidOperationException(LifecycleStatusText(result.Problems))));
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
        _closeReady = true;
        Close();
        if (result.Incomplete) _exitProcess(_faultShutdown ? -1 : 0);
    }

    private static string LifecycleStatusText(IReadOnlyList<string> problems) => string.Join(Environment.NewLine, problems);

    private static void RequestAllAborts(IEnumerable<StationViewModel> stations)
    {
        foreach (var station in stations)
            try { station.RequestAbort(); }
            catch (Exception ex) { _ = Task.Run(() => FaultLog.Write(ex)); }
    }

    private async Task CleanupAsync()
    {
        // Start independently; one blocked Dispose must not prevent the remaining cleanup attempts.
        await Task.WhenAll(
            Task.Run(() => _codeRuntime.Dispose()),
            Task.Run(() => _coordinator.Pool.Reset()),
            Task.Run(async () => await SimulatedLabHost.StopAsync()),
            Task.Run(async () => await _services.DisposeAsync()),
            Task.Run(async () => await _releases.DisposeAsync()));
    }
}

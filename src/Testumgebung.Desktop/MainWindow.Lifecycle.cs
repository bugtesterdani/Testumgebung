using System.ComponentModel;
using System.Windows;
using Testumgebung.Presentation;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop;

public partial class MainWindow
{
    private readonly Action<Exception> _faultLog;
    private readonly Action<Exception> _emergencyLog;
    private readonly bool _productionInstance;
    private readonly TimeSpan? _abortBudget;
    private readonly Action<int> _exitProcess;
    private readonly Task _startupTask;
    private readonly TaskCompletionSource _forceShutdown = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task StartupSafetyTask => _startupTask;

    private async Task InitializeStartupSafetyAsync()
    {
        try
        {
            var project = await ResolveStartupProjectAsync();
            await _coordinator.InitializeSafeStateAsync(project);
            if (!_closing) await Shell.InitializeHardwareWatchdogAsync();
            var incomplete = _services.Pipeline.Journal?.FindIncomplete().Count ?? 0;
            foreach (var station in Shell.Stations) station.RefreshStartupSafety(incomplete);
            if (!_closing) { SetWorkspaceEnabled(true); LifecycleOverlay.Visibility = Visibility.Collapsed; }
        }
        catch (Exception ex)
        {
            _faultLog(ex);
            // Fail closed; unexpected startup failures cannot enable any station.
            LifecycleStatus.Text = "Startabschaltung nicht abgeschlossen: " + ex.Message;
        }
    }

    private void ForceShutdown(object sender, RoutedEventArgs args) => _forceShutdown.TrySetResult();

    internal bool EmergencyShutdown(Exception? cause = null)
    {
        Shell.RequestHardwareWatchdogStop();
        return RuntimeShutdown.Emergency(() =>
        {
            if (_coordinator.HardwareWatchdogEnabled) Shell.StopHardwareWatchdog();
            return Task.FromResult(_coordinator.SafeStateAllEmergency(TimeSpan.FromSeconds(2.5)));
        }, _emergencyLog, cause);
    }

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
        Shell.RequestHardwareWatchdogStop();
        ShutdownResult result;
        try { result = await CompleteShutdownAsync(); }
        catch (Exception ex)
        {
            _faultLog(ex);
            RequestAllAborts(Shell.Stations);
            EmergencyShutdown(ex);
            try { await Task.Run(CleanupAsync).WaitAsync(TimeSpan.FromSeconds(Shell.Emergency.SnapshotOptions().GnadenfristProzesse + 1)); }
            catch (Exception cleanupError) { _faultLog(cleanupError); }
            result = new(true, new[] { ex.Message });
        }
        _closeReady = true;
        try { Close(); }
        finally
        {
            if (_productionInstance) Application.Current?.Shutdown(_faultShutdown ? -1 : 0);
            if (_productionInstance || result.Incomplete) _exitProcess(_faultShutdown ? -1 : 0);
        }
    }

    private async Task<ShutdownResult> CompleteShutdownAsync()
    {
        _clock.Stop();
        _inactivity.Stop();
        SetWorkspaceEnabled(false);
        foreach (var station in Shell.Stations) station.BlockForApplicationShutdown();
        LifecycleOverlay.Visibility = Visibility.Visible;
        LifecycleForceButton.Visibility = Visibility.Visible;
        LifecycleForceButton.Focus();
        var stations = Shell.Stations.ToArray();
        if (_coordinator.HardwareWatchdogEnabled) await Task.Run(Shell.StopHardwareWatchdog);
        var shutdown = new RuntimeShutdown(
            () => RequestAllAborts(stations),
            () => Task.WhenAll(stations.Select(station => station.WaitForCompletionAsync()).Append(_startupTask)),
            () => _coordinator.SafeStateAllAsync(), CleanupAsync, _abortBudget, safetyBudget: _coordinator.ShutdownRoundBudget + TimeSpan.FromSeconds(1), settings: Shell.Emergency.SnapshotOptions());
        var result = await shutdown.RunAsync(_forceShutdown.Task, text => { Title = "Testumgebung – " + text; LifecycleStatus.Text = text; });
        LifecycleForceButton.Visibility = Visibility.Collapsed;
        if (result.Problems.Count > 0)
        {
            LifecycleStatus.Text = "Abschluss nicht vollständig bestätigt. Details im Fehlerprotokoll: " + string.Join(" ", result.Problems);
            _faultLog(new InvalidOperationException(LifecycleStatusText(result.Problems)));
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
        return result;
    }

    private static string LifecycleStatusText(IReadOnlyList<string> problems) => string.Join(Environment.NewLine, problems);

    private void SetWorkspaceEnabled(bool enabled)
    {
        foreach (var child in LayoutContent.Children.OfType<FrameworkElement>())
            if (!ReferenceEquals(child, LifecycleOverlay)) child.SetCurrentValue(IsEnabledProperty, enabled);
    }

    private void RequestAllAborts(IEnumerable<StationViewModel> stations)
    {
        foreach (var station in stations)
            try { station.RequestAbort(); }
            catch (Exception ex) { _faultLog(ex); }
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

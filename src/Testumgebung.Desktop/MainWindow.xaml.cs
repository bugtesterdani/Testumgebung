/**
 * @file
 * @brief Verdrahtet Anwendungsstart und Hauptfenster; Prüfablauf und Werkerzustand werden von ViewModels verwaltet.
 */

using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Input;
using System.Windows.Interop;
using Testumgebung.Hardware;
using Testumgebung.Identity;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Persistence.Releases;
using Testumgebung.Presentation.Releases;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Presentation.Settings;
using Testumgebung.Presentation.ViewModels;
using Testumgebung.Workers;

namespace Testumgebung.Desktop;

public partial class MainWindow : Window
{
    private readonly Func<string, MessageBoxButton, MessageBoxImage, MessageBoxResult> _showMessage;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CodeRuntime _codeRuntime;
    private readonly ResultServices _services;
    private readonly ReleaseHub _releases;
    private readonly DispatcherTimer _inactivity = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly StationCoordinator _coordinator;
    private readonly string? _remoteStationId;

    private readonly Testumgebung.Presentation.Releases.ProgramStartupLoader _programStartupLoader;

    public MainWindow() : this(null) { }

    internal MainWindow(MainWindowStartup? startup)
    {
        InitializeComponent();
        _ = new AdaptiveWindowLayout(this, LayoutViewport, LayoutContent);
        _showMessage = startup?.ShowMessage ?? ((text, buttons, icon) => MessageBox.Show(text, "Testumgebung", buttons, icon));
        _faultLog = startup?.LogFault ?? FaultLog.Queue;
        _emergencyLog = startup?.LogFault ?? (error => FaultLog.Write(error));
        _productionInstance = startup is null;
        var (store, services) = LoadResultServices(startup);
        _services = services;
        _codeRuntime = new CodeRuntime(ApplicationOverrides.Runtime(services.Current, new PythonEnvironments().LoadSelection(preserveReference: true)));

        var arguments = startup?.Arguments ?? Environment.GetCommandLineArgs();
        var developmentMode = arguments.Contains("--development", StringComparer.OrdinalIgnoreCase);
        var exampleMode = developmentMode && arguments.Contains("--example-order", StringComparer.OrdinalIgnoreCase);
        var identity = CreateIdentityServices(startup, developmentMode);

        // Release-Pakete und Audit-Log: in der Prüfdatenbank (falls SQL-Datenbank eingestellt), sonst lokal.
        _releases = new ReleaseHub(new ReleaseService(_services.ReleaseStore) { CodeRuntime = _codeRuntime, RequireRuntimeSnapshot = true, ProgramCatalog = _services.ProgramCatalog });
        _services.Applied += () => _ = _releases.RefreshAsync();

        // Prüfplatzkonfiguration des Rechners: %ProgramData%\Testumgebung\pruefplaetze.json (Geräte, Prüfplätze, Zuordnung).
        // Ohne Datei: Vorschlag aus dem Projekt. Beschädigt: Anzeige, kein Prüfplatz startet bis zur Korrektur.
        var stationStore = startup?.StationStore ?? new StationSetupStore(StationSetupStore.DefaultPath);
        var (exampleProject, stationSetup, stationError) = LoadStationSetup(startup, stationStore, exampleMode);
        var wear = CreateWearStore(stationStore, exampleMode);
        var coordinator = _coordinator = new StationCoordinator(stationSetup ?? StationSetup.Default(SampleProjects.AcPruefung()), new ResourceManager(), wear: wear)
        {
            IsSuggestion = stationSetup is null && stationError is null,
            LoadError = stationError,
        };

        coordinator.BeginStartupSafety();
        App.EmergencySafeState = () => Task.FromResult(coordinator.SafeStateAllEmergency(TimeSpan.FromSeconds(2.5)));

        Shell = new ShellViewModel(new WpfUiDispatcher(Dispatcher), CreateFileDialogService(startup), project: exampleProject, codeRuntime: startup?.CodeRuntime ?? _codeRuntime,
            services: _services, settingsStore: store, identity: identity, releases: _releases,
            stations: coordinator, stationStore: exampleMode ? null : stationStore,
            operatorAudio: new Audio.OperatorAudioPlayer(), emergencyLog: _faultLog);
        App.EmergencySafeState = () =>
        {
            Shell.RequestHardwareWatchdogStop();
            if (coordinator.HardwareWatchdogEnabled) Shell.StopHardwareWatchdog();
            return Task.FromResult(coordinator.SafeStateAllEmergency(TimeSpan.FromSeconds(2.5)));
        };
        // A station can start while no operator page has been instantiated. Mark its plot
        // as presentation-managed before any view binds it; headless hosts remain unaffected.
        void TrackStationPlots()
        {
            foreach (var station in Shell.Stations) station.LiveWaveform.SetPresentationVisible(this, false);
        }
        TrackStationPlots();
        Shell.Stations.CollectionChanged += (_, _) => TrackStationPlots();
        Shell.DevelopmentMode = developmentMode;
        var escapeHook = new EscapeKeyHook();
        try { escapeHook.Start(); Shell.StartSafetyWatchdog(escape: escapeHook); }
        catch { escapeHook.Dispose(); throw; }
        _ = new EscapeAbortBehavior(this, () => _closing ? null : Shell.CaptureEscapeAbort());
        Closed += StopSafetyMonitoring;
        Dispatcher.ShutdownStarted += StopSafetyMonitoring;
        void StopSafetyMonitoring(object? sender, EventArgs args)
        {
            Closed -= StopSafetyMonitoring;
            Dispatcher.ShutdownStarted -= StopSafetyMonitoring;
            Shell.StopSafetyWatchdog();
            escapeHook.Dispose();
        }
        _remoteStationId = startup is null && !developmentMode ? RemoteSettingsClient.StationIdFromEnvironment() : null;
        Shell.ReleasesPage?.Sources.ConfigureAuthentication(new SourceCredentialStore(SourceCredentialStore.DefaultFile, new RepositorySecretProtector()));
        ConfigureExampleMode(exampleMode);
        DataContext = Shell;
        Shell.Session.Changed += () => Dispatcher.BeginInvoke(new Action(() => { if (!Shell.Session.IsSigningIn) LocalLoginPassword.Clear(); }));
        _programStartupLoader = new(_releases, Shell.Editor, () => Shell.SelectedStation, () => Shell.Stations.Any(station => station.IsRunning));
        _releases.Changed += () => Dispatcher.BeginInvoke(new Action(() => _ = _programStartupLoader.TryLoadAsync()));
        _ = _releases.RefreshAsync();
        _releases.StartPolling(TimeSpan.FromSeconds(30)); // Freigaben anderer Prüfplätze (gemeinsame Datenbank)

        // Optionale Inaktivitätssperre: Eingaben merken, regelmäßig prüfen. Ein laufender Test wird nie beeinflusst.
        PreviewMouseDown += (_, _) => Shell.NoteActivity();
        PreviewKeyDown += OnWindowKeyDown;
        _inactivity.Tick += async (_, _) =>
        {
            CheckInactivityAndCalibration();
            await PollRemoteSettingsAsync();
        };
        _inactivity.Start();
        // Manuelles Öffnen der Anwendung: offene Runs aus der lokalen Outbox laden und Übertragung fortsetzen (P04).
        _services.Outbox.Start();
        _clock.Tick += (_, _) => UpdateClock();
        _clock.Start();
        UpdateClock();
        _abortBudget = startup?.AbortBudget;
        _exitProcess = startup?.ExitProcess ?? (code => Environment.Exit(code));
        coordinator.StartupAcknowledged += text => _faultLog(new InvalidOperationException(text));
        SetWorkspaceEnabled(false);
        _startupTask = InitializeStartupSafetyAsync();
    }

    /// <summary>Keeps account configuration and provider selection together during startup.</summary>
    private void CheckInactivityAndCalibration()
    {
        Shell.CheckInactivity();
        _services.ObserveCalibration(_coordinator.Setup.Devices);
    }

    private void OnLocalPasswordKey(object sender, System.Windows.Input.KeyEventArgs eventArgs)
    {
        if (eventArgs.Key != System.Windows.Input.Key.Enter || !Shell.LoginCommand.CanExecute(null)) return;
        Shell.LoginCommand.Execute(null); eventArgs.Handled = true;
    }

    private IdentityServices CreateIdentityServices(MainWindowStartup? startup, bool developmentMode)
    {
        // Zugang je Prüfplatz: %ProgramData%\Testumgebung\zugang.json (Entra-App, Rechte je Konto).
        // Entwicklungsmodus muss ausdrücklich beim Start eingeschaltet werden.
        var accessStore = startup?.AccessStore ?? new AccessConfigStore(AccessConfigStore.DefaultPath);
        var access = accessStore.Load();
        IIdentityProvider Provider(AccessConfig? accessConfig) => accessConfig switch
        {
            { UsesEntra: true } => EntraIdentityProviderFactory.Create(accessConfig),
            { UsesLocalPasswords: true } => new LocalPasswordIdentityProvider(accessConfig, () => (Shell?.LoginName ?? "", LocalLoginPassword.Password)),
            _ => new SimulatedIdentityProvider(() => Shell?.LoginName ?? "")
        };
        return new IdentityServices(new SessionService(Provider(access), access, allowDevelopmentMode: developmentMode), accessStore, Provider);
    }

    private static (TestProject? Project, StationSetup? Setup, string? Error) LoadStationSetup(MainWindowStartup? startup, StationSetupStore stationStore, bool exampleMode)
    {
        TestProject? exampleProject = null;
        StationSetup? stationSetup = null;
        string? stationError = null;
        try
        {
            if (exampleMode)
            {
                var example = OrderExample.Load(startup?.ExamplesDirectory ?? System.IO.Path.Combine(AppContext.BaseDirectory, "docs", "beispiele"));
                exampleProject = example.Project;
                stationSetup = example.Setup;
            }
            else stationSetup = stationStore.Load();
        }
        catch (StationSetupException ex)
        {
            stationError = ex.Message;
        }
        return (exampleProject, stationSetup, stationError);
    }

    private static (SettingsStore Store, ResultServices Services) LoadResultServices(MainWindowStartup? startup)
    {
        // Einstellungen: %LOCALAPPDATA%\Testumgebung\einstellungen.json (Geheimnisse per DPAPI geschützt).
        var store = startup?.SettingsStore ?? new SettingsStore(SettingsStore.DefaultPath, new DpapiSecretProtector());
        var settings = store.Load();
        var services = startup?.CreateResultServices is { } createServices ? createServices(settings)
            : new ResultServices(settings, new DatabaseProviderRegistry());

        return (store, services);
    }

    private void ConfigureExampleMode(bool exampleMode)
    {
        if (exampleMode)
        {
            Title = "Testumgebung – Programme A, B, C und D (Simulation / Entwurf)";
            Shell.SelectedStation.UseDraft = true;
            Shell.SelectedStation.Selection.ScanText = "A123";
        }
    }

    public ShellViewModel Shell { get; }


    private void UpdateClock()
        => ClockText.Text = DateTime.Now.ToString("ddd, dd.MM.yyyy   HH:mm", CultureInfo.GetCultureInfo("de-DE"));

    private void ShowLicenses(object sender, RoutedEventArgs eventArgs) => LicenseInformation.Show(this);

    private void ClosePopup(object sender, RoutedEventArgs eventArgs) => UserToggle.IsChecked = false;

    private bool _closeReady;
    private bool _closing;
    private bool _faultShutdown;

    public void CloseAfterFault()
    {
        _faultShutdown = true;
        if (_closing) _forceShutdown.TrySetResult();
        Close();
    }

    private bool CanClose()
    {
        // Alle abbrechbaren Dialoge vor der ersten Änderung am laufenden Prüfablauf.
        if (!_faultShutdown && Shell.Editor.IsDirty)
        {
            var save = _showMessage("Ungespeicherte Änderungen am Projekt speichern?",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (save == MessageBoxResult.Cancel) return false;
            if (save == MessageBoxResult.Yes && !Shell.Editor.Save(Shell.Editor.FilePath)) return false;
        }
        if (!_faultShutdown && Shell.Stations.Any(station => station.IsRunning))
        {
            var answer = _showMessage(
                "Auf mindestens einem Prüfplatz läuft eine Prüfung. Trotzdem beenden?\n\nDer Software-Abbruch ersetzt keine hardwareseitige Abschaltung.",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes)
            {
                return false;
            }
        }
        return true;
    }

    private static FileDialogService CreateFileDialogService(MainWindowStartup? startup) => new(startup?.ExamplesDirectory);

    private ResourceDictionary? _operatorEnglish;

    private void OnOperatorLanguageChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs args)
    {
        if (sender is not System.Windows.Controls.ComboBox { SelectedIndex: 1 })
        {
            if (_operatorEnglish is not null) Resources.MergedDictionaries.Remove(_operatorEnglish);
            return;
        }

        _operatorEnglish ??= new ResourceDictionary
        {
            Source = new Uri("/Testumgebung.Desktop;component/Localization/Operator.en.xaml", UriKind.Relative),
        };
        if (!Resources.MergedDictionaries.Contains(_operatorEnglish)) Resources.MergedDictionaries.Add(_operatorEnglish);
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs args)
    {
        if (_closing)
        {
            // Keep shutdown controls keyboard-accessible while suppressing application help.
            if (args.Key == System.Windows.Input.Key.F1) args.Handled = true;
            return;
        }
        Shell.NoteActivity();
        if (AuraWorkspace.TryHandleAuraKey(args.Key, System.Windows.Input.Keyboard.Modifiers))
        {
            args.Handled = true;
            return;
        }
        if (args.Key != System.Windows.Input.Key.F1) return;
        args.Handled = true;
        ShowContextHelp();
    }

    private void ShowContextHelp()
    {
        var block = (Shell.Editor.SelectedNode?.InlineProperties as StepPropertiesViewModel)?.Block;
        try
        {
            var folder = System.IO.Path.Combine(AppContext.BaseDirectory, "docs", "handbuch");
            var help = ContextHelp.Load(folder, Shell.Page, block);
            new Testumgebung.Desktop.Views.ContextHelpWindow(help) { Owner = this }.ShowDialog();
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            _showMessage("Das mitgelieferte Handbuch konnte nicht geöffnet werden. " + error.Message,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static WearCounterStore CreateWearStore(StationSetupStore store, bool exampleMode)
    {
        return exampleMode ? new() : new(WearCounterStore.PathForStationSetup(store.Path));
    }
}

internal sealed class MainWindowStartup
{
    public SettingsStore? SettingsStore { get; init; }
    public AccessConfigStore? AccessStore { get; init; }
    public StationSetupStore? StationStore { get; init; }
    public TimeSpan? AbortBudget { get; init; }
    public Action<Exception> LogFault { get; init; } = _ => { };
    public Action<int> ExitProcess { get; init; } = _ => { };
    public Testumgebung.Domain.Code.ICodeRuntime? CodeRuntime { get; init; }
    public Func<AppSettings, ResultServices>? CreateResultServices { get; init; }
    public IReadOnlyList<string>? Arguments { get; init; }
    public string? ExamplesDirectory { get; init; }
    public Func<string, MessageBoxButton, MessageBoxImage, MessageBoxResult>? ShowMessage { get; init; }

}

/**
 * @file
 * @brief Verdrahtet Seiten und Prüfplätze und steuert Navigation sowie angemeldete Benutzerrechte.
 */

using System.Collections.ObjectModel;
using Testumgebung.Contracts;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Identity;
using Testumgebung.Presentation.Releases;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Persistence.Stations;

namespace Testumgebung.Presentation.ViewModels;

public enum ShellPage
{
    /// <summary>Werkeransicht: Prüfen.</summary>
    Operator,
    /// <summary>Entwicklung: Ablaufeditor.</summary>
    Editor,
    /// <summary>Entwicklung: Debugger des gewählten Prüfplatzes.</summary>
    Debug,
    /// <summary>Werkeransicht: Protokoll.</summary>
    Protocol,
    /// <summary>Entwicklung: Baustein-Bibliothek (CodeBlocks).</summary>
    Library,
    /// <summary>Entwicklung: Ergebnisdateien, Outbox und Meldungen.</summary>
    Results,
    /// <summary>Entwicklung: Datenbank, MQTT, Ergebnisordner.</summary>
    Settings,
    /// <summary>Releases: Entwurf, Entwicklungsprüfung, Freigabe, Audit-Log (Entwickeln oder Freigeben).</summary>
    Releases,
    /// <summary>Entwicklung: Kurven – Import, Messkurve, Editor, Versionen, Ausgabe.</summary>
    Curves,
    /// <summary>Entwicklung: Prüfplatzkonfiguration – Geräte, Zuordnung, Reservierungen, Zugriffsprotokoll.</summary>
    Stations,
    /// <summary>Entwicklung: Auswahl- und Auftragsablauf je Prüfplatz – Methoden, Kennungsregeln, Simulation.</summary>
    Selection,
    /// <summary>Pilot: Systemprüfung, Konfiguration sichern und wiederherstellen.</summary>
    System,
    /// <summary>Auswertung und Berichte (Entwickeln oder Freigeben).</summary>
    Reports,
    Notifications,
    Access,
    Python,
}

/// <summary>
/// Hauptfenster: Prüfplätze, Werker-/Entwickleransicht innerhalb derselben Anwendung.
/// Anmeldung über <see cref="SessionService"/> (Entra ID über MSAL im Systembrowser oder simuliert); Rechte „Entwickeln“ und „Freigeben“
/// getrennt. Abmelden entfernt die erweiterten Rechte, laufende Tests laufen weiter.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject
{
    private readonly IUiDispatcher _ui;
    private StationViewModel _selectedStation;
    private ShellPage _page = ShellPage.Operator;
    private readonly IdentityServices _identity;
    private string _loginName = "M. Weber";

    public ShellViewModel(IUiDispatcher? ui = null, IFileDialogService? dialogs = null, TestProject? project = null, IClock? clock = null,
        Testumgebung.Domain.Code.ICodeRuntime? codeRuntime = null, Testumgebung.Persistence.Results.ResultPipeline? results = null,
        Settings.ResultServices? services = null, Settings.SettingsStore? settingsStore = null,
        IdentityServices? identity = null, ReleaseHub? releases = null,
        StationCoordinator? stations = null, StationSetupStore? stationStore = null,
        IOperatorAudioPlayer? operatorAudio = null, Action<Exception>? emergencyLog = null)
    {
        var dependencies = ResolveDependencies(ui, identity, results, services, stations, clock);
        results = dependencies.Results;
        _identity = dependencies.Identity;
        Releases = releases;
        _ui = dependencies.Ui;
        var catalog = BlockCatalog.Default;
        var serializer = new ProjectSerializer(catalog);
        Editor = CreateEditor();
        Editor.CodeRuntime = codeRuntime;
        Library = CreateLibrary();
        IResourceManager resources = dependencies.Resources;
        Resources = resources;

        _operatorAudio = operatorAudio;
        _clockForStations = clock;
        _codeRuntime = codeRuntime;
        _results = results;
        _serializer = serializer;
        Coordinator = stations ?? new StationCoordinator(StationSetup.Default(Editor.Project), resources, clock) { IsSuggestion = true };
        Coordinator.StartupAcknowledged += OnStartupAcknowledged;
        InitializeStations();
        _selectedStation = Stations[0];
        Emergency = CreateEmergencyStop(emergencyLog);
        PairedStations = new PairedStationsViewModel(Stations, () => Session.CanDevelop, () => Session.User?.Upn);
        Results = CreateResults();
        Results.Incomplete.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IncompleteRunsHint));
        ReportsPage = CreateReportsPage();
        var pipeline = results;
        CurvesPage = CreateCurvesPage();
        SettingsPage = CreateSettingsPage();
        ReleasesPage = CreateReleasesPage();
        AccessPage = new AccessSettingsViewModel(_identity, () => IsDeveloper);
        ConnectProjectEvents();
        StationsPage = CreateStationsPage(stationStore);
        var accessStore = _identity.Store;
        SystemPage = CreateSystemPage();
        SelectionPage = CreateSelectionPage();
        SelectStationCommand = new RelayCommand(parameter => { if (parameter is StationViewModel station) SelectedStation = station; });
        NavigateCommand = CreateNavigationCommand();
        LoginCommand = new RelayCommand(() => _ = LoginAsync(false), () => !IsSignedIn && !Session.IsSigningIn);
        DevelopmentLoginCommand = new RelayCommand(() => _ = LoginDevelopmentAsync(), () => CanEnableDevelopmentLogin);
        SwitchAccountCommand = new RelayCommand(() => { if (IsLocalPasswordLogin) Logout(); else _ = LoginAsync(true); }, () => !Session.IsSigningIn);
        LogoutCommand = new RelayCommand(() => _ = LogoutAsync(), () => IsSignedIn || Session.IsSigningIn);
        ExecuteSelectedCommand = new RelayCommand(
            () => _ = SelectedStation.Debug.ExecuteTargetedAsync(Editor.SelectedNode!.Id, SelectedStation.CreateTargetedRun),
            () => IsDeveloper && Editor.SelectedNode is { IsSection: false } && SelectedStation.Debug.CanExecuteTargeted);
        StartSimulationCommand = CreateStartSimulationCommand();
        RefreshSimulationVariants();
        Editor.Changed += RefreshSimulationVariants;
        Editor.ProjectReplaced += ResetSimulationVariant;
        void ConnectProjectEvents()
        {
            Session.Changed += () => _ui.Post(RaiseUser);
            Session.Audited += (user, action, details) => Audit(user, action, details);
            Editor.Breakpoints = _selectedStation.Debug.Controller;
            Editor.ProjectReplaced += () => OnPropertiesChanged(nameof(ProjectName), nameof(Version));
            // Werkeransicht: ruhende Prüfplätze zeigen das Layout des geöffneten Projekts sofort.
            Editor.LayoutChanged += () => { foreach (var st in Stations) st.RefreshIdleLayout(); };
            Editor.ProjectReplaced += () => { foreach (var st in Stations) { st.RefreshIdleLayout(); st.RefreshAvailablePrograms(); } };
            Coordinator.SetupChanged += () => _ui.Post(SyncStations);
            // Ohne Konfigurationsdatei folgt der Vorschlag dem geöffneten Projekt.
            Editor.ProjectReplaced += () =>
            {
                if (Coordinator.IsSuggestion && Coordinator.RunningStations.Count == 0)
                {
                    var setup = StationSetup.Default(Editor.Project, Stations.Select(st => st.Name).ToList());
                    setup.Sicherheit = new() { Schleifenwaechter = Coordinator.Setup.Sicherheit.Schleifenwaechter, Schrittlimit = Coordinator.Setup.Sicherheit.Schrittlimit, Notabschaltung = Coordinator.Setup.Sicherheit.Notabschaltung, HardwareWatchdog = Coordinator.Setup.Sicherheit.HardwareWatchdog };
                    Coordinator.Replace(setup);
                }
            };
        }

        RelayCommand CreateNavigationCommand()
        {
            return new RelayCommand(parameter =>
            {
                if (parameter is "Administration") Page = AdministrationPage;
                else if (parameter is ShellPage page) Page = page;
                else if (parameter is string text && Enum.TryParse<ShellPage>(text, out var parsed)) Page = parsed;
            }, parameter => parameter is "Administration" ? AdministrationPage != ShellPage.Operator : Allowed(parameter switch
            {
                ShellPage page => page,
                string text when Enum.TryParse<ShellPage>(text, out var parsed) => parsed,
                _ => ShellPage.Operator,
            }));
        }

        ResultsViewModel CreateResults()
        {
            return new ResultsViewModel(results, _ui, dialogs, () => Session.User?.Upn ?? Environment.UserName);
        }

        CurvesViewModel CreateCurvesPage()
        {
            return new CurvesViewModel(Editor, dialogs, () => Session.User?.Upn ?? "Entwickler", () => pipeline?.Files, _ui);
        }

        SelectionPageViewModel CreateSelectionPage()
        {
            return new SelectionPageViewModel(Coordinator, stationStore, dialogs, () => SelectedStation.AvailableTests(),
                () => Stations.Any(st => st.IsRunning || st.Selection.IsActive), _ui, codeRuntime);

        }

        SettingsViewModel? CreateSettingsPage()
        {
            if (services is not null)
            {
                var page = new SettingsViewModel(services, settingsStore ?? new Settings.SettingsStore(Settings.SettingsStore.DefaultPath, Settings.PlainSecretProtector.Instance), _ui,
                    ValidateStationDisplay, () => Coordinator.Setup.Stations.Select(station => station.Name).ToList(), () => Session.CanDevelop);
                Coordinator.SetupChanged += () => _ui.Post(page.RefreshStationNames);
                services.Applied += () => _ui.Post(Results.SettingsChanged);
                services.Applied += () => _ui.Post(() => ApplyStationDisplay(services.Current));
                ApplyStationDisplay(services.Current);
                return page;
            }
            return null;
        }

        string? ValidateStationDisplay(Settings.AppSettings settings)
        {
            if (!Session.CanManage) return "Zum Ändern der Einstellungen ist das Recht Verwalten erforderlich.";
            var current = services!.Current;
            var changed = settings.ShowPairedStations != current.ShowPairedStations || settings.FirstPairedStation != current.FirstPairedStation
                || settings.SecondPairedStation != current.SecondPairedStation;
            if (changed && (PairedStations.IsBusy || Coordinator.RunningStations.Count > 0 || Stations.Any(station => station.IsRunning || station.Selection.IsActive)))
                return "Die Prüfplatzanzeige kann erst nach Ende aller Prüfungen und Aufträge geändert werden.";
            if (settings.ShowPairedStations && (settings.FirstPairedStation == settings.SecondPairedStation
                || !Stations.Any(station => station.Name == settings.FirstPairedStation) || !Stations.Any(station => station.Name == settings.SecondPairedStation)))
                return "Für die gemeinsame Anzeige zwei verschiedene vorhandene Prüfplätze auswählen.";
            return null;
        }

        void ApplyStationDisplay(Settings.AppSettings settings)
        {
            PairedStations.First = Stations.FirstOrDefault(station => station.Name == settings.FirstPairedStation) ?? Stations.FirstOrDefault();
            PairedStations.Second = Stations.FirstOrDefault(station => station.Name == settings.SecondPairedStation)
                ?? Stations.FirstOrDefault(station => !ReferenceEquals(station, PairedStations.First));
            PairedStations.Enabled = settings.ShowPairedStations;
        }

        ReleasesViewModel? CreateReleasesPage()
        {
            if (releases is null) return null;
            var page = new ReleasesViewModel(releases, Session, Editor, _ui, Stations);
            page.EditorLoaded += () => { if (Session.CanDevelop) Page = ShellPage.Editor; };
            return page;
        }

        EditorViewModel CreateEditor()
        {
            return new EditorViewModel(project ?? SampleProjects.AcPruefung(catalog), catalog, serializer, dialogs);
        }

        LibraryViewModel CreateLibrary()
        {
            return new LibraryViewModel(Editor)
            {
                OpenGroupBlock = block =>
                {
                    Page = ShellPage.Editor;
                    Editor.SelectedNode = Editor.FindNode(block.Block.Body.Id);
                },
            };
        }

        ReportsViewModel CreateReportsPage()
        {
            return new ReportsViewModel(() => results?.Files?.Folder ?? Testumgebung.Persistence.Results.ResultFileStore.DefaultFolder, dialogs, _ui,
                () => services?.Database is { CanQuery: true } db ? db : null,
                station => Coordinator.Setup.Station(station)?.ReferenceCheck?.ReadShifts() ?? []);
        }

        SystemPageViewModel CreateSystemPage()
        {
            var settingsPath = settingsStore?.Path ?? Settings.SettingsStore.DefaultPath;
            return new SystemPageViewModel(
                () => new Pilot.SystemCheckContext
                {
                    Services = services,
                    Coordinator = Coordinator,
                    StationStore = stationStore,
                    AccessStore = accessStore,
                    PythonExecutable = (codeRuntime as Testumgebung.Workers.CodeRuntime)?.Options.PythonExecutable,
                },
                Pilot.ConfigBackup.DefaultSources(settingsPath, accessStore?.Path ?? AccessConfigStore.DefaultPath, stationStore?.Path ?? StationSetupStore.DefaultPath,
                    services is null ? null : Path.Combine(services.ReleaseFolder, "Quellen", "programmquellen.json")),
                dialogs, () => Stations.Any(st => st.IsRunning || st.Selection.IsActive), _ui,
                afterRestore: () =>
                {
                    // Prüfplätze sofort übernehmen; Einstellungen und Zugang nach Neustart.
                    try
                    {
                        if (stationStore?.Load() is { } restored && Coordinator.RunningStations.Count == 0)
                        {
                            Coordinator.Replace(restored);
                            Coordinator.IsSuggestion = false;
                        }
                    }
                    catch (StationSetupException ex)
                    {
                        Coordinator.LoadError = ex.Message;
                    }
                }, pythonRuntime: codeRuntime as Testumgebung.Workers.CodeRuntime,
                canManage: () => Session.CanManage, canUseSource: source => Session.CanDevelop || source.Name is
                    "einstellungen.json" or "pruefplaetze.json" or WearCounterStore.FileName, canDevelop: () => Session.CanDevelop);
        }

        Editor.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.PropertyName != nameof(EditorViewModel.SelectedNode)) return;
            ExecuteSelectedCommand.RaiseCanExecuteChanged();
            SelectedStation.Debug.SelectPatchNode(Editor.SelectedNode is { IsSection: false } node ? node.Id : null);
        };
    }

    private (IUiDispatcher Ui, IdentityServices Identity, Testumgebung.Persistence.Results.ResultPipeline? Results, IResourceManager Resources)
        ResolveDependencies(IUiDispatcher? ui, IdentityServices? identity, Testumgebung.Persistence.Results.ResultPipeline? results,
            Settings.ResultServices? services, StationCoordinator? stations, IClock? clock)
        => (ui ?? SynchronizationContextDispatcher.FromCurrent(), identity ?? IdentityServices.Simulated(() => LoginName),
            results ?? services?.Pipeline, stations?.Resources ?? new ResourceManager(clock ?? SystemClock.Instance));

    private readonly IClock? _clockForStations;
    private readonly Testumgebung.Domain.Code.ICodeRuntime? _codeRuntime;
    private readonly Testumgebung.Persistence.Results.ResultPipeline? _results;
    private readonly ProjectSerializer _serializer;
    private readonly IOperatorAudioPlayer? _operatorAudio;

    /// <summary>Gemeinsamer Zustand aller Prüfplätze (Etappe 9).</summary>
    public StationCoordinator Coordinator { get; }

    private void InitializeStations()
    {
        foreach (var config in Coordinator.Setup.Stations) AddStation(config.Name);
        if (Stations.Count == 0) AddStation(StationSetup.StationName(1));
    }

    private StationViewModel AddStation(string name)
    {
        var station = new StationViewModel(name, () => Editor.Project, Resources, _ui, _serializer, _clockForStations,
            () => Session.User?.Upn ?? "Werker", _codeRuntime, _results, Releases, Coordinator, _operatorAudio, canRecordTrace: () => Session.CanDevelop);
        if (_flightDiagnosisDirectory is not null) station.FlightRecorderDirectory = _flightDiagnosisDirectory;
        station.FlightRecorderCompleted += () => Results?.Document?.RefreshTraceLink();
        station.TraceStarted += entry => Audit(entry.User, "Ablaufaufzeichnung eingeschaltet", $"{station.Name} · {entry.Path}");
        station.DevelopmentRecorded += developmentEvent => Audit(developmentEvent.User, "Entwicklungseingriff: " + developmentEvent.Kind, $"{station.Name} · {developmentEvent.Details}");
        station.Debug.MarkNode = (id, marker) =>
        {
            if (ReferenceEquals(station, SelectedStation) && Editor.FindNode(id) is { } node) node.RunMarker = marker;
        };
        ConnectStationEvents(station);
        Stations.Add(station);
        if (Emergency is { } emergency) station.AttachEmergency(emergency);
        return station;
    }

    private void ConnectStationEvents(StationViewModel station)
    {
        station.PropertyChanged += (_, eventArgs) =>
        {
            RefreshStationAvailability(eventArgs.PropertyName);
            RefreshSelectedStationState(station, eventArgs.PropertyName);
        };
        station.StorageReports.CollectionChanged += (_, _) => Results?.Refresh();
        ConnectStationDebugger(station);
        ConnectStationShutdownEditor(station);
    }

    private void RefreshStationAvailability(string? propertyName)
    {
        if (propertyName == nameof(StationViewModel.IsSimulation)) RaiseEmergencyAvailability();
        if (propertyName is nameof(StationViewModel.CanStart) or nameof(StationViewModel.IsRecording))
            PairedStations?.RaiseRunState();
    }

    private void RefreshSelectedStationState(StationViewModel station, string? propertyName)
    {
        if (propertyName == nameof(StationViewModel.IsRunning)) OpenNavigationVersionCommand?.RaiseCanExecuteChanged();
        if (ReferenceEquals(station, SelectedStation) && propertyName == nameof(StationViewModel.IsRunning))
        {
            ExecuteSelectedCommand?.RaiseCanExecuteChanged();
            StartSimulationCommand?.RaiseCanExecuteChanged();
        }
        if (ReferenceEquals(station, SelectedStation) && propertyName is nameof(StationViewModel.IsRunning)
                or nameof(StationViewModel.RunningVersionText) or nameof(StationViewModel.ReleasedVersionText))
            OnPropertyChanged(nameof(ActiveSoftwareText));
    }

    private void ConnectStationShutdownEditor(StationViewModel station)
    {
        station.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.PropertyName is nameof(StationViewModel.IsRunning) or nameof(StationViewModel.StartupBlocked))
                StationsPage?.RefreshShutdownAvailability();
        };
    }

    private void ConnectStationDebugger(StationViewModel station)
    {
        station.Debug.PropertyChanged += (_, eventArgs) =>
        {
            if (ReferenceEquals(station, SelectedStation) &&
                ((eventArgs.PropertyName == nameof(DebugViewModel.IsPaused) && station.Debug.IsPaused)
                || (eventArgs.PropertyName == nameof(DebugViewModel.IsCodePaused) && station.Debug.IsCodePaused)))
                if (!Editor.GraphView || Page != ShellPage.Editor) WorkspaceToolTab = 2;
        };
    }

    /// <summary>Prüfplätze an die (neu gespeicherte) Konfiguration angleichen; laufende Prüfplätze bleiben.</summary>
    private void SyncStations()
    {
        var names = Coordinator.Setup.Stations.Select(station => station.Name).ToList();
        foreach (var gone in Stations.Where(station => !names.Contains(station.Name) && !station.IsRunning).ToList())
            Stations.Remove(gone);
        foreach (var name in names.Where(name => Stations.All(station => station.Name != name)))
            AddStation(name);
        // Reihenfolge wie in der Konfiguration
        for (var index = 0; index < names.Count; index++)
        {
            var at = Stations.ToList().FindIndex(station2 => station2.Name == names[index]);
            if (at >= 0 && at != index && index < Stations.Count) Stations.Move(at, index);
        }
        if (!Stations.Contains(_selectedStation)) SelectedStation = Stations.First();
        Volatile.Write(ref _watchdogStations, Stations.ToArray());
        foreach (var station in Stations)
        {
            station.RaiseStartState();
            station.RefreshReferenceCheck();
        }
    }

    public string AppTitle => "Testumgebung";
    public EditorViewModel Editor { get; }
    private int _workspaceToolTab;
    public int WorkspaceToolTab { get => _workspaceToolTab; set => SetProperty(ref _workspaceToolTab, value); }
    public LibraryViewModel Library { get; }

    /// <summary>Prüfplatzkonfiguration (Etappe 9).</summary>
    public StationsViewModel StationsPage { get; }

    /// <summary>Auswertung und Berichte.</summary>
    public ReportsViewModel ReportsPage { get; }

    /// <summary>Systemprüfung und Konfigurationssicherung (Pilot).</summary>
    public SystemPageViewModel SystemPage { get; }

    /// <summary>Auswahl- und Auftragsablauf (Abschnitt 5).</summary>
    public SelectionPageViewModel SelectionPage { get; }

    /// <summary>Kurven (Etappe 8).</summary>
    public CurvesViewModel CurvesPage { get; }

    /// <summary>Ergebnisdateien, Outbox und Meldungen (Etappe 5).</summary>
    public ResultsViewModel Results { get; }

    /// <summary>Hinweis in der Werkeransicht: unvollständige Prüfläufe nach Absturz/Stromausfall warten auf Entscheidung.</summary>
    public string? IncompleteRunsHint => Results.HasIncomplete
        ? $"{Results.Incomplete.Count} unvollständige(r) Prüflauf/-läufe aus einer früheren Sitzung (Absturz oder Stromausfall). Entwickler/Administrator: unter „Ergebnisse“ als abgebrochen speichern oder verwerfen."
        : null;

    /// <summary>Einstellungen (nur wenn die Anwendung Speicherdienste bereitstellt).</summary>
    public SettingsViewModel? SettingsPage { get; }

    public bool HasSettings => SettingsPage is not null;

    /// <summary>Release-Verwaltung (nur mit Release-Ablage).</summary>
    public ReleaseHub? Releases { get; }

    public ReleasesViewModel? ReleasesPage { get; }

    public bool HasReleases => ReleasesPage is not null;

    /// <summary>Menüpunkt „Releases“ für Entwickeln oder Freigeben.</summary>
    public bool ShowReleasesNav => HasReleases && (Session.CanDevelop || Session.CanRelease);

    /// <summary>Auswertung: Entwickeln oder Freigeben (Qualitätssicht).</summary>
    public bool CanSeeReports => Session.CanDevelop || Session.CanRelease;

    public SessionService Session => _identity.Session;

    /// <summary>Zugang (Entra-App, Rechte je Konto) – Teil der Einstellungen.</summary>
    public AccessSettingsViewModel AccessPage { get; }

    public IdentityServices Identity => _identity;
    public IResourceManager Resources { get; }
    public ObservableCollection<StationViewModel> Stations { get; } = [];
    public PairedStationsViewModel PairedStations { get; }

    public RelayCommand SelectStationCommand { get; }
    public RelayCommand NavigateCommand { get; }
    public RelayCommand LoginCommand { get; }
    public RelayCommand DevelopmentLoginCommand { get; }
    public bool CanEnableDevelopmentLogin => Session.CanEnableDevelopmentMode;
    public RelayCommand LogoutCommand { get; }
    public RelayCommand SwitchAccountCommand { get; }
    public RelayCommand ExecuteSelectedCommand { get; }
    public RelayCommand StartSimulationCommand { get; }

    private string? _simulationVariant;
    public IReadOnlyList<string> SimulationVariants { get; private set; } = [];
    public bool HasSimulationVariants => SimulationVariants.Count > 0;

    public string? SimulationVariant
    {
        get => _simulationVariant;
        set
        {
            if (SetProperty(ref _simulationVariant, value)) StartSimulationCommand.RaiseCanExecuteChanged();
        }
    }

    private RelayCommand CreateStartSimulationCommand() => new(() =>
    {
        if (!SelectedStation.CanStart) return;
        _ = SelectedStation.StartSimulationAsync(SimulationVariant);
        Page = ShellPage.Editor;
    }, () => IsDeveloper && SelectedStation.CanStart && !SelectedStation.Selection.IsActive
        && (!HasSimulationVariants || SimulationVariants.Contains(SimulationVariant)));

    private void ResetSimulationVariant()
    {
        SimulationVariant = null;
        RefreshSimulationVariants();
    }

    private void RefreshSimulationVariants()
    {
        var variants = Editor.Project.LimitSets.Keys.ToArray();
        if (SimulationVariants.SequenceEqual(variants)) return;
        SimulationVariants = variants;
        if (!SimulationVariants.Contains(SimulationVariant)) SimulationVariant = null;
        OnPropertiesChanged(nameof(SimulationVariants), nameof(HasSimulationVariants));
        StartSimulationCommand.RaiseCanExecuteChanged();
    }

    public string ProjectName => Editor.ProjectName;
    public string Version => Editor.Version;

    public StationViewModel SelectedStation
    {
        get => _selectedStation;
        set
        {
            if (value is null || ReferenceEquals(value, _selectedStation)) return;
            foreach (var node in Editor.AllNodes()) node.RunMarker = RunMarker.None;
            _selectedStation = value;
            Editor.Breakpoints = value.Debug.Controller;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ActiveSoftwareText));
            ExecuteSelectedCommand.RaiseCanExecuteChanged();
            StartSimulationCommand.RaiseCanExecuteChanged();
            if (value.Debug.IsPaused) WorkspaceToolTab = 2;
        }
    }

    public ShellPage Page
    {
        get => _page;
        set
        {
            if (!Allowed(value)) return;
            if (SetProperty(ref _page, value)) OnPropertyChanged(nameof(ViewTitle));
        }
    }

    /// <summary>Recht „Entwickeln“ der angemeldeten, bestätigten Person.</summary>
    public bool IsDeveloper => Session.CanDevelop;

    public bool CanManage => Session.CanManage;

    public RemoteSettingsReport ReportRemoteSettings(Settings.AppSettings current)
        => new(Settings.RemoteStationConfiguration.Read(current), RemoteStationNames());

    public string? ApplyRemoteSettings(RemoteSettingsChange change)
    {
        if (PairedStations.IsBusy || Coordinator.RunningStations.Count != 0
            || Stations.Any(station => station.IsRunning || station.Selection.IsActive)) return null;
        return SettingsPage?.ApplyRemoteSettings(change, RemoteStationNames());
    }

    private string[] RemoteStationNames() => Coordinator.Setup.Stations.Select(station => station.Name).ToArray();
    public bool ShowAccessNav => IsDeveloper && HasSettings;

    /// <summary>Recht „Freigeben“.</summary>
    public bool CanRelease => Session.CanRelease;

    public bool IsSignedIn => Session.IsSignedIn;
    public bool IsSigningIn => Session.IsSigningIn;
    public string? LoginError => Session.LastError;
    public bool IsLocalPasswordLogin => Session.Provider is LocalPasswordIdentityProvider;
    public bool ShowsLoginName => IsSimulatedLogin || IsLocalPasswordLogin;
    public string LoginExplanation => IsLocalPasswordLogin ? "Lokaler Übergangszugang: Benutzername und Passwort eingeben." : "Simulierte Entwicklung: keine Passwortprüfung.";
    public string AccountSwitchLabel => IsLocalPasswordLogin ? "Konto wechseln" : "Firmenkonto wechseln";
    public bool IsSimulatedLogin => Session.Provider is SimulatedIdentityProvider;
    public string UserText => Session.User?.DisplayName ?? (Session.IsSigningIn ? "Anmeldung läuft …" : "Anmelden");
    public string UserDetail => Session.User is { } userIdentity ? $"{userIdentity.Upn} · {SessionService.RightsText(Session.Rights)}{(userIdentity.IsConfirmed ? "" : IsLocalPasswordLogin ? " · lokaler Passwortzugang" : " · simuliert")}" : "";
    public string ViewTitle => Page switch
    {
        ShellPage.Operator or ShellPage.Protocol => "WERKERANSICHT",
        ShellPage.Stations or ShellPage.Settings or ShellPage.Notifications or ShellPage.System when !IsDeveloper => "VERWALTUNGSANSICHT",
        _ => "ENTWICKLERANSICHT",
    };

    /// <summary>Kopfzeile „Aktive Prüfsoftware“.</summary>
    public string ActiveSoftwareText => SelectedStation.IsRunning ? SelectedStation.RunningVersionText
        : HasReleases ? SelectedStation.ReleasedVersionText : $"v{Editor.Version} (Editor)";

    private ShellPage AdministrationPage => new[]
        { ShellPage.Settings, ShellPage.Notifications, ShellPage.Access, ShellPage.Python, ShellPage.System }
        .FirstOrDefault(Allowed);

    private bool Allowed(ShellPage page) => page switch
    {
        ShellPage.Operator or ShellPage.Protocol => true,
        ShellPage.Releases => HasReleases && (Session.CanDevelop || Session.CanRelease),
        ShellPage.Stations or ShellPage.System => CanManage,
        ShellPage.Settings or ShellPage.Notifications => CanManage && HasSettings,
        ShellPage.Access => ShowAccessNav,
        ShellPage.Reports => Session.CanDevelop || Session.CanRelease,
        _ => Session.CanDevelop,
    };

    /// <summary>Name für die simulierte Anmeldung.</summary>
    public string LoginName
    {
        get => _loginName;
        set => SetProperty(ref _loginName, value);
    }

    /// <summary>Anmelden (simuliert: sofort). Die Prüfengine läuft unabhängig weiter (A01).</summary>
    public void Login() => _ = LoginAsync(false);

    public async Task LoginDevelopmentAsync()
    {
        if (!CanEnableDevelopmentLogin) return;
        Session.EnableDevelopmentMode();
        await LoginAsync(false).ConfigureAwait(true);
    }

    public async Task LoginAsync(bool selectAccount)
    {
        var ok = await Session.SignInAsync(selectAccount).ConfigureAwait(true);
        if (!ok) return;
        Page = DefaultSignedInPage();
    }

    private ShellPage DefaultSignedInPage()
    {
        if (Session.CanDevelop) return ShellPage.Editor;
        if (Session.CanManage) return ShellPage.Stations;
        return Session.CanRelease && HasReleases ? ShellPage.Releases : ShellPage.Operator;
    }

    /// <summary>Abmelden entfernt erhöhte Rechte; laufende Tests laufen weiter (auch ein pausierter Lauf wird nicht fortgesetzt).</summary>
    public void Logout() => _ = LogoutAsync();

    public async Task LogoutAsync()
    {
        foreach (var station in Stations) { station.UseDraft = false; station.RecordNextRun = false; }
        PairedStations.RecordNextRun = false;
        await Session.SignOutAsync().ConfigureAwait(true);
        if (!Allowed(Page)) Page = ShellPage.Operator;
    }

    /// <summary>Benutzereingabe (Inaktivitätssperre).</summary>
    public void NoteActivity() => Session.NoteActivity();

    /// <summary>Regelmäßig aufrufen; meldet bei eingestellter Inaktivität ab.</summary>
    public void CheckInactivity()
    {
        if (Session.CheckInactivity()) _ui.Post(() => { if (!Allowed(Page)) Page = ShellPage.Operator; });
    }

    private StationsViewModel CreateStationsPage(StationSetupStore? stationStore)
    {
        var page = new StationsViewModel(Coordinator, Editor, stationStore, _ui, () => Stations.Any(st => st.IsRunning),
            () => CanManage ? Session.User?.Upn : null, () => CanManage);
        page.ShutdownAudited += Audit;
        page.ShutdownStationRunning = name => Stations.Any(station => station.Name == name && (station.IsRunning || station.StartupBlocked));
        Emergency.Changed += () => _ui.Post(page.RefreshShutdownAvailability);
        Editor.Changed += RefreshShutdownHints;
        Editor.ProjectReplaced += RefreshShutdownHints;
        return page;
    }

    private void RefreshShutdownHints()
    {
        StationsPage.RefreshShutdownTestHint();
        foreach (var station in Stations) station.RefreshShutdownUntestedHint();
    }

    private void OnStartupAcknowledged(string text)
        => Audit(Session.User?.Upn ?? Environment.UserName, text.Contains(": Abschaltzustand quittiert", StringComparison.Ordinal) ? "Abschaltzustand quittiert" : "Startabschaltung quittiert", text);

    private void Audit(string user, string action, string details)
    {
        if (Releases is null) return;
        _ = Task.Run(async () =>
        {
            try { await Releases.Service.AuditAsync(user, action, details).ConfigureAwait(false); }
            catch (Exception) { /* Audit-Ablage nicht erreichbar: Anzeige über Releases-Seite */ }
        });
    }

    private string? _lastUser;

    /// <summary>
    /// Abmelden (auch durch Inaktivität) während eines pausierten Entwicklungslaufs (Abschnitt 15): der Lauf bleibt pausiert,
    /// wird weder fortgesetzt noch übernimmt er Änderungen; Hinweis am Prüfplatz und Audit-Eintrag.
    /// </summary>
    private void HandlePausedOnSignOut()
    {
        var user = Session.User?.Upn;
        if (_lastUser is { } previous && user is null)
        {
            foreach (var station in Stations.Where(station2 => station2.Debug.IsPaused))
            {
                station.SetHint($"Entwicklungslauf pausiert – {previous} hat sich abgemeldet. Der Lauf wird nicht automatisch fortgesetzt; " +
                          "ein Entwickler setzt ihn fort, oder Werkerabbruch beendet ihn (Exit-Gruppen laufen).");
                Audit(previous, "Abmeldung während Pause", $"{station.Name}: Lauf pausiert an {station.Debug.NodeName}, nicht fortgesetzt");
            }
        }
        _lastUser = user;
    }

    private void RaiseUser()
    {
        foreach (var station in Stations) station.RefreshTraceRights();
        PairedStations.RefreshTraceRights(!string.Equals(_lastUser, Session.User?.Upn, StringComparison.OrdinalIgnoreCase));
        AccessPage.RefreshSession();
        SystemPage.RefreshBackupRights();
        StationsPage.SaveCommand.RaiseCanExecuteChanged();
        StationsPage.RefreshShutdownAvailability();
        HandlePausedOnSignOut();
        if (!Allowed(Page)) Page = ShellPage.Operator;
        OnPropertiesChanged(nameof(IsDeveloper), nameof(CanManage), nameof(ShowAccessNav), nameof(CanRelease), nameof(IsSignedIn), nameof(IsSigningIn), nameof(LoginError),
            nameof(UserText), nameof(UserDetail), nameof(ViewTitle), nameof(IsSimulatedLogin), nameof(IsLocalPasswordLogin), nameof(ShowsLoginName), nameof(LoginExplanation), nameof(AccountSwitchLabel), nameof(ShowReleasesNav), nameof(CanSeeReports), nameof(CanEnableDevelopmentLogin));
        LoginCommand.RaiseCanExecuteChanged();
        DevelopmentLoginCommand.RaiseCanExecuteChanged();
        LogoutCommand.RaiseCanExecuteChanged();
        SwitchAccountCommand.RaiseCanExecuteChanged();
        NavigateCommand.RaiseCanExecuteChanged();
        ExecuteSelectedCommand.RaiseCanExecuteChanged();
        StartSimulationCommand.RaiseCanExecuteChanged();
    }
}


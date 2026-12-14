using System.Collections.ObjectModel;
using System.Text.Json;
using Testumgebung.Contracts;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class StationsViewModel
{
    private ShutdownStepRow? _selectedShutdownStep;
    private bool _shutdownTesting;
    private string? _shutdownTestStatus;
    public ObservableCollection<ShutdownStepRow> ShutdownSteps { get; } = [];
    public ObservableCollection<ShutdownStepResult> ShutdownResults { get; } = [];
    public bool CanEditShutdown => _canManage() && !_shutdownTesting;
    public bool ShutdownEnabled
    {
        get => Station?.Abschaltsequenz is not null;
        set
        {
            if (!CanEditShutdown || Station is not { } station || value == ShutdownEnabled) return;
            station.Abschaltsequenz = value ? new() : null;
            ReloadShutdown(); Edited();
        }
    }
    public bool ShutdownFinalSafety
    {
        get => Station?.Abschaltsequenz?.AbschliessendAlleGeraete ?? true;
        set { if (CanEditShutdown && Station?.Abschaltsequenz is { } sequence) { sequence.AbschliessendAlleGeraete = value; Edited(); } }
    }
    public ShutdownStepRow? SelectedShutdownStep { get => _selectedShutdownStep; set { if (SetProperty(ref _selectedShutdownStep, value)) RefreshShutdownCommands(); } }
    public bool ShutdownEmergencyTest { get; set; }
    public Func<string, bool>? ShutdownStationRunning { get; set; }
    public string? ShutdownTestStatus { get => _shutdownTestStatus; private set => SetProperty(ref _shutdownTestStatus, value); }
    public bool ShutdownNeedsTest => ShutdownEnabled && (ShutdownSteps.Any(row => row.Error is not null) || Station is { } station && ShutdownSequenceEditorValidation.NeedsTest(_draft, station, Project));
    public double ShutdownWorst => Station?.Abschaltsequenz is { } sequence ? ShutdownSequenceEditorValidation.WorstSeconds(sequence, _draft.Sicherheit.Notabschaltung.JeGeraet) : 0;
    public double ShutdownMaximum
    {
        get
        {
            var options = _draft.Sicherheit.Notabschaltung;
            var available = options.Gesamtbudget - 3 * EmergencyStopOptions.PreparationBudgetSeconds;
            return Math.Max(0, Math.Min(available / 2, available - options.GnadenfristProzesse - EmergencyStopOptions.ProcessCleanupReserveSeconds)
                - EmergencyStopOptions.ShutdownRoundReserveSeconds);
        }
    }
    public bool ShutdownBudgetExceeded => ShutdownEnabled && _draft.Sicherheit.Notabschaltung.MinimumShutdownBudget(ShutdownWorst) > _draft.Sicherheit.Notabschaltung.Gesamtbudget;
    public string ShutdownBudgetText => $"Ungünstigster Fall: {ShutdownWorst:0.###} s von höchstens {ShutdownMaximum:0.###} s";
    public bool CanTestShutdown => CanEditShutdown && !IsDirty && SelectedStation is { } station &&
        !(ShutdownStationRunning?.Invoke(station) ?? _anyRunning()) && _coordinator.ShutdownTestRefusal(station) is null;
    public RelayCommand AddShutdownStepCommand { get; private set; } = null!;
    public RelayCommand RemoveShutdownStepCommand { get; private set; } = null!;
    public RelayCommand DuplicateShutdownStepCommand { get; private set; } = null!;
    public RelayCommand MoveShutdownUpCommand { get; private set; } = null!;
    public RelayCommand MoveShutdownDownCommand { get; private set; } = null!;
    public RelayCommand SortShutdownCommand { get; private set; } = null!;
    public RelayCommand ShutdownTemplateCommand { get; private set; } = null!;
    public event Action<string, string, string>? ShutdownAudited;
    public Func<bool>? ConfirmRealShutdownTest { get; set; }
    public RelayCommand TestShutdownCommand { get; private set; } = null!;

    private void InitShutdownCommands()
    {
        AddShutdownStepCommand = new(() => AddShutdown(new() { Art = ShutdownStepKind.Warten, Dauer = 0.1, Zeitbudget = 1 }), () => CanEditShutdown && ShutdownEnabled);
        RemoveShutdownStepCommand = new(RemoveShutdown, () => CanEditShutdown && SelectedShutdownStep is not null);
        DuplicateShutdownStepCommand = new(DuplicateShutdown, () => CanEditShutdown && SelectedShutdownStep is not null);
        MoveShutdownUpCommand = new(() => MoveShutdown(-1), () => CanEditShutdown && ShutdownSteps.IndexOf(SelectedShutdownStep!) > 0);
        MoveShutdownDownCommand = new(() => MoveShutdown(1), () => CanEditShutdown && SelectedShutdownStep is not null && ShutdownSteps.IndexOf(SelectedShutdownStep) < ShutdownSteps.Count - 1);
        SortShutdownCommand = new(SortShutdown, () => CanEditShutdown && ShutdownEnabled);
        ShutdownTemplateCommand = new(ApplyShutdownTemplate, () => CanEditShutdown && Station is not null);
        TestShutdownCommand = new(() => _ = TestShutdownAsync(), () => CanTestShutdown);
    }

    private IReadOnlyList<string> ShutdownTargets(ShutdownStepKind kind)
        => kind == ShutdownStepKind.GeraetSicher
            ? (Station?.Resources ?? []).Select(resource => resource.Device).Distinct().ToArray()
            : (Station?.Resources ?? []).Select(resource => resource.Name).Distinct().ToArray();
    private ShutdownStepRow Row(ShutdownStep step) => new(step, ShutdownTargets, Edited, () => CanEditShutdown);
    private void ReloadShutdown()
    {
        ShutdownSteps.Clear();
        foreach (var step in Station?.Abschaltsequenz?.Schritte ?? []) ShutdownSteps.Add(Row(step));
        SelectedShutdownStep = null;
        ShutdownResults.Clear(); ShutdownTestStatus = null;
        RefreshShutdown();
    }
    private void RefreshShutdown()
    {
        foreach (var row in ShutdownSteps)
        {
            row.Refresh();
            row.Error = Station is { } station ? ShutdownSequenceEditorValidation.StepError(_draft, station, row.Step, Project) : null;
        }
        OnPropertiesChanged(nameof(ShutdownEnabled), nameof(ShutdownFinalSafety), nameof(ShutdownBudgetText), nameof(ShutdownBudgetExceeded),
            nameof(ShutdownNeedsTest), nameof(CanEditShutdown), nameof(CanTestShutdown));
        RefreshShutdownCommands();
    }
    internal void RefreshShutdownTestHint() => OnPropertyChanged(nameof(ShutdownNeedsTest));
    public void RefreshShutdownAvailability() { OnPropertiesChanged(nameof(CanEditShutdown), nameof(CanTestShutdown)); foreach (var row in Rows) row.RaiseAll(); RefreshShutdownCommands(); }
    private void RefreshShutdownCommands()
    {
        foreach (var command in new[] { AddShutdownStepCommand, RemoveShutdownStepCommand, DuplicateShutdownStepCommand, MoveShutdownUpCommand,
            MoveShutdownDownCommand, SortShutdownCommand, ShutdownTemplateCommand, TestShutdownCommand }) command.RaiseCanExecuteChanged();
    }
    private void AddShutdown(ShutdownStep step)
    {
        if (!CanEditShutdown || Station?.Abschaltsequenz is not { } sequence) return;
        sequence.Schritte.Add(step); var row = Row(step); ShutdownSteps.Add(row); SelectedShutdownStep = row; Edited();
    }
    private void RemoveShutdown()
    {
        if (!CanEditShutdown || SelectedShutdownStep is not { } row) return;
        Station!.Abschaltsequenz!.Schritte.Remove(row.Step); ShutdownSteps.Remove(row); SelectedShutdownStep = null; Edited();
    }
    private void DuplicateShutdown()
    {
        if (SelectedShutdownStep is not { Error: null } row) return;
        AddShutdown(JsonSerializer.Deserialize<ShutdownStep>(JsonSerializer.Serialize(row.Step))!);
    }
    private void MoveShutdown(int offset)
    {
        if (!CanEditShutdown || SelectedShutdownStep is not { } row) return;
        var index = ShutdownSteps.IndexOf(row); var target = index + offset;
        if (target < 0 || target >= ShutdownSteps.Count) return;
        ShutdownSteps.Move(index, target); SyncShutdownOrder();
    }
    private void SortShutdown()
    {
        if (!CanEditShutdown) return;
        var sorted = ShutdownSteps.OrderBy(row => row.Step.Gruppe).ToArray();
        ShutdownSteps.Clear(); foreach (var row in sorted) ShutdownSteps.Add(row); SyncShutdownOrder();
    }
    private void SyncShutdownOrder()
    {
        Station!.Abschaltsequenz!.Schritte = ShutdownSteps.Select(row => row.Step).ToList(); Edited();
    }
    private void ApplyShutdownTemplate()
    {
        if (!CanEditShutdown || Station is not { } station) return;
        string Find(params string[] terms) => station.Resources.FirstOrDefault(resource => terms.Any(term => resource.Name.Contains(term, StringComparison.OrdinalIgnoreCase)))?.Name ?? "";
        var sources = station.Resources.Where(resource => resource.Name.Contains("quelle", StringComparison.OrdinalIgnoreCase) || resource.Name.Contains("netzgerät", StringComparison.OrdinalIgnoreCase))
            .Select(resource => resource.Device).Distinct().ToArray();
        station.Abschaltsequenz = new() { Schritte = sources.Select(id => new ShutdownStep { Name = "Quelle aus", Geraet = id, Zeitbudget = 1 }).Concat([
            new() { Name = "Entladung einschalten", Art = ShutdownStepKind.Setzen, Gruppe = 1, Ressource = Find("entlad", "discharge"), Wert = 1, Zeitbudget = 1 },
            new() { Name = "Spannung prüfen", Art = ShutdownStepKind.WartenBis, Gruppe = 2, Ressource = Find("spannung", "voltage"), Bedingung = "<", Wert = 5, Zeitbudget = 2 },
            new() { Name = "Prüfling trennen", Art = ShutdownStepKind.Setzen, Gruppe = 3, Ressource = Find("trenn", "relais", "relay"), Wert = 0, Zeitbudget = 1 }
        ]).ToList() };
        if (sources.Length == 0) station.Abschaltsequenz.Schritte.Insert(0, new() { Name = "Quelle aus – Gerät wählen", Zeitbudget = 1 });
        ReloadShutdown(); Edited();
    }
    private IEnumerable<ConfigIssue> ShutdownIssues()
    {
        foreach (var station in _draft.Stations)
            foreach (var (step, index) in (station.Abschaltsequenz?.Schritte ?? []).Select((step, index) => (step, index)))
                if (ShutdownSequenceEditorValidation.StepError(_draft, station, step, Project) is { } error)
                    yield return new(ConfigSeverity.Error, station.Name, null, $"Abschaltsequenz {station.Name}, Zeile {index + 1}: {error}");
    }
    public async Task TestShutdownAsync()
    {
        if (!CanTestShutdown || SelectedStation is not { } station) return;
        string actor = _wearResetUser?.Invoke() ?? Environment.UserName;
        bool real = _coordinator.ShutdownTestUsesRealDevices(station);
        if (real && ConfirmRealShutdownTest?.Invoke() != true) return;
        if (!CanTestShutdown || SelectedStation != station) return;
        _shutdownTesting = true; ShutdownResults.Clear(); RefreshShutdown();
        try
        {
            var report = await _coordinator.TestShutdownAsync(station, Project, ShutdownEmergencyTest, real, setup => _store?.Save(setup));
            ShowShutdownReport(station, actor, report);
        }
        catch (Exception ex) { ShutdownTestStatus = ex.Message; ShutdownAudited?.Invoke(actor, "Abschaltsequenz-Test fehlgeschlagen", $"{station}; {DateTimeOffset.UtcNow:O}; {ex.Message}"); }
        finally { _shutdownTesting = false; RefreshShutdown(); }
    }
    private void ShowShutdownReport(string station, string actor, ShutdownTestReport report)
    {
        foreach (var item in report.Steps) ShutdownResults.Add(item);
        ShutdownTestStatus = report.Success ? "Abschaltsequenz erfolgreich getestet." : "Abschaltsequenz nicht bestätigt.";
        ShutdownAudited?.Invoke(actor, "Abschaltsequenz getestet", $"{station}; {report.Time:O}; Notfallmodus={report.EmergencyMode}; {ShutdownTestStatus}; " + string.Join("; ", report.Steps));
        if (_draft.Station(station) is { } config) config.AbschaltsequenzTestHash = _coordinator.Setup.Station(station)?.AbschaltsequenzTestHash;
    }
    private void AuditOutputLimitChanges(StationSetup before, StationSetup after)
    {
        static string Snapshot(StationConfig? station) => JsonSerializer.Serialize(station?.Resources
            .Where(resource => resource.MaxEinschaltdauer.HasValue || resource.EinWenn.HasValue)
            .Select(resource => new { resource.Name, resource.Device, resource.Channel, resource.MaxEinschaltdauer, resource.EinWenn })
            .OrderBy(resource => resource.Name).ToArray());
        foreach (var station in before.Stations.Select(station => station.Name).Union(after.Stations.Select(station => station.Name)))
        {
            var oldLimits = Snapshot(before.Station(station));
            var newLimits = Snapshot(after.Station(station));
            if (oldLimits == newLimits || (oldLimits is "null" or "[]") && (newLimits is "null" or "[]")) continue;
            ShutdownAudited?.Invoke(_wearResetUser?.Invoke() ?? Environment.UserName, "Einschaltdauer geändert",
                $"{station}: {oldLimits} → {newLimits}");
        }
    }

    private void AuditShutdownChanges(StationSetup before, StationSetup after)
    {
        foreach (var removed in before.Stations.Where(station => station.Abschaltsequenz is not null && after.Station(station.Name) is null))
            ShutdownAudited?.Invoke(_wearResetUser?.Invoke() ?? Environment.UserName, "Abschaltsequenz entfernt", $"{removed.Name}: Prüfplatz entfernt.");
        foreach (var station in after.Stations)
        {
            var previous = before.Station(station.Name)?.Abschaltsequenz;
            if (JsonSerializer.Serialize(previous) == JsonSerializer.Serialize(station.Abschaltsequenz)) continue;
            ShutdownAudited?.Invoke(_wearResetUser?.Invoke() ?? Environment.UserName, "Abschaltsequenz geändert", $"{station.Name}: {previous?.Schritte.Count ?? 0} → {station.Abschaltsequenz?.Schritte.Count ?? 0} Schritte; " + JsonSerializer.Serialize(station.Abschaltsequenz));
        }
    }
}

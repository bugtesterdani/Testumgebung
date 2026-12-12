using System.Globalization;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation.ViewModels;

public sealed class ShutdownStepRow(ShutdownStep step, Func<ShutdownStepKind, IReadOnlyList<string>> targets, Action changed, Func<bool> canEdit) : ObservableObject
{
    public ShutdownStep Step { get; } = step;
    public static IReadOnlyList<ShutdownStepKind> Kinds { get; } = Enum.GetValues<ShutdownStepKind>();
    public static IReadOnlyList<ShutdownFailureAction> Failures { get; } = Enum.GetValues<ShutdownFailureAction>();
    public static IReadOnlyList<string> Conditions { get; } = ["<", "<=", ">", ">=", "="];
    private IReadOnlyList<string> _targets = targets(step.Art);
    public IReadOnlyList<string> Targets => _targets;
    public bool HasTarget => Art != ShutdownStepKind.Warten;
    public bool HasValue => Art is ShutdownStepKind.Setzen or ShutdownStepKind.Pruefen or ShutdownStepKind.WartenBis;
    public bool HasCondition => Art is ShutdownStepKind.Pruefen or ShutdownStepKind.WartenBis;
    public bool HasInterval => Art == ShutdownStepKind.WartenBis;
    public bool HasDuration => Art == ShutdownStepKind.Warten;
    public string Name { get => Step.Name; set => Change(() => Step.Name = value); }
    public ShutdownStepKind Art { get => Step.Art; set { if (Step.Art != value) Change(() => Step.Art = value); } }
    public ShutdownFailureAction BeiFehler { get => Step.BeiFehler; set => Change(() => Step.BeiFehler = value); }
    public string Target
    {
        get => Art == ShutdownStepKind.GeraetSicher ? Step.Geraet : Step.Ressource;
        set { if (value is not null && value != Target) Change(() => { if (Art == ShutdownStepKind.GeraetSicher) Step.Geraet = value; else Step.Ressource = value; }); }
    }
    public string Gruppe
    {
        get => Step.Gruppe == int.MinValue ? "" : Step.Gruppe.ToString(CultureInfo.CurrentCulture);
        set => Change(() => Step.Gruppe = int.TryParse(value, out var number) ? number : int.MinValue);
    }
    public string Zeitbudget { get => Number(Step.Zeitbudget); set => Change(() => Step.Zeitbudget = Parse(value)); }
    public string Wert { get => Number(Step.Wert); set => Change(() => Step.Wert = Parse(value)); }
    public string Toleranz { get => Number(Step.Toleranz); set => Change(() => Step.Toleranz = Parse(value)); }
    public string Intervall { get => Number(Step.Intervall); set => Change(() => Step.Intervall = Parse(value)); }
    public string Dauer { get => Number(Step.Dauer); set => Change(() => Step.Dauer = Parse(value)); }
    public string Bedingung { get => Step.Bedingung; set => Change(() => Step.Bedingung = value ?? ""); }
    private string? _error;
    public string? Error { get => _error; internal set => SetProperty(ref _error, value); }
    private static double Parse(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var number) ? number : double.NaN;
    private static string Number(double value) => double.IsNaN(value) ? "" : value.ToString("G", CultureInfo.CurrentCulture);
    private void Change(Action edit) { if (!canEdit()) return; edit(); Refresh(); changed(); }
    internal void Refresh()
    {
        var next = targets(Art);
        if (!_targets.SequenceEqual(next)) { _targets = next; OnPropertyChanged(nameof(Targets)); }
        OnPropertiesChanged(nameof(Target),
            nameof(HasTarget), nameof(HasValue), nameof(HasCondition), nameof(HasInterval), nameof(HasDuration));
    }
}

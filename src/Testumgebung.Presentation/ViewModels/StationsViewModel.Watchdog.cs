using System.Globalization;
using Testumgebung.Domain.Definitions;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class StationsViewModel
{
    private string _watchdogRoundsText = "1000";
    public static IReadOnlyList<LoopWatchdogReaction> WatchdogReactions { get; } = Enum.GetValues<LoopWatchdogReaction>();
    public bool WatchdogEnabled
    {
        get => _draft.Sicherheit.Schleifenwaechter.Aktiv;
        set { _draft.Sicherheit.Schleifenwaechter = _draft.Sicherheit.Schleifenwaechter with { Aktiv = value }; Edited(); OnPropertyChanged(); }
    }
    public string WatchdogRounds
    {
        get => _watchdogRoundsText;
        set
        {
            _watchdogRoundsText = value;
            var rounds = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : -1;
            _draft.Sicherheit.Schleifenwaechter = _draft.Sicherheit.Schleifenwaechter with { Runden = rounds };
            Edited(); OnPropertyChanged();
        }
    }
    public LoopWatchdogReaction WatchdogReaction
    {
        get => _draft.Sicherheit.Schleifenwaechter.Reaktion;
        set { _draft.Sicherheit.Schleifenwaechter = _draft.Sicherheit.Schleifenwaechter with { Reaktion = value }; Edited(); OnPropertyChanged(); }
    }
    public string StepLimitStandard
    {
        get => _stepLimitText;
        set
        {
            if (!_canManage()) return;
            _stepLimitText = value;
            var seconds = double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var number) && StepLimitOptions.Valid(number) ? number : -1;
            _draft.Sicherheit.Schrittlimit = new(seconds);
            Edited(); OnPropertyChanged();
        }
    }
    private string _stepLimitText = "0";

    private void NotifyWatchdogSettings()
    {
        NotifyEmergencySettings();
        _stepLimitText = _draft.Sicherheit.Schrittlimit.Standard.ToString(CultureInfo.CurrentCulture);
        OnPropertyChanged(nameof(StepLimitStandard));
        _watchdogRoundsText = _draft.Sicherheit.Schleifenwaechter.Runden.ToString(CultureInfo.InvariantCulture);
        OnPropertiesChanged(nameof(WatchdogEnabled), nameof(WatchdogRounds), nameof(WatchdogReaction));
    }
}

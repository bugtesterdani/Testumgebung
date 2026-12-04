using System.Globalization;
using Testumgebung.Contracts;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation.ViewModels;

public sealed class EmergencyTimeSettingViewModel(string label, int seconds, Action<int> changed) : ObservableObject
{
    private string _value = seconds.ToString(CultureInfo.InvariantCulture);
    public string Label { get; } = label;
    public string Value
    {
        get => _value;
        set
        {
            if (!SetProperty(ref _value, value)) return;
            changed(int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : -1);
        }
    }
}

public sealed partial class StationsViewModel
{
    public IReadOnlyList<EmergencyTimeSettingViewModel> EmergencyTimes { get; private set; } = [];
    private void NotifyEmergencySettings()
    {
        var settings = _draft.Sicherheit.Notabschaltung;
        EmergencyTimes =
        [
            EmergencyTime("Oberfläche ohne Antwort (Sekunden)", settings.OberflaecheOhneAntwort, (o, n) => o with { OberflaecheOhneAntwort = n }),
            EmergencyTime("Karenz nach Abbruch (Sekunden)", settings.KarenzNachAbbruch, (o, n) => o with { KarenzNachAbbruch = n }),
            EmergencyTime("Abbruchhöchstdauer (Sekunden)", settings.AbbruchHoechstdauer, (o, n) => o with { AbbruchHoechstdauer = n }),
            EmergencyTime("Gesamtbudget Notabschaltung (Sekunden)", settings.Gesamtbudget, (o, n) => o with { Gesamtbudget = n }),
            EmergencyTime("Budget je Gerät (Sekunden)", settings.JeGeraet, (o, n) => o with { JeGeraet = n }),
            EmergencyTime("Gnadenfrist für Prozesse (Sekunden)", settings.GnadenfristProzesse, (o, n) => o with { GnadenfristProzesse = n }),
        ];
        OnPropertyChanged(nameof(EmergencyTimes));
    }
    private EmergencyTimeSettingViewModel EmergencyTime(string label, int value, Func<EmergencyStopOptions, int, EmergencyStopOptions> update)
        => new(label, value, number => { _draft.Sicherheit.Notabschaltung = update(_draft.Sicherheit.Notabschaltung, number); Edited(); });
}

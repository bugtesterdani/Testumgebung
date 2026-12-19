using System.Globalization;
using Testumgebung.Persistence.Stations;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class StationsViewModel
{
    private string _curveUpdateText = DisplaySettings.DefaultCurveUpdateMs.ToString(CultureInfo.InvariantCulture);
    public string CurveUpdateMs
    {
        get => _curveUpdateText;
        set
        {
            if (!_canManage()) return;
            _curveUpdateText = value;
            _draft.Anzeige.KurveAktualisierungMs = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : -1;
            Edited();
            OnPropertyChanged();
        }
    }

    private void NotifyDisplaySettings()
    {
        _curveUpdateText = _draft.Anzeige.KurveAktualisierungMs.ToString(CultureInfo.InvariantCulture);
        OnPropertyChanged(nameof(CurveUpdateMs));
    }
}

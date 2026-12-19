namespace Testumgebung.Presentation.ViewModels;

public sealed partial class WaveformPlotViewModel
{
    private readonly HashSet<object> _visiblePresentations = [];
    private bool _presentationKnown, _renderPending, _deferredViolation;
    private Action? _deferredData;

    private bool IsPresentationVisible => !_presentationKnown || _visiblePresentations.Count > 0;

    // Headless consumers still compute plots. Once bound, only actual visible views request work.
    public void SetPresentationVisible(object presentation, bool visible)
    {
        _presentationKnown = true;
        if (visible) _visiblePresentations.Add(presentation);
        else _visiblePresentations.Remove(presentation);
        if (!IsPresentationVisible) return;
        if (_deferredData is { } apply)
        {
            _deferredData = null;
            apply();
        }
        else if (_renderPending) Render();
    }

    private bool DeferData(Action apply, bool violation)
    {
        if (IsPresentationVisible) return false;
        _deferredData = apply;
        _deferredViolation = violation;
        return true;
    }
}

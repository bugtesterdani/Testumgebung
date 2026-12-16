using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;

namespace Testumgebung.Presentation.ViewModels;

public sealed record HtmlOperatorDisplay(string DisplayId, OperatorViewDefinition Definition, bool LiveData, string Json);

public sealed partial class StationViewModel
{
    private HtmlOperatorDisplay? _programHtml;
    private HtmlOperatorDisplay? _stepHtml;
    public WaveformSet? LastHtmlTrace { get; private set; }

    public HtmlOperatorDisplay? CurrentHtmlOperatorDisplay => IsRunning && _runTask is { IsCompleted: false }
        ? _stepHtml ?? _programHtml : null;

    public IReadOnlyList<HtmlOperatorDisplay> HtmlOperatorDisplays => IsRunning
        ? new[] { _programHtml, _stepHtml }.OfType<HtmlOperatorDisplay>().ToArray() : [];

    public HtmlOperatorDisplay? FindHtmlDisplay(string displayId)
        => HtmlOperatorDisplays.FirstOrDefault(display => display.DisplayId == displayId);

    public OperatorViewPostResult PostHtmlViewMessage(string displayId, string type, string json)
        => CanReceiveHtmlMessage(displayId) && _run is { } run
            ? run.PostViewMessage(displayId, type, json) : OperatorViewPostResult.Closed;

    private bool CanReceiveHtmlMessage(string displayId)
        => !StartupBlocked && !EmergencyBlocked && IsRunning && FindHtmlDisplay(displayId) is not null;

    public void LogHtmlBridgeWarning(string reason)
        => AddProtocol(new ProtocolEntry(_clock.Now, ProtocolKind.Info, "HTML-Werkeransicht", "—", "", "", null, reason));

    private void HandleHtmlViewEvent(EngineEvent item)
    {
        switch (item)
        {
            case OperatorViewOpened opened:
                if (!OpenHtmlDisplay(opened)) return;
                break;
            case OperatorViewUpdated updated:
                _programHtml = ApplyViewUpdate(_programHtml, updated);
                _stepHtml = ApplyViewUpdate(_stepHtml, updated);
                break;
            case OperatorViewClosed closed:
                CloseHtmlDisplay(closed.DisplayId);
                break;
        }
        OnPropertiesChanged(nameof(CurrentHtmlOperatorDisplay), nameof(CurrentHtmlOperatorView));
    }

    private bool OpenHtmlDisplay(OperatorViewOpened opened)
    {
        var definition = _runningProject?.Definition.OperatorViews.FirstOrDefault(view =>
            OperatorViewValidation.SameName(view.Name, opened.Name));
        if (definition is null) return false;
        var display = new HtmlOperatorDisplay(opened.DisplayId, definition, opened.LiveData, opened.Json);
        if (opened.IsProgramView) _programHtml = display;
        else _stepHtml = display;
        return true;
    }

    private void CloseHtmlDisplay(string displayId)
    {
        if (_programHtml?.DisplayId == displayId) _programHtml = null;
        if (_stepHtml?.DisplayId == displayId) _stepHtml = null;
    }

    private static HtmlOperatorDisplay? ApplyViewUpdate(HtmlOperatorDisplay? display, OperatorViewUpdated update)
        => display is null || display.DisplayId != update.DisplayId ? display : display with
        { Json = update.Merge ? TestRun.MergeViewObjects(display.Json, update.Json) : update.Json };

    private void ResetHtmlViews()
    {
        _programHtml = _stepHtml = null;
        LastHtmlTrace = null;
        OnPropertiesChanged(nameof(CurrentHtmlOperatorDisplay), nameof(CurrentHtmlOperatorView));
    }
}

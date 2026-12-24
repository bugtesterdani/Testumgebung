using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Globalization;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;
using Testumgebung.Engine.Blocks;
using Testumgebung.Domain.Storage;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Results;
using Testumgebung.Persistence.Releases;
using Testumgebung.Persistence.Stations;
using Testumgebung.Hardware;
using Testumgebung.Presentation.Releases;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class StationViewModel
{
    // ------------------------------------------------------------------ Werkerinteraktion

    private void ShowContent(OperatorPrompt prompt)
    {
        if (prompt.DisplayMode == OperatorDisplayMode.ReplacePrevious)
        {
            foreach (var old in Contents.Where(operatorContentViewModel => operatorContentViewModel.Prompt.DisplayMode == OperatorDisplayMode.ReplacePrevious && !operatorContentViewModel.IsAwaiting).ToList())
            {
                Contents.Remove(old);
                _contentById.Remove(old.DisplayId);
            }
        }
        var vm = new OperatorContentViewModel(prompt, _operatorAudio);
        Contents.Add(vm);
        _contentById[prompt.DisplayId] = vm;
        Hint = prompt.Text;
        OnPropertyChanged(nameof(ActiveContent));
    }

    private Task<object?> AskCoreAsync(string runId, OperatorPrompt prompt, CancellationToken cancellationToken, Action<Task>? presented)
    {
        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        tcs.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
        PostAfterRunDisplay(() =>
        {
            if (tcs.Task.IsCompleted) return;
            if (!_contentById.TryGetValue(prompt.DisplayId, out var vm))
            {
                ShowContent(prompt);
                vm = _contentById[prompt.DisplayId];
            }
            vm.Await(tcs);
            var stopObserving = ObserveNativeExitAnswer(vm, tcs.Task, presented);
            tcs.Task.ContinueWith(_ => _ui.Post(() =>
            {
                stopObserving?.Invoke();
                vm.EndWait();
                OnPropertyChanged(nameof(ActiveContent));
            }), TaskScheduler.Default);
            OnPropertyChanged(nameof(ActiveContent));
        });
        return tcs.Task;
    }

    private Action? ObserveNativeExitAnswer(OperatorContentViewModel content, Task answer, Action<Task>? presented)
    {
        if (presented is null || answer.IsCompleted) return null;
        void ReportIfNative()
        {
            // HtmlOperatorOverlay.ResetNativeDisplay is unconditional while aborting;
            // the retained program HTML definition does not mean the prompt is in HTML.
            if (presented is null || answer.IsCompleted || !content.IsAwaiting || StartupBlocked || EmergencyBlocked) return;
            if (CurrentHtmlOperatorView is not null && !IsAborting) return;
            presented(answer);
            presented = null; // one identity per actual answer, even across route changes
        }
        ReportIfNative();
        if (presented is null) return null;
        // Finalization may already be awaiting a prompt when the first abort is requested.
        // Report it only once the station changes to its native abort presentation.
        PropertyChangedEventHandler routeChanged = (_, e) =>
        {
            if (e.PropertyName is nameof(IsAborting) or nameof(CurrentHtmlOperatorView)) ReportIfNative();
        };
        PropertyChanged += routeChanged;
        return () => PropertyChanged -= routeChanged;
    }
}

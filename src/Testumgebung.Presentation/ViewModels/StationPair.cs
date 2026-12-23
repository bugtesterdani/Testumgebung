/**
 * @file
 * @brief Ergänzt einen Prüfplatz um seinen Seitenkontext und die Freigaben der gemeinsamen Auftragssitzung.
 */

using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class StationViewModel
{
    internal PairedStationContext? PairContext { get; set; }
    private readonly SemaphoreSlim _operatorGate = new(1, 1);

    Task<object?> IOperatorInterface.AskAsync(string runId, OperatorPrompt prompt, CancellationToken cancellationToken)
        => AskSerializedAsync(runId, prompt, cancellationToken, null);

    Task<object?> IOperatorInterface.AskAsync(string runId, OperatorPrompt prompt, CancellationToken cancellationToken, Action<Task> presented)
        => AskSerializedAsync(runId, prompt, cancellationToken, presented);

    private async Task<object?> AskSerializedAsync(string runId, OperatorPrompt prompt, CancellationToken cancellationToken, Action<Task>? presented)
    {
        await _operatorGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await AskCoreAsync(runId, prompt, cancellationToken, presented).ConfigureAwait(false); }
        finally { _operatorGate.Release(); }
    }
}

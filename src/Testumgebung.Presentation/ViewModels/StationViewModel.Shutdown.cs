using Testumgebung.Contracts;
using Testumgebung.Domain.Storage;
using Testumgebung.Persistence.Results;
using Testumgebung.Persistence.Stations;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class StationViewModel
{
    private readonly object _shutdownResultGate = new();
    private (ResultRun Run, StorageResolver Resolver, IDisposable? JournalLease)? _shutdownResult;

    private async Task FlushShutdownResultAfterSafetyAsync()
    {
        // A normal shutdown step can synchronously request an asynchronous PC-wide emergency.
        // Both emergency sequence rounds must contribute their diagnostics before the last DUT is stored.
        if (_emergency?.Completion is { } emergency) await emergency.ConfigureAwait(false);
        FlushShutdownResult();
    }

    // Keep only the last DUT until shutdown diagnostics have arrived. Earlier DUTs are stored when the next DUT starts.
    private void BufferShutdownResult(ResultRun run, StorageResolver resolver)
    {
        // The active release can change before the next DUT starts and flushes this result.
        if (ActiveRelease is { } release)
            run.Application += $" · Release-ID={release.ReleaseId} · Paket-SHA256={release.PackageSha256}" +
                (release.Source is { } source ? $" · {source.Source.Provider}={source.Revision} · Repository={source.RepositoryIdentity} · Linie={source.Source.Line}" : "");
        FlushShutdownResult();
        var pending = _results?.Journal?.KeepPending(run.RunId);
        lock (_shutdownResultGate) _shutdownResult = (run, resolver, pending);
    }
    private void FlushShutdownResult()
    {
        (ResultRun Run, StorageResolver Resolver, IDisposable? JournalLease)? pending;
        lock (_shutdownResultGate) { pending = _shutdownResult; _shutdownResult = null; }
        if (pending is { } result)
        {
            try { QueueStorage(result.Run, result.Resolver); }
            finally { result.JournalLease?.Dispose(); }
        }
    }
    private void OnShutdownStep(ShutdownStepResult result)
    {
        if (result.Station != Name) return;
        var time = _clock.Now;
        lock (_shutdownResultGate)
        {
            if (_shutdownResult is { } pending)
                pending.Run.Events.Add(new(pending.Run.Events.Select(item => item.Sequence).DefaultIfEmpty().Max() + 1,
                    ResultEventKind.Diagnostic, null, "Abschaltsequenz", 0, time,
                    Value: result.Messwert, Message: result.ToString()));
        }
        _ui.PostBackground(() => AddProtocol(new(time, result.Confirmed ? ProtocolKind.Info : ProtocolKind.Error,
            "Abschaltsequenz", "—", "", "", result.Confirmed ? null : ResultRating.Error, result.ToString())));
    }
}

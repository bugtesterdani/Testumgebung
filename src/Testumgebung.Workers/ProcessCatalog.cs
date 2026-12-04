using System.Collections.Concurrent;
using Testumgebung.Domain.Processes;

namespace Testumgebung.Workers;

/// <summary>Retains process ownership after a run/owner ends, including independent processes.</summary>
public sealed class ProcessCatalog
{
    public static ProcessCatalog Shared { get; } = new();
    private readonly ConcurrentDictionary<string, ExternalProcessRecord> _records = new();

    internal void Register(ExternalProcessRecord record) => _records[record.Handle] = record;

    internal void Release(ExternalProcessRecord record)
    {
        _ = record.Completion.ContinueWith(task =>
        {
            _ = task.Exception;
            // An exited parent can still have live children in its job.
            if (record.HasLivingProcesses) return;
            _records.TryRemove(record.Handle, out _);
            record.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public IReadOnlyList<ProcessTerminationResult> TerminateAll(TimeSpan grace)
    {
        if (grace < TimeSpan.Zero || grace > TimeSpan.FromMinutes(5)) throw new ArgumentOutOfRangeException(nameof(grace));
        var results = new List<ProcessTerminationResult>();
        foreach (var record in _records.Values)
        {
            if (!record.HasLivingProcesses) continue;
            try
            {
                record.Stop();
                results.Add(new(record.Handle, record.Id, record.Owner, ProcessTerminationStatus.Killed, []));
            }
            catch (Exception ex) { results.Add(new(record.Handle, record.Id, record.Owner, ProcessTerminationStatus.Error, [], ex.Message)); }
        }
        return results;
    }
}

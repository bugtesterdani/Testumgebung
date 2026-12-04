/**
 * @file
 * @brief Vergibt Ressourcenpakete atomar und verwaltet Besitz, Wartende und erneute Anforderungen desselben Laufs.
 */

using Testumgebung.Contracts;

namespace Testumgebung.Hardware;

/// <summary>
/// Zentrale, faire Ressourcenvermittlung (Abschnitt 7, Vorschlag):
/// <list type="bullet">
/// <item>Atomarer Erwerb aller angeforderten Ressourcen – nie Teilbesitz.</item>
/// <item>FIFO-Fairness: eine Anforderung überholt keine frühere wartende Anforderung, die eine gemeinsame Ressource benötigt.</item>
/// <item>Besitz an Run-ID gebunden; erneuter Erwerb durch denselben Run (verschachtelte Gruppen) wird referenzgezählt.</item>
/// <item>Timeout und Abbruch entfernen die Anforderung aus der Warteschlange.</item>
/// <item>Sicherheitsnetz zur statischen Zyklusprüfung: eine Anforderung, die gegenseitiges Warten erzeugen würde
/// (Wartegraph mit Zyklus), wird sofort mit <see cref="ResourceDeadlockException"/> abgelehnt statt ewig zu hängen.</item>
/// </list>
/// </summary>
public sealed class ResourceManager(IClock clock) : IResourceManager
{
    private readonly object _gate = new();
    private readonly BranchReservations _branches = new();
    private readonly Dictionary<string, DateTimeOffset> _availableAt = new(StringComparer.Ordinal);
    public bool SupportsParallelBranches => true;
    private readonly Dictionary<string, (string Owner, int Count)> _owners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string? OwnerName, string? ScopeName, DateTimeOffset Since)> _ownerInfo = new(StringComparer.Ordinal);
    private readonly LinkedList<Waiter> _queue = new();
    private readonly HashSet<string> _revoked = new(StringComparer.Ordinal);

    public ResourceManager() : this(SystemClock.Instance)
    {
    }

    /// <summary>Wird bei jeder Zustandsänderung ausgelöst (für Anzeige „Wartestatus“).</summary>
    public event Action? Changed;

    public async Task<IResourceLease> AcquireAsync(ResourceRequest request, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        if (request.Resources.Count == 0) return new Lease(this, request);
        cancellationToken.ThrowIfCancellationRequested();

        var started = clock.Now;
        var available = DateTimeOffset.MinValue;
        Waiter waiter;
        lock (_gate)
        {
            if (_revoked.Contains(request.OwnerRunId)) throw new EmergencyStopException("Notabschaltung: Reservierung des alten Laufs ist gesperrt.");
            if (CanGrant(request, before: null))
            {
                available = Grant(request);
                waiter = null!;
            }
            else
            {
                waiter = new Waiter(request);
                var node = _queue.AddLast(waiter);
                if (FindCycle(BranchReservations.Node(request)) is { } cycle)
                {
                    _queue.Remove(node);
                    throw new ResourceDeadlockException(
                        $"Gegenseitiges Warten erkannt ({cycle}): Anforderung {string.Join(", ", request.Resources)} abgelehnt. " +
                        "Ressourcen gemeinsam in einer Gruppe anfordern oder überall in derselben Reihenfolge sperren.");
                }
            }
        }
        Changed?.Invoke();
        if (waiter is null) return CompleteAcquisition(request, available, started, timeout);

        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var limit = timeout is { } duration
            ? WaitTimeout(duration, delayCts.Token)
            : Task.Delay(Timeout.Infinite, delayCts.Token);

        var finished = await Task.WhenAny(waiter.Granted.Task, limit).ConfigureAwait(false);
        delayCts.Cancel();

        if (finished == waiter.Granted.Task)
        {
            await waiter.Granted.Task.ConfigureAwait(false);
            return CompleteAcquisition(request, waiter.AvailableAt, started, timeout);
        }

        bool removed;
        lock (_gate)
        {
            removed = _queue.Remove(waiter);
            if (removed) ProcessQueue();
        }
        Changed?.Invoke();

        // Wettlauf: inzwischen zugeteilt → Sperre behalten.
        if (!removed)
        {
            await waiter.Granted.Task.ConfigureAwait(false);
            return CompleteAcquisition(request, waiter.AvailableAt, started, timeout);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (timeout is { } expired && clock is IParallelClock { AdvancesBranches: true } virtualClock) virtualClock.Synchronize(started + expired);
        throw new ResourceTimeoutException(
            $"Zeitlimit {timeout} beim Warten auf {string.Join(", ", request.Resources)} überschritten.");
    }

    private Task WaitTimeout(TimeSpan timeout, CancellationToken token)
        => clock is IParallelClock { AdvancesBranches: true } ? Task.Delay(timeout, token) : clock.Delay(timeout, token);

    private IResourceLease CompleteAcquisition(ResourceRequest request, DateTimeOffset available, DateTimeOffset started, TimeSpan? timeout)
    {
        var lease = new Lease(this, request);
        if (clock is IParallelClock { AdvancesBranches: true } virtualClock)
        {
            if (timeout is { } limit && available > started + limit)
            {
                lease.Dispose();
                virtualClock.Synchronize(started + limit);
                throw new ResourceTimeoutException($"Zeitlimit {limit} beim Warten auf {string.Join(", ", request.Resources)} überschritten.");
            }
            virtualClock.Synchronize(available);
        }
        return lease;
    }

    public bool IsHeldBy(string resource, string runId)
    {
        lock (_gate) return _owners.TryGetValue(resource, out var entry) && entry.Owner == runId;
    }

    public IReadOnlyList<ResourceOwnership> Snapshot()
    {
        lock (_gate)
        {
            var names = _owners.Keys.Concat(_queue.SelectMany(waiter => waiter.Request.Resources)).Distinct().OrderBy(distinct => distinct);
            return names.Select(name =>
            {
                var held = _owners.TryGetValue(name, out var entry);
                _ownerInfo.TryGetValue(name, out var info);
                var waiting = _queue.Where(waiter => waiter.Request.Resources.Contains(name)).Select(waiter => waiter.Request).ToList();
                return new ResourceOwnership(
                    name,
                    held ? entry.Owner : null,
                    held ? entry.Count : 0,
                    waiting.Select(resourceRequest => resourceRequest.OwnerRunId).ToList(),
                    held ? info.OwnerName : null,
                    waiting.Select(resourceRequest => resourceRequest.OwnerName ?? resourceRequest.OwnerRunId).ToList(),
                    held ? info.ScopeName : null,
                    held ? info.Since : null);
            }).ToList();
        }
    }

    private bool CanGrant(ResourceRequest request, LinkedListNode<Waiter>? before)
    {
        foreach (var resource in request.Resources)
        {
            if (!_branches.CanAccess(request, resource)) return false;
        }

        // Fairness: frühere Wartende anderer Runs mit überlappenden, noch nicht selbst gehaltenen Ressourcen haben Vorrang.
        for (var first = _queue.First; first is not null && first != before; first = first.Next)
        {
            var other = first.Value.Request;
            if (BranchReservations.Node(other) == BranchReservations.Node(request)) continue;
            foreach (var resource2 in request.Resources)
            {
                var ownedBySelf = OwnedBySelf(request, resource2);
                if (!ownedBySelf && other.Resources.Contains(resource2)) return false;
            }
        }
        return true;
    }

    private bool OwnedBySelf(ResourceRequest request, string resource)
        => _owners.TryGetValue(resource, out var owner) && owner.Owner == request.OwnerRunId && _branches.CanAccess(request, resource);

    private DateTimeOffset Grant(ResourceRequest request)
    {
        var available = request.Resources.Select(resource => _availableAt.GetValueOrDefault(resource, DateTimeOffset.MinValue)).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        _branches.Add(request);
        foreach (var distinct in request.Resources.Distinct())
        {
            if (_owners.TryGetValue(distinct, out var entry))
            {
                _owners[distinct] = (entry.Owner, entry.Count + 1);
            }
            else
            {
                _owners[distinct] = (request.OwnerRunId, 1);
                _ownerInfo[distinct] = (request.OwnerName, request.ScopeName, clock.Now > available ? clock.Now : available);
            }
        }
        return available;
    }

    private void Release(ResourceRequest request)
    {
        lock (_gate)
        {
            _branches.Remove(request);
            foreach (var distinct in request.Resources.Distinct())
            {
                if (!_owners.TryGetValue(distinct, out var entry) || entry.Owner != request.OwnerRunId) continue;
                if (clock is IParallelClock { AdvancesBranches: true } && clock.Now > _availableAt.GetValueOrDefault(distinct, DateTimeOffset.MinValue))
                    _availableAt[distinct] = clock.Now;
                if (entry.Count <= 1)
                {
                    _owners.Remove(distinct);
                    _ownerInfo.Remove(distinct);
                }
                else _owners[distinct] = (entry.Owner, entry.Count - 1);
            }
            ProcessQueue();
        }
        Changed?.Invoke();
    }

    public void ReleaseRun(string runId)
    {
        lock (_gate)
        {
            _revoked.Add(runId);
            _branches.ReleaseRun(runId);
            foreach (var resource in _owners.Where(pair => pair.Value.Owner == runId).Select(pair => pair.Key).ToArray())
            { _owners.Remove(resource); _ownerInfo.Remove(resource); }
            foreach (var waiter in _queue.Where(waiter => waiter.Request.OwnerRunId == runId).ToArray())
            { _queue.Remove(waiter); waiter.Granted.TrySetException(new EmergencyStopException("Notabschaltung: Ressourcenanforderung verworfen.")); }
            ProcessQueue();
        }
        Changed?.Invoke();
    }

    private void ProcessQueue()
    {
        var node = _queue.First;
        while (node is not null)
        {
            var next = node.Next;
            if (CanGrant(node.Value.Request, before: node))
            {
                node.Value.AvailableAt = Grant(node.Value.Request);
                _queue.Remove(node);
                node.Value.Granted.TrySetResult();
            }
            node = next;
        }
    }

    /// <summary>Wartegraph: Run → Runs, auf die er wartet (Besitzer und vorrangige Wartende). Unter <c>_gate</c>.</summary>
    private HashSet<string> WaitsFor(string run)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        for (var first = _queue.First; first is not null; first = first.Next)
        {
            var req = first.Value.Request;
            if (!BranchReservations.Within(BranchReservations.Node(req), run)) continue;
            result.UnionWith(_branches.Blockers(req));
            for (var first2 = _queue.First; first2 is not null && first2 != first; first2 = first2.Next)
            {
                var other = first2.Value.Request;
                if (BranchReservations.Node(other) == BranchReservations.Node(req)) continue;
                if (req.Resources.Any(resource => other.Resources.Contains(resource) && !OwnedBySelf(req, resource)))
                    result.Add(BranchReservations.Node(other));
            }
        }
        return result;
    }

    /// <summary>Zyklus im Wartegraph, der beim Run beginnt (Text für die Meldung) oder null.</summary>
    private string? FindCycle(string start)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var waiter in _queue) names[BranchReservations.Node(waiter.Request)] = waiter.Request.Branch.Length == 0 ? waiter.Request.OwnerName ?? waiter.Request.OwnerRunId
            : (waiter.Request.OwnerName ?? waiter.Request.OwnerRunId) + " / " + (waiter.Request.ScopeName ?? waiter.Request.Branch);
        foreach (var (key, info) in _ownerInfo)
            if (info.OwnerName is { } on && _owners.TryGetValue(key, out var entry)) names[entry.Owner] = on;
        string Name(string run) => names.TryGetValue(run, out var name) ? name : run.Replace('\0', '/');

        var path = new List<string> { start };
        var visited = new HashSet<string>(StringComparer.Ordinal);
        bool Dfs(string run)
        {
            foreach (var next in WaitsFor(run))
            {
                if (next == start) return true;
                if (!visited.Add(next)) continue;
                path.Add(next);
                if (Dfs(next)) return true;
                path.RemoveAt(path.Count - 1);
            }
            return false;
        }
        return Dfs(start) ? string.Join(" → ", path.Append(start).Select(Name)) : null;
    }

    private sealed class Waiter(ResourceRequest request)
    {
        public ResourceRequest Request { get; } = request;
        public DateTimeOffset AvailableAt { get; set; }
        public TaskCompletionSource Granted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Lease(ResourceManager owner, ResourceRequest request) : IResourceLease
    {
        private int _disposed;

        public ResourceRequest Request { get; } = request;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0 && Request.Resources.Count > 0)
                owner.Release(Request);
        }
    }
}

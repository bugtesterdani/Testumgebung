/**
 * @file
 * @brief Ermittelt gültige Freigaben und lädt geprüfte Pakete für die Prüfprogrammauswahl.
 */

using Testumgebung.Persistence.Releases;

namespace Testumgebung.Presentation.Releases;

/// <summary>
/// Kennt die aktuell freigegebenen Versionen (je Ablauf) für den Werkerbetrieb. Öffnet nur angeforderte Pakete geprüft (Hashes),
/// meldet neue Freigaben und fragt die Ablage regelmäßig ab (andere Prüfplätze, gemeinsame Datenbank).
/// Jeder Abruf liefert eine eigene Kopie – laufende Prüflinge behalten ihre Version.
/// </summary>
public sealed partial class ReleaseHub : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private CancellationTokenSource? _poll;
    private IReadOnlyList<ReleaseInfo> _all = [];

    public ReleaseHub(ReleaseService service)
    {
        Service = service;
        service.Changed += () => _ = RefreshAsync();
    }

    public ReleaseService Service { get; }

    public IReadOnlyList<ReleaseInfo> All
    {
        get
        {
            lock (_gate) return _all;
        }
    }

    /// <summary>Ablage nicht erreichbar (z. B. Datenbank aus) – der zuletzt geladene Stand bleibt nutzbar.</summary>
    public string? Error { get; private set; }

    public event Action? Changed;

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        // A late old snapshot must never overwrite a newer successful refresh.
        await _refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try { await RefreshCoreAsync(ct).ConfigureAwait(false); }
        finally { _refreshGate.Release(); }
        Changed?.Invoke();
    }

    private async Task RefreshCoreAsync(CancellationToken ct)
    {
        try
        {
            CheckProgramStore();
            // Listing is deliberately metadata-only: another program may require a newer
            // application, unavailable runtime or repository. It must not block this list.
            await RefreshCatalogAsync(ct).ConfigureAwait(false);
            var all = Catalog is null
                ? await Service.Store.ListMetadataAsync(ct).ConfigureAwait(false)
                : await Service.ListAsync(ct).ConfigureAwait(false);
            lock (_gate) _all = all;
            Error = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = "Release-Ablage nicht erreichbar: " + ex.Message;
        }
    }

    /// <summary>Aktuelle Freigabemetadaten, unabhängig von der Lesbarkeit des Pakets.</summary>
    public ReleaseInfo? CurrentInfo(string? projectName)
    {
        if (string.IsNullOrWhiteSpace(projectName)) return null;
        lock (_gate)
            return _all.Where(release => release.ProjectName == projectName && release.State == ReleaseState.Released)
                .OrderByDescending(release => release.ReleasedAt).FirstOrDefault();
    }

    /// <summary>Regelmäßig abfragen (Freigaben anderer Prüfplätze in der gemeinsamen Datenbank).</summary>
    public void StartPolling(TimeSpan interval)
    {
        if (_poll is not null) return;
        _poll = new CancellationTokenSource();
        var token = _poll.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(interval, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                await RefreshAsync(token).ConfigureAwait(false);
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_poll is not null) await _poll.CancelAsync().ConfigureAwait(false);
    }
}

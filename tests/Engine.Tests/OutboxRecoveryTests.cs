using Testumgebung.Contracts;
using Testumgebung.Persistence.Results;
using Xunit;

namespace Testumgebung.Engine.Tests;

public sealed class OutboxRecoveryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tu-outbox-recovery-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        else if (File.Exists(_folder)) File.Delete(_folder);
    }

    private string Data(string id) => Path.Combine(_folder, id + ResultFile.Extension);
    private string State(string id) => Path.Combine(_folder, id + ".json");
    private static ResultRun Run(string id) => new()
    {
        RunId = id,
        DutId = "SN-" + id,
        Rating = ResultRating.Pass,
        Started = DateTimeOffset.UnixEpoch,
        Ended = DateTimeOffset.UnixEpoch,
    };

    private void WriteData(string id)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllBytes(Data(id), ResultFile.ToBytes(Run(id)));
    }

    [Fact]
    public async Task Gesperrte_Ergebnisdatei_bleibt_offen_und_weitere_Eintraege_werden_uebertragen()
    {
        var clock = new VirtualClock();
        var db = new InMemoryRunDatabase { Offline = true };
        await using var service = new OutboxService(_folder, db, clock);
        await service.SubmitAsync(Run("A"));
        clock.Advance(TimeSpan.FromSeconds(1));
        await service.SubmitAsync(Run("B"));
        db.Offline = false;
        var notifications = new List<RunNotification>();
        service.Notified += notifications.Add;

        using (var locked = new FileStream(Data("A"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await service.RetryNowAsync();
            var pending = Assert.Single(service.Pending);
            Assert.Equal(("A", 2), (pending.RunId, pending.Attempts));
            Assert.NotNull(pending.LastError);
            Assert.Equal(clock.Now + TimeSpan.FromSeconds(60), pending.NextAttempt);
            Assert.Equal("B", Assert.Single(db.Runs).RunId);
            Assert.True(File.Exists(Data("A")));
            Assert.False(Directory.Exists(Path.Combine(_folder, "defekt")));
            Assert.Equal([RunNotificationKind.RetryFailed, RunNotificationKind.StoredLater], notifications.Select(n => n.Kind));
        }

        await service.RetryNowAsync();
        Assert.Empty(service.Pending);
        Assert.Equal(2, db.Runs.Count);
        Assert.False(File.Exists(Data("A")));
        Assert.False(File.Exists(State("A")));
        Assert.DoesNotContain(notifications, n => n.Kind == RunNotificationKind.OutboxDamaged);
    }

    [Fact]
    public async Task Neustart_ohne_Zustandsdatei_mit_gesperrter_Ergebnisdatei()
    {
        WriteData("A");
        WriteData("B");
        var db = new InMemoryRunDatabase();
        await using var service = new OutboxService(_folder, db);
        using (var locked = new FileStream(Data("A"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            service.EnsureLoaded();
            Assert.Equal(2, service.PendingCount);
            Assert.NotNull(service.Pending.Single(e => e.RunId == "A").LastError);
            await service.RetryNowAsync();
            Assert.Equal("A", Assert.Single(service.Pending).RunId);
            Assert.Equal("B", Assert.Single(db.Runs).RunId);
            Assert.True(File.Exists(Data("A")));
        }

        await service.RetryNowAsync();
        Assert.Empty(service.Pending);
        Assert.Equal("SN-A", db.Runs.Single(r => r.RunId == "A").DutId);
        Assert.False(Directory.Exists(Path.Combine(_folder, "defekt")));
    }

    [Fact]
    public async Task Voruebergehend_unzugaengliche_Datei_beendet_Hintergrund_nicht()
    {
        var db = new InMemoryRunDatabase { Offline = true };
        await using var service = new OutboxService(_folder, db, options: new OutboxOptions { RetryInterval = TimeSpan.FromMilliseconds(20) });
        await service.SubmitAsync(Run("A"));
        await service.SubmitAsync(Run("B"));
        // Ein Pfad, der aktuell kein lesbares reguläres File ist, provoziert einen Zugriffsfehler
        // ohne betriebssystemabhängige ACLs. Die Originaldaten bleiben unverändert gesichert.
        var saved = Data("A") + ".saved";
        File.Move(Data("A"), saved);
        Directory.CreateDirectory(Data("A"));
        db.Offline = false;

        service.Start();
        await Until(() => db.Runs.Any(r => r.RunId == "B") && service.PendingCount == 1);
        Assert.True(service.IsRunning);
        Assert.Equal("A", Assert.Single(service.Pending).RunId);
        Assert.False(Directory.Exists(Path.Combine(_folder, "defekt")));
        Directory.Delete(Data("A"));
        File.Move(saved, Data("A"));
        await Until(() => service.PendingCount == 0);
        Assert.True(service.IsRunning);
        Assert.Equal(2, db.Runs.Count);
    }

    [Fact]
    public async Task Beschaedigte_oder_unzugaengliche_Zustandsdatei_ist_kein_defektes_Ergebnis()
    {
        WriteData("A");
        WriteData("B");
        File.WriteAllText(State("A"), "{ kaputt");
        Directory.CreateDirectory(State("B")); // ReadAllText, atomarer Rename und Delete können nicht gelingen.
        var db = new InMemoryRunDatabase { Offline = true };
        await using var service = new OutboxService(_folder, db);
        service.EnsureLoaded();
        Assert.Equal(2, service.PendingCount);
        await service.RetryNowAsync();
        Assert.All(service.Pending, entry => Assert.Equal(1, entry.Attempts));
        db.Offline = false;
        await service.RetryNowAsync();
        Assert.Empty(service.Pending);
        Assert.Equal(2, db.Runs.Count);
        Assert.False(Directory.Exists(Path.Combine(_folder, "defekt")));
    }

    [Fact]
    public async Task Metadatenfehler_beim_Einreihen_und_Anzeigeproblem_verlieren_keine_Nutzdaten()
    {
        Directory.CreateDirectory(State("A"));
        var db = new InMemoryRunDatabase { Offline = true };
        await using var service = new OutboxService(_folder, db);
        service.Changed += () => throw new UnauthorizedAccessException("Anzeige temporär gesperrt");
        Assert.False((await service.SubmitAsync(Run("A"))).Stored);
        Assert.True(File.Exists(Data("A")));
        Assert.Equal("A", Assert.Single(service.Pending).RunId);
        db.Offline = false;
        await service.RetryNowAsync();
        Assert.Single(db.Runs);
        Assert.Empty(service.Pending);
        Assert.False(Directory.Exists(Path.Combine(_folder, "defekt")));
    }

    [Fact]
    public async Task Defekte_Datei_bleibt_offen_bis_Aussortieren_tatsaechlich_gelingt()
    {
        WriteData("B");
        File.WriteAllBytes(Data("A"), [1, 2, 3]);
        var damaged = Path.Combine(_folder, "defekt");
        File.WriteAllText(damaged, "verhindert das Anlegen des Verzeichnisses");
        var db = new InMemoryRunDatabase();
        await using var service = new OutboxService(_folder, db);
        var notifications = new List<RunNotification>();
        service.Notified += notifications.Add;
        service.EnsureLoaded();
        Assert.Equal(2, service.PendingCount);
        await service.RetryNowAsync();
        Assert.Equal("A", Assert.Single(service.Pending).RunId);
        Assert.Equal("B", Assert.Single(db.Runs).RunId);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Data("A")));
        Assert.DoesNotContain(notifications, n => n.Kind == RunNotificationKind.OutboxDamaged);
        File.Delete(damaged);
        await service.RetryNowAsync();
        Assert.Empty(service.Pending);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(damaged, "A.tres")));
        Assert.Contains(notifications, n => n.Kind == RunNotificationKind.OutboxDamaged);
        Assert.Single(db.Runs);
    }

    [Fact]
    public async Task Commit_erfolgreich_aber_Loeschen_fehlgeschlagen_bleibt_idempotent()
    {
        var db = new CleanupFailureDatabase(Data("A"));
        await using var service = new OutboxService(_folder, db);
        var result = await service.SubmitAsync(Run("A"));
        Assert.False(result.Stored);
        Assert.Single(db.Inner.Runs);
        Assert.Equal("A", Assert.Single(service.Pending).RunId);
        Directory.Delete(Data("A"));
        File.Move(Data("A") + ".saved", Data("A"));
        await service.RetryNowAsync();
        Assert.Empty(service.Pending);
        Assert.Single(db.Inner.Runs); // Commit mit derselben Run-ID, kein Duplikat.
        Assert.Equal(2, db.Inner.StoreCalls);
        Assert.False(File.Exists(Data("A")));
    }

    [Fact]
    public async Task Voruebergehend_unzugaenglicher_Outboxordner_wird_erneut_geladen()
    {
        File.WriteAllText(_folder, "verhindert das Anlegen des Ordners");
        var db = new InMemoryRunDatabase();
        await using var service = new OutboxService(_folder, db);
        service.EnsureLoaded();
        File.Delete(_folder);
        WriteData("A");
        await service.RetryNowAsync();
        Assert.Equal("A", Assert.Single(db.Runs).RunId);
        Assert.Empty(service.Pending);
    }

    [Fact]
    public async Task Ungueltiger_Ergebniskopf_blockiert_andere_Eintraege_nicht()
    {
        WriteData("B");
        // HEAD hat gültige Prüfsumme, aber das erforderliche Feld runId ist nicht interpretierbar.
        File.WriteAllBytes(Data("A"), ResultFile.ToBytes(new ResultRun { RunId = null! }));
        var db = new InMemoryRunDatabase();
        await using var service = new OutboxService(_folder, db);
        service.EnsureLoaded();
        Assert.Equal("B", Assert.Single(service.Pending).RunId);
        Assert.True(File.Exists(Path.Combine(_folder, "defekt", "A.tres")));
        await service.RetryNowAsync();
        Assert.Equal("B", Assert.Single(db.Runs).RunId);
        Assert.Empty(service.Pending);
    }

    [Fact]
    public async Task Abgeschnittene_Datei_mit_lesbarem_Kopf_wird_nicht_teilweise_gespeichert()
    {
        var db = new InMemoryRunDatabase { Offline = true };
        await using var service = new OutboxService(_folder, db);
        await service.SubmitAsync(Run("A"));
        await service.SubmitAsync(Run("B"));
        var truncated = File.ReadAllBytes(Data("A"))[..^12]; // erhaltener HEAD, aber fehlender Trailer
        File.WriteAllBytes(Data("A"), truncated);
        Assert.False(ResultFile.Read(Data("A")).IsIntact);
        db.Offline = false;
        await service.RetryNowAsync();
        Assert.Equal("B", Assert.Single(db.Runs).RunId);
        Assert.Equal(truncated, File.ReadAllBytes(Path.Combine(_folder, "defekt", "A.tres")));
        Assert.Empty(service.Pending);
    }

    [Fact]
    public async Task Gesperrte_Datei_ohne_Zustand_uebernimmt_echte_RunId_nach_Entsperren()
    {
        var db = new InMemoryRunDatabase { Offline = true };
        Directory.CreateDirectory(_folder);
        File.WriteAllBytes(Data("A_B"), ResultFile.ToBytes(Run("A/B")));
        await using (var service = new OutboxService(_folder, db))
        {
            using (var locked = new FileStream(Data("A_B"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                service.EnsureLoaded();
                Assert.Equal("A_B", Assert.Single(service.Pending).RunId);
            }

            await service.RetryNowAsync();
            var entry = Assert.Single(service.Pending);
            Assert.Equal(("A/B", "SN-A/B", 1), (entry.RunId, entry.DutId, entry.Attempts));
            Assert.Contains("A/B", File.ReadAllText(State("A_B")));
        }

        db.Offline = false;
        await using var reopened = new OutboxService(_folder, db);
        var notifications = new List<RunNotification>();
        reopened.Notified += notifications.Add;
        reopened.EnsureLoaded();
        Assert.Equal("A/B", Assert.Single(reopened.Pending).RunId);
        await reopened.RetryNowAsync();
        Assert.Equal("A/B", Assert.Single(db.Runs).RunId);
        Assert.Equal("A/B", Assert.Single(notifications).RunId);
        Assert.Empty(reopened.Pending);
        Assert.False(File.Exists(Data("A_B")));
        Assert.False(File.Exists(State("A_B")));
    }

    [Fact]
    public async Task Dateiname_und_RunId_mit_unterschiedlicher_Identitaet_beruehren_keinen_anderen_Run()
    {
        WriteData("A");
        var wrong = ResultFile.ToBytes(Run("A"));
        File.WriteAllBytes(Data("B"), wrong);
        var db = new InMemoryRunDatabase();
        await using var service = new OutboxService(_folder, db);
        service.EnsureLoaded();
        Assert.Equal("A", Assert.Single(service.Pending).RunId);
        Assert.Equal(wrong, File.ReadAllBytes(Path.Combine(_folder, "defekt", "B.tres")));
        await service.RetryNowAsync();
        Assert.Equal("A", Assert.Single(db.Runs).RunId);
        Assert.Empty(service.Pending);
    }

    private static async Task Until(Func<bool> condition)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(10, cts.Token);
    }

    private sealed class CleanupFailureDatabase(string path) : IRunDatabase
    {
        public InMemoryRunDatabase Inner { get; } = new();
        public string Name => Inner.Name;
        public async Task StoreAsync(ResultRun run, CancellationToken cancellationToken)
        {
            await Inner.StoreAsync(run, cancellationToken);
            if (Inner.StoreCalls != 1) return;
            File.Move(path, path + ".saved");
            Directory.CreateDirectory(path);
        }
    }
}

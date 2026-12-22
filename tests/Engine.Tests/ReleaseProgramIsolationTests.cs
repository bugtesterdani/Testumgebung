using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Testumgebung.Contracts;
using Testumgebung.DatabaseAdapters;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Releases;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.Releases;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class ReleaseProgramIsolationTests
{
    private sealed class RecordingStore(IReleaseStore inner) : IReleaseStore
    {
        public List<string> Reads { get; } = [];
        public string Name => inner.Name;
        public bool CacheExecutionPackages => inner.CacheExecutionPackages;
        public int FullLists { get; private set; }
        public int MetadataLists { get; private set; }
        public Task<IReadOnlyList<ReleaseInfo>> ListAsync(CancellationToken ct = default)
        { FullLists++; return inner.ListAsync(ct); }
        public Task<IReadOnlyList<ReleaseInfo>> ListMetadataAsync(CancellationToken ct = default)
        { MetadataLists++; return inner.ListMetadataAsync(ct); }
        public Task<byte[]> GetPackageAsync(string id, CancellationToken ct = default)
        { Reads.Add(id); return inner.GetPackageAsync(id, ct); }
        public Task CreateAsync(ReleaseInfo info, byte[] package, AuditDraft audit, CancellationToken ct = default) => inner.CreateAsync(info, package, audit, ct);
        public Task<bool> TransitionAsync(ReleaseTransition transition, AuditDraft audit, CancellationToken ct = default) => inner.TransitionAsync(transition, audit, ct);
        public Task AppendAuditAsync(AuditDraft audit, CancellationToken ct = default) => inner.AppendAuditAsync(audit, ct);
        public Task<IReadOnlyList<AuditEntry>> ReadAuditAsync(CancellationToken ct = default) => inner.ReadAuditAsync(ct);
    }

    private static TestProject Project(string name, string version) =>
        new(new TestDefinition(name, version, Group("init"), Group("loop"), Group("fin")));

    private static async Task<ReleaseInfo> InsertAsync(IReleaseStore store, TestProject project, byte[] bytes, DateTimeOffset time)
    {
        var info = new ReleaseInfo(Guid.NewGuid().ToString("N"), project.Definition.Name, project.Definition.Version,
            ReleaseState.Released, ReleasePackage.Sha256(bytes), bytes.Length, "fixture", time, ReleasedAt: time);
        await store.CreateAsync(info, bytes, new AuditDraft(time, "fixture", "fixture", "", info.ReleaseId));
        return info;
    }

    internal static byte[] FuturePackage(TestProject project, DateTimeOffset time, bool unknownBlock = false)
    {
        var (bytes, _) = ReleasePackage.Build(project, "fixture", time);
        using var buffer = new MemoryStream();
        buffer.Write(bytes);
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, true))
        {
            var entry = zip.GetEntry("projekt.tproj.json")!;
            JsonObject json;
            using (var reader = new StreamReader(entry.Open())) json = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
            entry.Delete();
            if (unknownBlock) json["loop"]!["children"]![0]!["block"] = "future.block";
            else json["formatVersion"] = ProjectSerializer.FormatVersion + 1;
            var projectJson = json.ToJsonString();
            using (var writer = new StreamWriter(zip.CreateEntry("projekt.tproj.json").Open(), new UTF8Encoding(false))) writer.Write(projectJson);
            var manifest = zip.GetEntry("manifest.json")!;
            JsonObject manifestJson;
            using (var reader = new StreamReader(manifest.Open())) manifestJson = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
            manifest.Delete();
            // The newer release has consistent checksums; it is incompatible, not corrupt.
            var hashes = ReleasePackage.ComputeEntries(projectJson, project);
            foreach (var item in manifestJson["entries"]!.AsArray())
                if ((string?)item!["area"] == "Ablauf") item["sha256"] = hashes.Single(hash => hash.Area == "Ablauf").Sha256;
            using var manifestWriter = new StreamWriter(zip.CreateEntry("manifest.json").Open(), new UTF8Encoding(false));
            manifestWriter.Write(manifestJson.ToJsonString());
        }
        return buffer.ToArray();
    }

    private static Task<(TestProject Project, ReleaseInfo? Release)> Select(StationViewModel station, AvailableTest selected)
        => (Task<(TestProject, ReleaseInfo?)>)typeof(StationViewModel).GetMethod("LoadTestAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(station, [selected])!;

    [SqliteFact]
    public async Task Future_release_in_shared_database_does_not_block_compatible_program()
    {
        var folder = Path.Combine(Path.GetTempPath(), "release-isolation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var database = new SqlRunDatabase(NativeSqliteFactory.Instance, $"Data Source={Path.Combine(folder, "programs.db")}", new SqliteDialect());
            var store = new RecordingStore(new SwitchableReleaseStore(new SqlReleaseStore(database)));
            var now = DateTimeOffset.UtcNow;
            var compatible = Project("Compatible", "1");
            var good = await InsertAsync(store, compatible, ReleasePackage.Build(compatible, "fixture", now).Bytes, now);
            var future = Project("Future", "2");
            var unsupported = await InsertAsync(store, future, FuturePackage(future, now.AddMinutes(1)), now.AddMinutes(1));
            var feature = Project("Feature", "3");
            feature.Definition.Loop.Add(BlockCatalog.Default.Create(BlockCatalog.Wait, "future", "Future step"));
            var unsupportedFeature = await InsertAsync(store, feature,
                FuturePackage(feature, now.AddMinutes(2), unknownBlock: true), now.AddMinutes(2));
            var runtime = Project("Runtime", "4");
            var mismatch = await InsertAsync(store, runtime, ReleasePackage.Build(runtime, "fixture", now.AddMinutes(2),
                environment: new RuntimeSnapshot([new("FutureRuntime", "99")])).Bytes, now.AddMinutes(2));

            await using var hub = new ReleaseHub(new ReleaseService(store) { ExecutionCacheDirectory = Path.Combine(folder, "cache") });
            await hub.RefreshAsync();
            Assert.Null(hub.Error);
            Assert.Empty(store.Reads);
            Assert.Equal(0, store.FullLists);
            Assert.Equal(1, store.MetadataLists);
            Assert.Equal(4, hub.All.Count);
            var station = new StationViewModel("fixture", () => compatible, new ResourceManager(), releases: hub);
            var options = station.AvailablePrograms;
            Assert.Equal(4, options.Count);

            var loaded = await Select(station, options.Single(option => option.Name == compatible.Definition.Name));
            Assert.Equal(good.ReleaseId, loaded.Release!.ReleaseId);
            Assert.Equal(new[] { good.ReleaseId }, store.Reads);

            store.Reads.Clear();
            var incompatible = await Assert.ThrowsAsync<ReleasePackageException>(() =>
                Select(station, options.Single(option => option.Name == future.Definition.Name)));
            Assert.Contains("Formatversion", incompatible.Message);
            Assert.All(store.Reads, id => Assert.Equal(unsupported.ReleaseId, id));
            Assert.Null(hub.Error);
            store.Reads.Clear();
            var featureError = await Assert.ThrowsAsync<ReleasePackageException>(() =>
                Select(station, options.Single(option => option.Name == feature.Definition.Name)));
            Assert.Contains("future.block", featureError.Message);
            Assert.All(store.Reads, id => Assert.Equal(unsupportedFeature.ReleaseId, id));
            Assert.Null(hub.Error);
            store.Reads.Clear();
            var wrongRuntime = await Assert.ThrowsAsync<ReleasePackageException>(() =>
                Select(station, options.Single(option => option.Name == runtime.Definition.Name)));
            Assert.Contains("FutureRuntime", wrongRuntime.Message);
            Assert.All(store.Reads, id => Assert.Equal(mismatch.ReleaseId, id));
            Assert.Null(hub.Error);

            store.Reads.Clear();
            await station.StartAsync().Within();
            Assert.Equal(good.ReleaseId, station.ActiveRelease!.ReleaseId);
            Assert.NotNull(station.Run);
            Assert.Empty(store.Reads); // The earlier verified local package still matches the DB hash.
            Assert.Equal(0, store.FullLists);
        }
        finally { Directory.Delete(folder, true); }
    }

    [SqliteFact]
    public async Task Database_execution_cache_uses_only_hash_and_survives_restart()
    {
        var folder = Path.Combine(Path.GetTempPath(), "release-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var database = new SqlRunDatabase(NativeSqliteFactory.Instance, $"Data Source={Path.Combine(folder, "programs.db")}", new SqliteDialect());
            var store = new RecordingStore(new SwitchableReleaseStore(new SqlReleaseStore(database)));
            var now = DateTimeOffset.UtcNow;
            var firstProject = Project("Cached", "1");
            var bytes = ReleasePackage.Build(firstProject, "fixture", now).Bytes;
            var first = await InsertAsync(store, firstProject, bytes, now);
            var cacheDirectory = Path.Combine(folder, "cache");
            ReleaseService Service() => new(store) { ExecutionCacheDirectory = cacheDirectory };

            Assert.True((await Service().OpenForExecutionAsync(first)).IsIntact);
            Assert.Equal(new[] { first.ReleaseId }, store.Reads);
            var file = Assert.Single(Directory.GetFiles(cacheDirectory, "*.tpkg"));
            Assert.Equal(first.PackageSha256, ReleasePackage.Sha256(await File.ReadAllBytesAsync(file)));

            // A new service instance has no in-memory package cache. A timestamp change is irrelevant.
            File.SetLastWriteTimeUtc(file, now.UtcDateTime.AddDays(-10));
            store.Reads.Clear();
            var freshMetadata = Assert.Single(await store.ListMetadataAsync());
            Assert.True((await Service().OpenForExecutionAsync(freshMetadata with { PackageSize = 0, CreatedAt = now.AddDays(-20) })).IsIntact);
            Assert.Empty(store.Reads);

            // Corrupt local bytes without changing the length or timestamp.
            var changed = bytes.ToArray();
            changed[changed.Length / 2] ^= 0x01;
            var timestamp = File.GetLastWriteTimeUtc(file);
            await File.WriteAllBytesAsync(file, changed);
            File.SetLastWriteTimeUtc(file, timestamp);
            Assert.True((await Service().OpenForExecutionAsync(first)).IsIntact);
            Assert.Equal(new[] { first.ReleaseId }, store.Reads);
            Assert.Equal(first.PackageSha256, ReleasePackage.Sha256(await File.ReadAllBytesAsync(file)));

            var secondProject = Project("Cached", "2");
            var second = await InsertAsync(store, secondProject, ReleasePackage.Build(secondProject, "fixture", now.AddMinutes(1)).Bytes, now.AddMinutes(1));
            store.Reads.Clear();
            var next = await Service().OpenForExecutionAsync(second);
            Assert.True(next.IsIntact);
            Assert.Equal("2", next.Project.Definition.Version);
            Assert.Equal(new[] { second.ReleaseId }, store.Reads);
            store.Reads.Clear();
            Assert.True((await Service().OpenForExecutionAsync(first with { State = ReleaseState.Archived })).IsIntact);
            await Assert.ThrowsAsync<ReleasePackageException>(() => Service().OpenForExecutionAsync(first with { State = ReleaseState.Draft }));
            Assert.Empty(store.Reads);

            // A cache write failure is not a reason to block a valid online package.
            var blocked = Path.Combine(folder, "not-a-directory");
            await File.WriteAllTextAsync(blocked, "fixture");
            var noCache = new ReleaseService(store) { ExecutionCacheDirectory = blocked };
            Assert.True((await noCache.OpenForExecutionAsync(first)).IsIntact);
            Assert.Equal(new[] { first.ReleaseId }, store.Reads);
        }
        finally { Directory.Delete(folder, true); }
    }

}

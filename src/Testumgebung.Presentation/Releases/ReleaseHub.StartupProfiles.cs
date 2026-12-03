using Testumgebung.Instruments;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Releases;
using Testumgebung.Persistence.Programs;

namespace Testumgebung.Presentation.Releases;

public sealed partial class ReleaseHub
{
    /// <summary>Read intact production packages for safety definitions; do not execute or activate their programs.</summary>
    public async Task<TestProject> LoadStartupProfilesAsync(TestProject fallback, IEnumerable<string> stationIds,
        IReadOnlySet<string> required, Action<Exception> log, CancellationToken ct)
    {
        var all = await Service.ListAsync(ct).ConfigureAwait(false);
        var store = Service.ProgramCatalog;
        var catalog = store is not null && await store.IsReadyAsync(ct).ConfigureAwait(false) ? await store.ReadAsync(ct).ConfigureAwait(false) : null;
        var selected = new List<ReleaseInfo>();
        foreach (var station in stationIds)
        {
            try { if (catalog is not null && ProgramAssignmentResolver.Resolve(catalog, all, station, "") is { } resolved) selected.Add(resolved.Release); }
            catch (Exception ex) { log(ex); }
        }
        if (selected.Count == 0)
            selected.AddRange(all.Where(info => info.State == ReleaseState.Released).GroupBy(info => info.ProjectName)
                .Select(group => group.OrderByDescending(info => info.ReleasedAt).First()));
        var projects = await Task.WhenAll(selected.DistinctBy(info => info.ReleaseId).Select(async info =>
        {
            try
            {
                var opened = await Service.OpenAsync(info, ct).ConfigureAwait(false);
                if (!opened.IsIntact) throw new ReleasePackageException("Geräteprofile: Freigabepaket beschädigt: " + info.ReleaseId);
                return opened.Project;
            }
            catch (Exception ex) { log(ex); return null; }
        })).ConfigureAwait(false);
        return MergeStartupProfiles(fallback, projects.OfType<TestProject>(), required, log);
    }

    public static TestProject MergeStartupProfiles(TestProject fallback, IEnumerable<TestProject> projects,
        IReadOnlySet<string> required, Action<Exception> log)
    {
        var merged = new ProjectSerializer().Clone(fallback);
        foreach (var group in projects.SelectMany(project => project.DeviceProfiles).Where(profile => required.Contains(profile.Adapter)).GroupBy(profile => profile.Adapter))
        {
            merged.DeviceProfiles.RemoveAll(profile => profile.Adapter == group.Key);
            if (group.Select(profile => profile.Signature()).Distinct(StringComparer.Ordinal).Skip(1).Any())
            {
                log(new InvalidOperationException("Widersprüchliche Start-Abschaltprofile für " + group.Key));
                continue; // Never choose arbitrary commands for a shared physical device.
            }
            merged.DeviceProfiles.Add(group.First().Clone());
        }
        return merged;
    }
}

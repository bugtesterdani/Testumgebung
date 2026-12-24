using Testumgebung.Persistence.Stations;
using System.Collections.Concurrent;

namespace Testumgebung.Persistence.Results;

public static class RunTraceFiles
{
    private static readonly ConcurrentDictionary<string, byte> Active = new(StringComparer.OrdinalIgnoreCase);

    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Testumgebung", "aufzeichnung");

    public static string FileName(string station, string program, string runId, DateTimeOffset start)
        => $"{start:yyyyMMdd-HHmmss}_{Safe(station)}_{Safe(program)}_{Safe(runId[^Math.Min(8, runId.Length)..])}.jsonl";

    public static string DiagnosisDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Testumgebung", "diagnose");

    public static string FlightFileName(string runId, DateTimeOffset time)
        => $"{FlightPrefix(runId)}{time:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.jsonl";

    private static string FlightPrefix(string runId)
        => "flugschreiber-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(runId))) + "-";

    private static string Safe(string name)
        => string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));

    public static IEnumerable<string> Secrets(StationSetup setup)
        => setup.Devices.SelectMany(device => device.Options ?? []).Where(option => RunTraceRecorder.IsConfiguredSecret(option.Key)).Select(option => option.Value);

    public static RunTraceRecorder Create(StationSetup setup, string station, string program, string runId, object header)
    {
        var path = Path.Combine(DefaultDirectory, FileName(station, program, runId, DateTimeOffset.Now));
        return CreateAtPath(setup, path, header);
    }

    public static RunTraceRecorder CreateAtPath(StationSetup setup, string path, object header, Action? afterClose = null, Action<string>? error = null, int capacity = 100_000)
    {
        var settings = setup.Diagnose?.Ablaufaufzeichnung ?? new();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Active.TryAdd(path, 0);
        return new RunTraceRecorder(() =>
        {
            Directory.CreateDirectory(directory);
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }, header, Math.Max(1L, settings.MaxDateiMB) * 1024 * 1024, capacity: capacity, secrets: Secrets(setup), error: error, afterClose: () =>
        {
            Active.TryRemove(path, out _);
            Cleanup(directory, settings);
            afterClose?.Invoke();
        });
    }

    /// <summary>Only resolve local trace files inside the configured recording directory.</summary>
    public static string? FindLocalResultTrace(ResultRun run, string? directory = null, string? flightDirectory = null)
        => FindFullTrace(run, directory) ?? FindFlightTrace(run.StationRunId, flightDirectory ?? DiagnosisDirectory);

    private static string? FindFlightTrace(string runId, string directory)
    {
        if (string.IsNullOrWhiteSpace(runId)) return null;
        try
        {
            var prefix = FlightPrefix(runId);
            return Directory.EnumerateFiles(directory, "flugschreiber-*.jsonl")
                .Where(path => Path.GetFileName(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static string? FindFullTrace(ResultRun run, string? directory)
    {
        const string prefix = "Ablaufaufzeichnung aktiv: ";
        var message = run.Events.FirstOrDefault(e => e.Kind == ResultEventKind.Diagnostic &&
            e.Message?.StartsWith(prefix, StringComparison.Ordinal) == true)?.Message;
        if (message is null) return null;
        var end = message.LastIndexOf(" (Platz ", StringComparison.Ordinal);
        if (end <= prefix.Length) return null;
        try
        {
            var file = Path.GetFullPath(message[prefix.Length..end]);
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory ?? DefaultDirectory));
            return string.Equals(Path.GetDirectoryName(file), root, StringComparison.OrdinalIgnoreCase)
                && file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) && File.Exists(file) ? file : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    public static void Cleanup(string directory, RunTraceSettings settings)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            var files = new DirectoryInfo(directory).EnumerateFiles("*.jsonl").OrderBy(file => file.LastWriteTimeUtc).ToArray();
            var total = files.Sum(file => file.Length);
            var cutoff = DateTime.UtcNow.AddDays(-Math.Max(0, settings.AufbewahrungTage));
            var limit = Math.Max(0L, settings.MaxGesamtGB) * 1024 * 1024 * 1024;
            foreach (var file in files)
            {
                if (file.LastWriteTimeUtc >= cutoff && total <= limit) break;
                if (Active.ContainsKey(file.FullName)) continue;
                var length = file.Length;
                // Deny deletion of a live writer (FileShare.Read).
                try { file.Delete(); total -= length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

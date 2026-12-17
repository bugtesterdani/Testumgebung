using Testumgebung.Persistence.Stations;

namespace Testumgebung.Persistence.Results;

public static class RunTraceFiles
{
    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Testumgebung", "aufzeichnung");

    public static string FileName(string station, string program, string runId, DateTimeOffset start)
        => $"{start:yyyyMMdd-HHmmss}_{Safe(station)}_{Safe(program)}_{Safe(runId[..Math.Min(8, runId.Length)])}.jsonl";

    private static string Safe(string name)
        => string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));

    public static IEnumerable<string> Secrets(StationSetup setup)
        => setup.Devices.SelectMany(device => device.Options ?? []).Where(option => RunTraceRecorder.IsSecret(option.Key)).Select(option => option.Value);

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

using System.Diagnostics;
using System.Text.Json;

namespace Testumgebung.Workers;

internal static class ProcessSignalSender
{
    private static readonly SemaphoreSlim Serial = new(1, 1);
    public static IReadOnlyList<ConsoleSignalReply> Send(string host, IReadOnlyList<ConsoleSignalRequest> requests, TimeSpan budget)
    {
        if (requests.Count == 0) return [];
        if (!OperatingSystem.IsWindows()) return requests.Select(request => new ConsoleSignalReply(request.ProcessId, "Windows-Signale", false, "Nicht unter Windows verfügbar.")).ToArray();
        var elapsed = Stopwatch.StartNew();
        if (!Serial.Wait(budget)) return requests.Select(request => new ConsoleSignalReply(request.ProcessId, "Unterbrechungssignale", false, "Zeitlimit: anderer Signalauftrag läuft noch.")).ToArray();
        var directory = Path.Combine(Path.GetTempPath(), "Testumgebung", "interrupt-" + Guid.NewGuid().ToString("N"));
        var input = Path.Combine(directory, "request.json");
        var output = Path.Combine(directory, "result.json");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(input, JsonSerializer.Serialize(requests));
            var start = new ProcessStartInfo(host) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--signal-processes"); start.ArgumentList.Add(input); start.ArgumentList.Add(output);
            using var helper = Process.Start(start) ?? throw new InvalidOperationException("Signalhelfer konnte nicht gestartet werden.");
            if (!helper.WaitForExit((int)Math.Clamp((budget - elapsed.Elapsed).TotalMilliseconds, 0, int.MaxValue)))
            {
                try { helper.Kill(true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception && helper.HasExited) { }
                helper.WaitForExit(500);
                return WithFailure(ReadPublishedReplies(output), requests, "Unterbrechungssignale: Zeitlimit des isolierten Signalhelfers.");
            }
            var replies = ReadPublishedReplies(output);
            if (helper.ExitCode != 0) return WithFailure(replies, requests, "Signalhelfer beendet mit Exitcode " + helper.ExitCode);
            return replies ?? throw new InvalidDataException("Signalhelfer hat kein gültiges Ergebnis geliefert.");
        }
        catch (Exception ex) { return requests.Select(request => new ConsoleSignalReply(request.ProcessId, "Unterbrechungssignale", false, ex.Message)).ToArray(); }
        finally
        {
            Serial.Release();
            try { Directory.Delete(directory, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceWarning("Signalhelfer-Dateien: " + ex.Message); }
        }
    }

    private static ConsoleSignalReply[]? ReadPublishedReplies(string output)
    {
        try { return File.Exists(output) ? JsonSerializer.Deserialize<ConsoleSignalReply[]>(File.ReadAllText(output)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException) { Trace.TraceWarning("Signalergebnis lesen: " + ex.Message); return null; }
    }

    private static IReadOnlyList<ConsoleSignalReply> WithFailure(IReadOnlyList<ConsoleSignalReply>? published,
        IReadOnlyList<ConsoleSignalRequest> requests, string failure)
        => [.. published ?? [], .. requests.Select(request => new ConsoleSignalReply(request.ProcessId, "Unterbrechungssignale", false, failure))];
}

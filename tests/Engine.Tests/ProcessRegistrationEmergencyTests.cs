using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Domain.Processes;
using Testumgebung.Workers;

namespace Testumgebung.Engine.Tests;

public sealed class ProcessRegistrationEmergencyTests
{
    [Theory]
    [InlineData(false, "catalog")]
    [InlineData(true, "catalog")]
    [InlineData(false, "session")]
    [InlineData(true, "session")]
    [InlineData(false, "acknowledged")]
    [InlineData(true, "acknowledged")]
    public async Task Start_between_process_creation_and_registration_cannot_escape_the_emergency(bool proxy, string fence)
    {
        var directory = Path.Combine(Path.GetTempPath(), "late-process-" + Guid.NewGuid().ToString("N"));
        var recordDirectory = Path.Combine(directory, "record");
        Directory.CreateDirectory(recordDirectory);
        var catalog = new ProcessCatalog();
        using var session = new ProcessSession(catalog: catalog);
        var epoch = catalog.CaptureEpoch();
        var executable = proxy
            ? Path.Combine(AppContext.BaseDirectory, "workers", "csharp", "Testumgebung.Workers.CSharp.exe")
            : Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in proxy ? new[] { "--process-proxy" } : new[] { "sleep", "60000" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        using var observer = Process.GetProcessById(process.Id);
        var job = proxy ? ProcessJob.Attach(process) : null;
        var request = new ProcessLaunch(ExternalProcessKind.Executable, executable, [], AppContext.BaseDirectory,
            new Dictionary<string, string>(), Bound: true, CaptureOutput: false);
        var record = new ExternalProcessRecord(process, job, recordDirectory, "owner", request, "late-session", "");
        var released = false;
        try
        {
            // Reproduce the exact interleaving: the OS process exists, but the batch sees no registration yet.
            if (fence == "session") session.EnterEmergency();
            else catalog.Fence();
            Assert.Empty(catalog.TerminateAll(TimeSpan.Zero));
            if (fence == "acknowledged") catalog.Acknowledge();
            Assert.False(observer.HasExited);
            Assert.Throws<EmergencyStopException>(() => catalog.Register(record, epoch, () => fence != "session"));

            released = true;
            session.ReleaseFailedStart(record, registered: false);
            await observer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await record.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            catalog.TerminateAll(TimeSpan.Zero); // Also verify cleanup of a record rejected before publication.
            var watch = Stopwatch.StartNew();
            while (Directory.Exists(recordDirectory) && watch.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10);
            Assert.False(Directory.Exists(recordDirectory));
        }
        finally
        {
            if (!released) session.ReleaseFailedStart(record, registered: false);
            if (!observer.HasExited) { observer.Kill(true); await observer.WaitForExitAsync(); }
            catalog.TerminateAll(TimeSpan.Zero);
            Directory.Delete(directory, true);
        }
    }
}

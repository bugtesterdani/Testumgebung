using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Testumgebung.Contracts;
using Testumgebung.Hardware;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;

namespace Testumgebung.Engine.Tests;

public sealed class SafetyDiagnosisTests
{
    private static SafetyDiagnosis Diagnosis()
    {
        var frame = new ExecutionFrame("measure", "Messung", "Loop/Messung", 2, false, false, null);
        return new(new(EmergencyTrigger.Watchdog, DateTimeOffset.UtcNow, "A", "Oberfläche blockiert"),
            TimeSpan.FromSeconds(5), "1.4.4", [new("A", "run", "Programm", "V1", 123, [frame], frame)],
            [new(1, DateTimeOffset.UtcNow, null, "run", "A", "Quelle", "scpi", "READ?", false, null)]);
    }

    [Fact]
    public void JsonContainsCauseBacklogStackAndOpenDeviceOperation()
    {
        string? path = null, json = null;
        var errors = new List<Exception>();
        new SafetyDiagnosisWriter("diagnose", errors.Add, (p, value) => { path = p; json = value; }).Write(Diagnosis());
        Assert.Empty(errors);
        Assert.StartsWith("notabschaltung-", Path.GetFileName(path!));
        using var document = JsonDocument.Parse(json!);
        var root = document.RootElement;
        Assert.Equal("Oberfläche blockiert", root.GetProperty("Cause").GetProperty("Message").GetString());
        Assert.Equal("Watchdog", root.GetProperty("Cause").GetProperty("Trigger").GetString());
        Assert.Equal(123, root.GetProperty("Stations")[0].GetProperty("EventBacklog").GetInt32());
        Assert.Equal("measure", root.GetProperty("Stations")[0].GetProperty("Stack")[0].GetProperty("NodeId").GetString());
        Assert.Equal("READ?", root.GetProperty("OpenAccesses")[0].GetProperty("Operation").GetString());
        Assert.Equal("Quelle", root.GetProperty("OpenAccesses")[0].GetProperty("Resource").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailingOrHangingWriterDoesNotPreventEmergencyCompletion(bool hanging)
    {
        using var release = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        var errors = new ConcurrentQueue<Exception>();
        var writer = new SafetyDiagnosisWriter("diagnose", errors.Enqueue, (_, _) =>
        {
            try { if (hanging) release.Wait(); else throw new IOException("Schreibfehler"); }
            finally { exited.Set(); }
        }, TimeSpan.FromMilliseconds(50));
        var coordinator = new StationCoordinator(new StationSetup(), new ResourceManager());
        var emergency = new EmergencyStop(coordinator, () => { }, errors.Enqueue) { AfterShutdown = _ => writer.Write(Diagnosis()) };
        try
        {
            var elapsed = Stopwatch.StartNew();
            emergency.Trigger(Diagnosis().Cause);
            await emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(3));
            Assert.Empty(emergency.Result!.Problems);
            Assert.Contains(errors, error => hanging ? error is TimeoutException : error is IOException);
        }
        finally { release.Set(); Assert.True(exited.Wait(TimeSpan.FromSeconds(2))); }
    }

    [Fact]
    public void FailedLoggerDoesNotEscapeWriterThread()
    {
        var writer = new SafetyDiagnosisWriter("diagnose", _ => throw new IOException("Logger"),
            (_, _) => throw new IOException("Writer"));
        writer.Write(Diagnosis());
    }

    [Fact]
    public void WriterCreatesUniqueFilesInRequestedDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "watchdog-" + Guid.NewGuid().ToString("N"));
        try
        {
            var writer = new SafetyDiagnosisWriter(directory, error => throw error);
            writer.Write(Diagnosis()); writer.Write(Diagnosis());
            Assert.Equal(2, Directory.GetFiles(directory, "notabschaltung-*.json").Length);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}

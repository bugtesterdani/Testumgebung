using System.Diagnostics;
using System.Text.Json.Nodes;
using Testumgebung.Contracts;
using Testumgebung.Domain.Code;
using Testumgebung.Domain.Processes;
using Testumgebung.Workers;

namespace Testumgebung.Engine.Tests;

public sealed class WorkerEmergencyTests
{
    [Fact]
    public async Task Emergency_grace_overrides_a_code_blocks_abort_timeout()
    {
        using var runtime = new CodeRuntime(new() { WorkerDirectory = Path.Combine(AppContext.BaseDirectory, "workers") });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var code = Testumgebung.Engine.Blocks.BlockCatalog.Default.Create(Testumgebung.Engine.Blocks.BlockCatalog.Code, "code", "code",
            new Dictionary<string, string> { ["Sprache"] = "C#", ["Quelltext"] = "Log(\"ready\"); while (true) { System.Threading.Thread.Sleep(10); }", ["Timeout"] = "0.01" });
        var run = new TestRun(Kit.Test(Kit.Group("loop").Add(code)), new() { CodeRuntime = runtime });
        run.EventRaised += item => { if (item is Diagnostic { Message: "ready" }) entered.TrySetResult(); };
        var running = run.RunAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            runtime.PrepareEmergencyStop();
            run.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "test"));
            var watch = Stopwatch.StartNew();
            var results = runtime.EmergencyStop(TimeSpan.FromMilliseconds(700));
            Assert.Contains(results, result => result.Status == ProcessTerminationStatus.Killed);
            Assert.InRange(watch.Elapsed.TotalSeconds, .6, 3);
            Assert.Equal(Testumgebung.Contracts.ResultRating.Error, (await running.WaitAsync(TimeSpan.FromSeconds(3))).Rating);
        }
        finally { runtime.EmergencyStop(); }
    }

    [Fact]
    public async Task Blocked_stdin_does_not_hold_the_emergency_deadline()
    {
        var directory = Path.Combine(Path.GetTempPath(), "blocked-worker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var ready = Path.Combine(directory, "ready");
        using var worker = WorkerProcess.Start(Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe"),
            ["blocked-worker", ready, Path.Combine(directory, "cleanup")]);
        Task? writer = null;
        try
        {
            await worker.RuntimeInfo.WaitAsync(TimeSpan.FromSeconds(10));
            while (!File.Exists(ready)) await Task.Delay(10);
            writer = Task.Run(() => worker.Send(new JsonObject { ["t"] = new string('x', 10_000_000) }));
            await Task.Delay(200);
            Assert.False(writer.IsCompleted);
            var watch = Stopwatch.StartNew();
            var results = worker.EmergencyStop(TimeSpan.FromMilliseconds(500));
            Assert.Contains(results, result => result.ProcessId == worker.ProcessId && result.Status == ProcessTerminationStatus.Killed);
            Assert.InRange(watch.Elapsed.TotalSeconds, .4, 3);
            Assert.False(worker.IsAlive);
        }
        finally
        {
            worker.EmergencyStop();
            if (writer is not null) { try { await writer.WaitAsync(TimeSpan.FromSeconds(5)); } catch (IOException) { } catch (InvalidOperationException) { } }
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Prepared_runtime_stays_fenced_until_acknowledgement()
    {
        using var runtime = new CodeRuntime(new() { WorkerDirectory = Path.Combine(AppContext.BaseDirectory, "workers") });
        var request = new CodeRequest(CodeLanguage.CSharp, "return Pass();", []);
        Assert.True((await runtime.CompileAsync(request, default)).Success);
        runtime.PrepareEmergencyStop();
        await Assert.ThrowsAsync<EmergencyStopException>(() => runtime.CompileAsync(request, default));
        var results = runtime.EmergencyStop(TimeSpan.FromMilliseconds(500));
        Assert.DoesNotContain(results, result => result.Status == ProcessTerminationStatus.Error);
        await Assert.ThrowsAsync<EmergencyStopException>(() => runtime.CompileAsync(request, default));
        runtime.AcknowledgeEmergencyStop();
        Assert.True((await runtime.CompileAsync(request, default)).Success);
    }
}

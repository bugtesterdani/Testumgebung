using System.Diagnostics;
using System.Text.Json.Nodes;
using Testumgebung.Contracts;
using Testumgebung.Domain.Code;
using Testumgebung.Domain.Processes;
using Testumgebung.Workers;

namespace Testumgebung.Engine.Tests;

public sealed class WorkerEmergencyTests
{
    [Theory]
    [InlineData("absolute")]
    [InlineData("relative")]
    [InlineData("cmd.exe")]
    [InlineData("cmd")]
    [InlineData("missing-p1-2-program")]
    public void Native_worker_launch_resolves_executable_names_before_create_process(string input)
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe");
        var supplied = input switch { "absolute" => fixture, "relative" => Path.GetRelativePath(Environment.CurrentDirectory, fixture), _ => input };
        var method = typeof(WorkerProcess).Assembly.GetType("Testumgebung.Workers.WorkerLaunchPlan")!
            .GetMethod("ResolveExecutable", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var result = (string)method.Invoke(null, [supplied])!;
        if (input.StartsWith("missing", StringComparison.Ordinal)) Assert.Equal(input, result);
        else if (input.StartsWith("cmd", StringComparison.Ordinal)) { Assert.True(Path.IsPathFullyQualified(result)); Assert.True(File.Exists(result)); Assert.Equal("cmd.exe", Path.GetFileName(result)); }
        else Assert.Equal(fixture, result);
    }

    [Theory]
    [InlineData("C#")]
    [InlineData("Python")]
    public async Task Cooperative_cleanup_gets_the_grace_period(string language)
    {
        using var runtime = new CodeRuntime(new() { WorkerDirectory = Path.Combine(AppContext.BaseDirectory, "workers") });
        var cleanup = Path.Combine(Path.GetTempPath(), "worker-cleanup-" + Guid.NewGuid().ToString("N"));
        var path = System.Text.Json.JsonSerializer.Serialize(cleanup);
        var source = language == "C#"
            ? $"try {{ Log(\"ready\"); while (true) {{ ThrowIfCancelled(); System.Threading.Thread.Sleep(10); }} }} finally {{ System.Threading.Thread.Sleep(200); System.IO.File.WriteAllText({path}, \"clean\"); }}"
            : $"import time\ntry:\n    log('ready')\n    while True: time.sleep(0.01)\nfinally:\n    time.sleep(0.2)\n    open({path}, 'w').write('clean')";
        var code = Testumgebung.Engine.Blocks.BlockCatalog.Default.Create(Testumgebung.Engine.Blocks.BlockCatalog.Code, "code", "code",
            new Dictionary<string, string> { ["Sprache"] = language, ["Quelltext"] = source, ["Timeout"] = "120" });
        var run = new TestRun(Kit.Test(Kit.Group("loop").Add(code)), new() { CodeRuntime = runtime });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        run.EventRaised += item => { if (item is Diagnostic { Message: "ready" }) entered.TrySetResult(); };
        var running = run.RunAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            runtime.PrepareEmergencyStop();
            run.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "test"));
            runtime.EmergencyStop(TimeSpan.FromSeconds(1));
            Assert.Equal("clean", File.ReadAllText(cleanup));
            await running.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally { runtime.EmergencyStop(); File.Delete(cleanup); }
    }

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

    [Theory]
    [InlineData(CodeLanguage.CSharp)]
    [InlineData(CodeLanguage.Python)]
    public async Task Prepared_runtime_stays_fenced_until_acknowledgement(CodeLanguage language)
    {
        using var runtime = new CodeRuntime(new() { WorkerDirectory = Path.Combine(AppContext.BaseDirectory, "workers") });
        var request = new CodeRequest(language, language == CodeLanguage.CSharp ? "return Pass();" : "return Pass()", []);
        ICodeRuntime selected = language == CodeLanguage.Python ? runtime.WithPythonEnvironment(null, null) : runtime;
        Assert.True((await selected.CompileAsync(request, default)).Success);
        runtime.PrepareEmergencyStop();
        await Assert.ThrowsAsync<EmergencyStopException>(() => selected.CompileAsync(request, default));
        var results = runtime.EmergencyStop(TimeSpan.FromMilliseconds(500));
        Assert.DoesNotContain(results, result => result.Status == ProcessTerminationStatus.Error);
        await Assert.ThrowsAsync<EmergencyStopException>(() => selected.CompileAsync(request, default));
        runtime.AcknowledgeEmergencyStop();
        Assert.True((await selected.CompileAsync(request, default)).Success);
    }
}

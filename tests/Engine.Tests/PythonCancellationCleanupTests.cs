using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Workers;

namespace Testumgebung.Engine.Tests;

public sealed class PythonCancellationCleanupTests
{
    [Theory]
    [InlineData("sleep")]
    [InlineData("call")]
    [InlineData("poll")]
    public async Task Cooperative_cleanup_survives_later_signals_and_a_reused_worker_can_still_be_interrupted(string api)
    {
        var directory = Path.Combine(Path.GetTempPath(), "python-cancel-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var ready = Path.Combine(directory, "ready");
        var cleaning = Path.Combine(directory, "cleaning");
        var release = Path.Combine(directory, "release");
        var completed = Path.Combine(directory, "completed");
        var nextReady = Path.Combine(directory, "next-ready");
        var nextCancelled = Path.Combine(directory, "next-cancelled");
        var nextCompleted = Path.Combine(directory, "next-completed");
        var workers = Path.Combine(AppContext.BaseDirectory, "workers");
        using var worker = WorkerProcess.Start(CodeRuntimeOptions.ResolvePython(workers), [Path.Combine(workers, "python", "worker.py")]);
        try
        {
            await worker.RuntimeInfo.WaitAsync(TimeSpan.FromSeconds(15));
            var operation = api switch { "sleep" => "sleep(60)", "call" => "log('must cancel before RPC')", _ => "assert cancelled()" };
            var source = $$"""
                import pathlib, time, __main__
                try:
                    pathlib.Path({{JsonSerializer.Serialize(ready)}}).write_text('ready')
                    while __ctx.id not in __main__._cancelled:
                        time.sleep(0.01)
                    {{operation}}
                finally:
                    pathlib.Path({{JsonSerializer.Serialize(cleaning)}}).write_text('cleaning')
                    while not pathlib.Path({{JsonSerializer.Serialize(release)}}).exists():
                        time.sleep(0.01)
                    pathlib.Path({{JsonSerializer.Serialize(completed)}}).write_text('complete')
                """;
            var done = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            worker.Register("first", message => done.TrySetResult(message));
            Invoke(worker, "first", source);
            await FileReady(ready);
            worker.Send(new JsonObject { ["t"] = "cancel", ["id"] = "first" });
            await FileReady(cleaning); // Force cancellation to enter finally BEFORE any OS signal.
            AssertSignals(worker, workers);
            Assert.True(worker.IsAlive, "Ein nachträgliches Signal hat die kooperative Aufräumroutine unterbrochen.");
            File.WriteAllText(release, "continue");
            var result = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("done", (string?)result["t"]);
            Assert.Equal("complete", File.ReadAllText(completed));
            worker.Unregister("first");

            // A pending request alone must not disable SIGINT/SIGBREAK, including after pool reuse.
            Invoke(worker, "second", $$"""
                import pathlib, time, __main__
                try:
                    pathlib.Path({{JsonSerializer.Serialize(nextReady)}}).write_text('ready')
                    while __ctx.id not in __main__._cancelled:
                        time.sleep(0.01)
                    pathlib.Path({{JsonSerializer.Serialize(nextCancelled)}}).write_text('request received')
                    while True:
                        time.sleep(0.01)
                finally:
                    pathlib.Path({{JsonSerializer.Serialize(nextCompleted)}}).write_text('signal cleanup')
                """);
            await FileReady(nextReady);
            worker.Send(new JsonObject { ["t"] = "cancel", ["id"] = "second" });
            await FileReady(nextCancelled);
            AssertSignals(worker, workers);
            await FileReady(nextCompleted);
            Assert.Equal("signal cleanup", File.ReadAllText(nextCompleted));
        }
        finally { worker.EmergencyStop(); Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Background_cancellation_does_not_mask_the_main_threads_signal_interrupt()
    {
        var directory = Path.Combine(Path.GetTempPath(), "python-thread-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var ready = Path.Combine(directory, "ready"); var observed = Path.Combine(directory, "observed"); var completed = Path.Combine(directory, "completed");
        var workers = Path.Combine(AppContext.BaseDirectory, "workers");
        using var worker = WorkerProcess.Start(CodeRuntimeOptions.ResolvePython(workers), [Path.Combine(workers, "python", "worker.py")]);
        try
        {
            await worker.RuntimeInfo.WaitAsync(TimeSpan.FromSeconds(15));
            Invoke(worker, "thread", $$"""
                import pathlib, time, threading, __main__
                def background():
                    try:
                        sleep(60)
                    except __main__.Cancelled:
                        pathlib.Path({{JsonSerializer.Serialize(observed)}}).write_text('background cancelled')
                threading.Thread(target=background).start()
                try:
                    pathlib.Path({{JsonSerializer.Serialize(ready)}}).write_text('ready')
                    while True:
                        time.sleep(0.01)
                finally:
                    pathlib.Path({{JsonSerializer.Serialize(completed)}}).write_text('main cleanup')
                """);
            await FileReady(ready);
            worker.Send(new JsonObject { ["t"] = "cancel", ["id"] = "thread" });
            await FileReady(observed);
            AssertSignals(worker, workers);
            await FileReady(completed);
            Assert.Equal("main cleanup", File.ReadAllText(completed));
        }
        finally { worker.EmergencyStop(); Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Pc_emergency_allows_python_cooperative_sleep_to_finish_cleanup_within_grace()
    {
        var directory = Path.Combine(Path.GetTempPath(), "python-emergency-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var ready = Path.Combine(directory, "ready"); var completed = Path.Combine(directory, "completed");
        using var runtime = new CodeRuntime(new() { WorkerDirectory = Path.Combine(AppContext.BaseDirectory, "workers") });
        var source = $$"""
            import pathlib, time
            try:
                pathlib.Path({{JsonSerializer.Serialize(ready)}}).write_text('ready')
                sleep(60)
            finally:
                time.sleep(0.2)
                pathlib.Path({{JsonSerializer.Serialize(completed)}}).write_text('complete')
            """;
        var code = BlockCatalog.Default.Create(BlockCatalog.Code, "code", "code", new Dictionary<string, string>
            { ["Sprache"] = "Python", ["Quelltext"] = source, ["Timeout"] = "120" });
        var run = new TestRun(Kit.Test(Kit.Group("loop").Add(code)), new() { CodeRuntime = runtime });
        var running = run.RunAsync();
        try
        {
            await FileReady(ready);
            runtime.PrepareEmergencyStop();
            run.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "test"));
            runtime.EmergencyStop(TimeSpan.FromSeconds(2));
            Assert.Equal("complete", File.ReadAllText(completed));
            Assert.Equal(ResultRating.Error, (await running.WaitAsync(TimeSpan.FromSeconds(5))).Rating);
        }
        finally { runtime.EmergencyStop(); Directory.Delete(directory, true); }
    }

    private static void Invoke(WorkerProcess worker, string id, string source) => worker.Send(new JsonObject
        { ["t"] = "invoke", ["id"] = id, ["source"] = source, ["vars"] = new JsonArray(), ["values"] = new JsonObject() });

    private static void AssertSignals(WorkerProcess worker, string workers)
    {
        using var process = Process.GetProcessById(worker.ProcessId);
        var replies = ProcessSignalSender.Send(Path.Combine(workers, "csharp", "Testumgebung.Workers.CSharp.exe"),
            [new(worker.ProcessId, worker.ProcessId, process.StartTime.ToUniversalTime().Ticks)], TimeSpan.FromSeconds(2));
        Assert.Contains(replies, reply => reply.Sent && reply.Signal == "Ctrl+Break");
        Assert.Contains(replies, reply => reply.Sent && reply.Signal == "Ctrl+C");
    }

    private static async Task FileReady(string file)
    {
        var watch = Stopwatch.StartNew();
        while (!File.Exists(file) || new FileInfo(file).Length == 0)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("Python-Testmarker fehlt: " + file);
            await Task.Delay(10);
        }
    }
}

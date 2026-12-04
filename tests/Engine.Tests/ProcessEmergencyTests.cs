using System.Diagnostics;
using Testumgebung.Domain.Processes;
using Testumgebung.Domain.Definitions;
using Testumgebung.Workers;
using Testumgebung.Hardware;

namespace Testumgebung.Engine.Tests;

public sealed class ProcessEmergencyTests
{
    [Fact]
    public async Task Registered_completed_runs_automatically_share_the_pc_process_catalog()
    {
        var coordinator = new Testumgebung.Persistence.Stations.StationCoordinator(new(), new ResourceManager());
        ProcessSnapshot? launched = null;
        var step = new Testumgebung.Domain.Definitions.StepDefinition("start", "start", new Testumgebung.Engine.Blocks.DelegateAction(context =>
        {
            launched = context.Processes.Start(new(ExternalProcessKind.Executable,
                Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe"), ["sleep", "60000"],
                AppContext.BaseDirectory, new Dictionary<string, string>(), Bound: false), "owner", Path.Combine(AppContext.BaseDirectory, "workers"), null);
            return Task.FromResult(StepOutcome.Pass());
        }));
        var run = new TestRun(Kit.Test(Kit.Group("loop").Add(step)), new() { EmergencyRegistry = coordinator.EmergencyRuns });
        try
        {
            await run.RunAsync();
            Assert.Empty(coordinator.EmergencyRuns.Snapshot());
            using var process = Process.GetProcessById(launched!.ProcessId);
            Assert.False(process.HasExited);
            var emergency = new Testumgebung.Presentation.EmergencyStop(coordinator, () => { }, _ => { });
            emergency.Trigger(new(Testumgebung.Contracts.EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "test"));
            var result = await emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.True(process.HasExited);
            Assert.Contains(result.Processes, item => item.ProcessId == launched.ProcessId);
            Assert.Empty(result.Problems);
        }
        finally { coordinator.Processes.TerminateAll(TimeSpan.Zero); }
    }

    [Fact]
    public async Task Pc_shutdown_includes_both_lifetime_modes_and_completed_sessions()
    {
        var coordinator = new Testumgebung.Persistence.Stations.StationCoordinator(new(), new ResourceManager());
        var sessions = new[] { new ProcessSession(catalog: coordinator.Processes), new ProcessSession(catalog: coordinator.Processes) };
        var processes = new List<Process>();
        try
        {
            for (var index = 0; index < sessions.Length; index++)
            {
                var started = sessions[index].Start(new(ExternalProcessKind.Executable,
                    Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe"), ["sleep", "60000"],
                    AppContext.BaseDirectory, new Dictionary<string, string>(), Bound: index == 0), "owner",
                    Path.Combine(AppContext.BaseDirectory, "workers"), null);
                processes.Add(Process.GetProcessById(started.ProcessId));
            }
            sessions[1].Dispose(); // No live run is needed to retain independent processes.
            Assert.False(processes[1].HasExited);
            var emergency = new Testumgebung.Presentation.EmergencyStop(coordinator, () => { }, _ => { });
            emergency.Trigger(new(Testumgebung.Contracts.EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "test"));
            var result = await emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(8));
            foreach (var process in processes)
            {
                Assert.True(process.HasExited);
                Assert.Contains(result.Processes, item => item.ProcessId == process.Id);
            }
            Assert.Empty(result.Problems);
            Assert.True(emergency.Acknowledge("Werker", "geprüft"));
            Assert.False(coordinator.Processes.EmergencyBlocked);
        }
        finally
        {
            coordinator.Processes.TerminateAll(TimeSpan.Zero);
            foreach (var session in sessions) session.Dispose();
            foreach (var process in processes) process.Dispose();
        }
    }

    [Theory]
    [InlineData("break", true)]
    [InlineData("break", false)]
    [InlineData("window", true)]
    [InlineData("window", false)]
    public async Task Graceful_signals_reach_bound_and_independent_targets(string mode, bool bound)
    {
        var directory = Path.Combine(Path.GetTempPath(), "process-signal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var ready = Path.Combine(directory, "ready"); var cleanup = Path.Combine(directory, "cleanup");
        var catalog = new ProcessCatalog();
        using var session = new ProcessSession(catalog: catalog);
        var probe = Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe");
        try
        {
            session.Start(new(ExternalProcessKind.Executable, probe, ["interrupt", mode, ready, cleanup], AppContext.BaseDirectory,
                new Dictionary<string, string>(), Bound: bound), "owner", Path.Combine(AppContext.BaseDirectory, "workers"), null);
            await Ready(ready);
            var pid = int.Parse(File.ReadAllText(ready));
            var results = catalog.TerminateAll(TimeSpan.FromSeconds(2));
            var target = Assert.Single(results, result => result.ProcessId == pid);
            Assert.True(target.Status == ProcessTerminationStatus.ExitedOnSignal, string.Join("; ", results.Select(result => result + " " + string.Join(", ", result.Signals))));
            Assert.Equal(mode == "break" ? "Ctrl+Break" : "WM_CLOSE", File.ReadAllText(cleanup));
            Assert.Contains(target.Signals, signal => signal.Sent && signal.Signal == (mode == "break" ? "Ctrl+Break" : "WM_CLOSE"));
        }
        finally { catalog.TerminateAll(TimeSpan.Zero); Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Python_gets_keyboard_interrupt_and_can_write_cleanup()
    {
        var directory = Path.Combine(Path.GetTempPath(), "python-signal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var ready = Path.Combine(directory, "ready"); var cleanup = Path.Combine(directory, "cleanup");
        var file = Path.Combine(directory, "cleanup.py");
        File.WriteAllText(file, """
            import os, sys, signal, time
            signal.signal(signal.SIGBREAK, signal.SIG_IGN)
            open(sys.argv[1], 'w').write(str(os.getpid()))
            try:
                while True: time.sleep(0.01)
            except KeyboardInterrupt:
                open(sys.argv[2], 'w').write('KeyboardInterrupt')
            """);
        var catalog = new ProcessCatalog();
        using var session = new ProcessSession(catalog: catalog);
        try
        {
            session.Start(new(ExternalProcessKind.Python, file, [ready, cleanup], AppContext.BaseDirectory,
                new Dictionary<string, string>(), Bound: false), "owner", Path.Combine(AppContext.BaseDirectory, "workers"), null);
            await Ready(ready);
            var pid = int.Parse(File.ReadAllText(ready));
            var result = Assert.Single(catalog.TerminateAll(TimeSpan.FromSeconds(2)), result => result.ProcessId == pid);
            Assert.Equal(ProcessTerminationStatus.ExitedOnSignal, result.Status);
            Assert.Equal("KeyboardInterrupt", File.ReadAllText(cleanup));
            Assert.Contains(result.Signals, signal => signal.Signal == "Ctrl+C" && signal.Sent);
        }
        finally { catalog.TerminateAll(TimeSpan.Zero); Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ignored_signals_end_with_a_hard_kill_of_the_whole_tree(bool bound)
    {
        var directory = Path.Combine(Path.GetTempPath(), "hard-signal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var ready = Path.Combine(directory, "ready"); var cleanup = Path.Combine(directory, "cleanup");
        var catalog = new ProcessCatalog();
        using var session = new ProcessSession(catalog: catalog);
        var probe = Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe");
        try
        {
            session.Start(new(ExternalProcessKind.Executable, probe, ["interrupt", "tree", ready, cleanup], AppContext.BaseDirectory,
                new Dictionary<string, string>(), Bound: bound), "owner", Path.Combine(AppContext.BaseDirectory, "workers"), null);
            await Ready(ready); await Ready(ready + ".child");
            var pids = new[] { int.Parse(File.ReadAllText(ready)), int.Parse(File.ReadAllText(ready + ".child")) };
            var elapsed = Stopwatch.StartNew();
            var results = catalog.TerminateAll(TimeSpan.FromSeconds(1));
            foreach (var pid in pids)
            {
                var result = Assert.Single(results, result => result.ProcessId == pid);
                Assert.Equal(ProcessTerminationStatus.Killed, result.Status);
                Assert.Contains(result.Signals, signal => signal.Signal == "Ctrl+Break");
            }
            Assert.InRange(elapsed.Elapsed.TotalSeconds, .9, 4);
        }
        finally { catalog.TerminateAll(TimeSpan.Zero); Directory.Delete(directory, true); }
    }

    private static async Task Ready(string file)
    {
        var timeout = Stopwatch.StartNew();
        while (!File.Exists(file) || new FileInfo(file).Length == 0)
        {
            if (timeout.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Fixture nicht bereit: " + file);
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Catalog_retains_independent_process_after_session_disposal()
    {
        var catalog = new ProcessCatalog();
        var session = new ProcessSession(catalog: catalog);
        var probe = Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe");
        var started = session.Start(new(ExternalProcessKind.Executable, probe, ["sleep", "60000"], AppContext.BaseDirectory,
            new Dictionary<string, string>(), Bound: false), "completed-run", Path.Combine(AppContext.BaseDirectory, "workers"), null);
        using var process = Process.GetProcessById(started.ProcessId);
        try
        {
            session.Dispose();
            Assert.False(process.HasExited);
            var results = catalog.TerminateAll(TimeSpan.Zero);
            Assert.Contains(results, result => result.ProcessId == started.ProcessId);
            Assert.DoesNotContain(results, result => result.Status == ProcessTerminationStatus.Error);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { if (!process.HasExited) process.Kill(true); session.Dispose(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Processes_without_output_capture_still_receive_signals(bool bound)
    {
        var directory = Path.Combine(Path.GetTempPath(), "no-capture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var ready = Path.Combine(directory, "ready"); var cleanup = Path.Combine(directory, "cleanup");
        var catalog = new ProcessCatalog();
        using var session = new ProcessSession(catalog: catalog);
        try
        {
            session.Start(new(ExternalProcessKind.Executable, Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe"),
                ["interrupt", "break", ready, cleanup], AppContext.BaseDirectory, new Dictionary<string, string>(), Bound: bound, CaptureOutput: false),
                "owner", Path.Combine(AppContext.BaseDirectory, "workers"), null);
            await Ready(ready);
            catalog.TerminateAll(TimeSpan.FromSeconds(1));
            Assert.Equal("Ctrl+Break", File.ReadAllText(cleanup));
        }
        finally { catalog.TerminateAll(TimeSpan.Zero); Directory.Delete(directory, true); }
    }
}

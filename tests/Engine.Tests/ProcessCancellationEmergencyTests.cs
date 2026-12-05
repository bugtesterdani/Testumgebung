using System.Diagnostics;
using Testumgebung.Domain.Processes;
using Testumgebung.Workers;

namespace Testumgebung.Engine.Tests;

public sealed class ProcessCancellationEmergencyTests
{
    [Theory]
    [InlineData("wait", "session", "break")]
    [InlineData("output", "session", "break")]
    [InlineData("send", "session", "break")]
    [InlineData("wait", "catalog", "break")]
    [InlineData("output", "catalog", "break")]
    [InlineData("send", "catalog", "break")]
    [InlineData("wait", "session", "ignore")]
    [InlineData("output", "session", "ignore")]
    [InlineData("send", "session", "ignore")]
    [InlineData("wait", "catalog", "ignore")]
    [InlineData("output", "catalog", "ignore")]
    [InlineData("send", "catalog", "ignore")]
    public async Task Emergency_cancellation_leaves_signals_and_hard_stop_to_the_batch(string operation, string fence, string mode)
    {
        using var fixture = new Fixture(mode, bound: true);
        using var cancel = new CancellationTokenSource();
        await fixture.Ready();
        var pending = fixture.Pending(operation, cancel.Token);
        await Task.Delay(100);
        Assert.False(pending.IsCompleted);

        // The coordinator fences first, cancels the run next, and only then starts the batch.
        if (fence == "session") fixture.Session.EnterEmergency();
        else fixture.Catalog.Fence();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(fixture.Process.HasExited);
        Assert.False(fixture.Session.Snapshot(fixture.Handle).Stopped);
        fixture.Session.CloseOwner("owner");
        fixture.Session.Dispose();
        Assert.False(fixture.Process.HasExited);

        var watch = Stopwatch.StartNew();
        var results = fixture.Catalog.TerminateAll(TimeSpan.FromSeconds(1));
        var target = Assert.Single(results, result => result.ProcessId == fixture.TargetId);
        Assert.Contains(target.Signals, signal => signal.Signal == "Ctrl+Break" && signal.Sent);
        if (mode == "break")
        {
            Assert.Equal(ProcessTerminationStatus.ExitedOnSignal, target.Status);
            Assert.Equal("Ctrl+Break", File.ReadAllText(fixture.Cleanup));
        }
        else
        {
            Assert.Equal(ProcessTerminationStatus.Killed, target.Status);
            Assert.InRange(watch.Elapsed.TotalSeconds, .9, 5);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ordinary_cancellation_of_blocked_input_still_only_stops_bound_processes(bool bound)
    {
        using var fixture = new Fixture("ignore", bound);
        using var cancel = new CancellationTokenSource();
        await fixture.Ready();
        var pending = fixture.Pending("send", cancel.Token);
        await Task.Delay(100);
        Assert.False(pending.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        if (bound) await fixture.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        else Assert.False(fixture.Process.HasExited);
        Assert.Equal(bound, fixture.Session.Snapshot(fixture.Handle).Stopped);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "process-cancel-" + Guid.NewGuid().ToString("N"));
        public ProcessCatalog Catalog { get; } = new();
        public ProcessSession Session { get; }
        public string Handle { get; }
        public Process Process { get; }
        public string Cleanup => Path.Combine(_directory, "cleanup");
        public int TargetId { get; private set; }

        public Fixture(string mode, bool bound)
        {
            Directory.CreateDirectory(_directory);
            Session = new(catalog: Catalog);
            var started = Session.Start(new(ExternalProcessKind.Executable,
                Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe"),
                ["interrupt", mode, Path.Combine(_directory, "ready"), Cleanup], AppContext.BaseDirectory,
                new Dictionary<string, string>(), Bound: bound), "owner", Path.Combine(AppContext.BaseDirectory, "workers"), null);
            Handle = started.Handle;
            Process = Process.GetProcessById(started.ProcessId);
        }

        public async Task Ready()
        {
            var file = Path.Combine(_directory, "ready");
            var watch = Stopwatch.StartNew();
            while (!File.Exists(file) || new FileInfo(file).Length == 0)
            {
                if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Prozessfixture nicht bereit.");
                await Task.Delay(10);
            }
            TargetId = int.Parse(File.ReadAllText(file));
        }

        public Task Pending(string operation, CancellationToken token) => operation switch
        {
            "wait" => Session.WaitAsync(Handle, TimeSpan.FromSeconds(30), token),
            "output" => Session.WaitForOutputAsync(Handle, "never", false, ProcessOutputStream.StandardOutput, TimeSpan.FromSeconds(30), token),
            _ => Session.SendAsync(Handle, new string('x', 10_000_000), false, TimeSpan.FromSeconds(30), token)
        };

        public void Dispose()
        {
            Catalog.TerminateAll(TimeSpan.Zero);
            Session.Dispose();
            Process.Dispose();
            Directory.Delete(_directory, true);
        }
    }
}

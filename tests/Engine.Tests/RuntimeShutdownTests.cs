using System.Collections.Concurrent;
using System.Diagnostics;
using Testumgebung.Presentation;

namespace Testumgebung.Engine.Tests;

public sealed class RuntimeShutdownTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Hanging_completion_still_shuts_down_and_cleans_up_within_budget(bool force)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lifecycle = new RuntimeShutdown(() => calls.Add("abort"), () => completion.Task,
            () => { calls.Add("safe"); return Task.FromResult<IReadOnlyList<string>>([]); },
            () => { calls.Add("cleanup"); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(force ? 5000 : 80));
        var elapsed = Stopwatch.StartNew();
        var task = lifecycle.RunAsync(stop.Task, _ => { });
        if (force) stop.SetResult();
        var result = await task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(result.Incomplete);
        Assert.InRange(elapsed.Elapsed.TotalSeconds, 0, 2);
        Assert.Equal(new[] { "abort", "safe", "cleanup" }, calls);
        var snapshot = result.Problems.ToArray();
        completion.SetException(new IOException("später Abschlussfehler"));
        await Task.Delay(20);
        Assert.Equal(snapshot, result.Problems);
    }

    [Theory]
    [InlineData("abort")]
    [InlineData("completion")]
    [InlineData("safe")]
    [InlineData("cleanup")]
    [InlineData("status")]
    public async Task Exceptions_never_skip_the_safe_state_attempt(string failure)
    {
        var safe = 0;
        var cleanup = 0;
        void Fail(string stage) { if (failure == stage) throw new IOException(stage); }
        var lifecycle = new RuntimeShutdown(() => Fail("abort"), () => { Fail("completion"); return Task.CompletedTask; },
            () => { Interlocked.Increment(ref safe); Fail("safe"); return Task.FromResult<IReadOnlyList<string>>([]); },
            () => { Interlocked.Increment(ref cleanup); Fail("cleanup"); return Task.CompletedTask; });
        var result = await lifecycle.RunAsync(new TaskCompletionSource().Task, _ => Fail("status"));
        Assert.Equal(1, safe);
        Assert.Equal(1, cleanup);
        Assert.Contains(result.Problems, text => text.Contains(failure));
    }

    [Fact]
    public async Task Synchronous_safe_state_and_cleanup_hangs_are_bounded()
    {
        using var release = new ManualResetEventSlim();
        var lifecycle = new RuntimeShutdown(() => { }, () => Task.CompletedTask,
            () => { release.Wait(); return Task.FromResult<IReadOnlyList<string>>([]); },
            () => { release.Wait(); return Task.CompletedTask; }, safetyBudget: TimeSpan.FromMilliseconds(70), cleanupBudget: TimeSpan.FromMilliseconds(70));
        try
        {
            var result = await lifecycle.RunAsync(new TaskCompletionSource().Task, _ => { }).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(result.Incomplete);
            Assert.Equal(2, result.Problems.Count);
            Assert.All(result.Problems, text => Assert.Contains("Zeitlimit", text));
        }
        finally { release.Set(); }
    }

    [Fact]
    public void Emergency_uses_an_independent_thread_and_a_total_budget()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        var caller = Environment.CurrentManagedThreadId;
        var worker = caller;
        var elapsed = Stopwatch.StartNew();
        try
        {
            Assert.False(RuntimeShutdown.Emergency(() =>
            {
                worker = Environment.CurrentManagedThreadId;
                entered.Set(); release.Wait();
                return Task.FromResult<IReadOnlyList<string>>([]);
            }, _ => { }, budget: TimeSpan.FromMilliseconds(80)));
            Assert.True(entered.IsSet);
            Assert.NotEqual(caller, worker);
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(1));
        }
        finally { release.Set(); }
    }

    [Fact]
    public void Emergency_logs_cause_and_device_errors_and_survives_logging_errors()
    {
        var errors = new ConcurrentQueue<Exception>();
        var cause = new IOException("Absturz");
        Assert.True(RuntimeShutdown.Emergency(() => Task.FromResult<IReadOnlyList<string>>(["Gerät X"]), errors.Enqueue, cause));
        Assert.Contains(cause, errors);
        Assert.Contains(errors, error => error.Message == "Gerät X");
        var attempted = false;
        Assert.True(RuntimeShutdown.Emergency(() => { attempted = true; throw new IOException("Treiber"); }, _ => throw new IOException("Log"), cause));
        Assert.True(attempted);
    }

    [Fact]
    public void Blocked_logging_does_not_prevent_emergency_shutdown_or_extend_the_budget()
    {
        using var release = new ManualResetEventSlim();
        using var attempted = new ManualResetEventSlim();
        try
        {
            var elapsed = Stopwatch.StartNew();
            Assert.False(RuntimeShutdown.Emergency(() =>
            {
                attempted.Set(); return Task.FromResult<IReadOnlyList<string>>([]);
            }, _ => release.Wait(), new IOException("Absturz"), TimeSpan.FromMilliseconds(100)));
            Assert.True(attempted.IsSet);
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(1));
        }
        finally { release.Set(); }
    }
}

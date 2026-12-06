using Testumgebung.Instruments;

namespace Testumgebung.Engine.Tests;

public sealed class SessionReleaseRetryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_exclusive_release_remains_reachable_for_preempt_or_dispose_retry(bool dispose)
    {
        var fail = true; var closes = 0;
        var sessions = new PreemptibleSession<object>(() => new(), (_, _) => { closes++; if (fail) throw new IOException("transient close"); }, requiresClosed: true);
        var old = sessions.Value;
        Assert.Throws<IOException>(() => sessions.Preempt("Fixture"));
        Assert.Throws<InstrumentException>(() => sessions.Value);
        Assert.Throws<IOException>(() => sessions.RetryPending());
        Assert.Equal(2, closes);
        fail = false;
        if (dispose) sessions.DisposeCurrent(_ => throw new Exception("There is no new resource yet"));
        else sessions.Preempt("Retry");
        Assert.Equal(3, closes);
        Assert.NotSame(old, sessions.Value);
        sessions.DisposeCurrent(_ => { }); sessions.RetryPending();
        Assert.Equal(3, closes);
    }

    [Fact]
    public void Failure_on_one_retained_generation_does_not_skip_other_generations_or_current_disposal()
    {
        var next = 0; var failures = new HashSet<int> { 0, 1 };
        var calls = new List<int>();
        var sessions = new PreemptibleSession<Resource>(() => new(next++), (resource, _) =>
        {
            calls.Add(resource.Id);
            if (failures.Contains(resource.Id)) throw new IOException("close " + resource.Id);
        });
        _ = sessions.Value;
        Assert.Throws<IOException>(() => sessions.Preempt("first"));
        _ = sessions.Value;
        var both = Assert.Throws<InstrumentException>(() => sessions.Preempt("second"));
        Assert.Equal(2, Assert.IsType<AggregateException>(both.InnerException).InnerExceptions.Count);
        var current = sessions.Value;
        failures.Remove(1);
        var disposed = new List<int>();
        Assert.Throws<IOException>(() => sessions.DisposeCurrent(resource => disposed.Add(resource.Id)));
        Assert.Equal(new[] { current.Id }, disposed);
        Assert.Contains(1, calls);
        failures.Clear(); sessions.DisposeCurrent(resource => disposed.Add(resource.Id));
        Assert.Single(disposed);
        Assert.Equal(3, sessions.Value.Id);
        sessions.DisposeCurrent(_ => { });
    }

    [Fact]
    public async Task Busy_release_is_not_started_twice_or_reported_as_disposed()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var closes = 0;
        var sessions = new PreemptibleSession<object>(() => new(), (_, _) => { Interlocked.Increment(ref closes); entered.Set(); release.Wait(); }, requiresClosed: true);
        _ = sessions.Value;
        var closing = Task.Run(() => sessions.Preempt("Fixture"));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            Assert.Throws<InstrumentException>(() => sessions.RetryPending());
            Assert.Throws<InstrumentException>(() => sessions.DisposeCurrent(_ => { }));
            Assert.Equal(1, closes);
            release.Set(); await closing.WaitAsync(TimeSpan.FromSeconds(2));
            _ = sessions.Value;
            sessions.DisposeCurrent(_ => { });
            Assert.Equal(1, closes);
        }
        finally { release.Set(); }
    }

    private sealed record Resource(int Id);
}

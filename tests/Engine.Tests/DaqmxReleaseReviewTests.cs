using System.Reflection;
using System.Runtime.ExceptionServices;
using Testumgebung.Contracts;
using Testumgebung.Hardware;
using Testumgebung.Instruments;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;

namespace Testumgebung.Engine.Tests;

public sealed class DaqmxReleaseReviewTests
{
    [Fact]
    public async Task Failed_task_retry_does_not_interfere_with_a_healthy_normal_clear_in_progress()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var native = DispatchProxy.Create<IDaqmxApi, Api>(); var probe = (Api)(object)native;
        var api = new PreemptibleDaqmxApi(native); var task = api.CreateTask("first");
        probe.BeforeClear = _ => { entered.Set(); release.Wait(); };
        var clearing = Task.Run(() => api.ClearTask(task));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            api.RetryRetired();
            Assert.Equal(1, probe.Clears);
            release.Set(); await clearing.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(0, probe.Simulator.OpenTasks);
        }
        finally { release.Set(); }
    }
    [Fact]
    public void One_failed_task_does_not_skip_other_native_tasks()
    {
        var native = DispatchProxy.Create<IDaqmxApi, Api>(); var probe = (Api)(object)native;
        var api = new PreemptibleDaqmxApi(native);
        _ = api.CreateTask("first"); _ = api.CreateTask("second");
        probe.ClearFailureHandle = probe.Created[0];
        Assert.Throws<InstrumentException>(() => api.Preempt("Fixture"));
        Assert.Equal(2, probe.Clears); Assert.Equal(1, probe.Simulator.OpenTasks);
        probe.ClearFailureHandle = null;
        api.RetryRetired();
        Assert.Equal(3, probe.Clears); Assert.Equal(0, probe.Simulator.OpenTasks);
    }

    [Fact]
    public async Task Failed_waveform_disposal_retains_ao_reference_until_release_retry_succeeds()
    {
        var native = DispatchProxy.Create<IDaqmxApi, Api>(); var probe = (Api)(object)native;
        var driver = new DaqmxDevice("Dev1", native);
        try
        {
            var curve = new OutputCurve("review", 1000, null, [new OutputChannelData("L1", "V", [1.0, 2.0, 3.0])]);
            await driver.LoadAsync("AO", curve, default); await driver.TransferAsync("AO", default); await driver.StartAsync("AO", default);
            probe.FailClear = true;
            Assert.Throws<InstrumentException>(driver.Dispose);
            Assert.NotEqual(0, SafeStateIsolationTests.Field<nint>(driver, "_aoTask"));
            probe.FailClear = false;
            driver.Dispose();
            Assert.Equal(0, SafeStateIsolationTests.Field<nint>(driver, "_aoTask"));
            Assert.Equal(0, probe.Simulator.OpenTasks);
        }
        finally { probe.FailClear = false; driver.Dispose(); }
    }
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Failed_release_is_reported_and_failed_clear_is_retained_for_retry(bool failStop, bool failClear)
    {
        var native = DispatchProxy.Create<IDaqmxApi, Api>(); var probe = (Api)(object)native;
        var api = new PreemptibleDaqmxApi(native);
        var task = api.CreateTask("first");
        probe.FailStop = failStop; probe.FailClear = failClear;
        var error = Assert.Throws<InstrumentException>(() => api.Preempt("Fixture"));
        if (failStop) Assert.Contains("stop failed", error.Message);
        if (failClear) Assert.Contains("clear failed", error.Message);
        Assert.Equal(1, probe.Stops); Assert.Equal(1, probe.Clears);
        Assert.Equal(failClear ? 1 : 0, probe.Simulator.OpenTasks);
        Assert.Throws<InstrumentException>(() => api.CreateDOChan(task, "Dev1/port1/line0"));
        probe.FailStop = probe.FailClear = false;
        api.Preempt("Retry");
        Assert.Equal(failClear ? 2 : 1, probe.Clears);
        Assert.Equal(0, probe.Simulator.OpenTasks);
        api.ClearTask(task);
        Assert.Equal(failClear ? 2 : 1, probe.Clears);
    }

    [Fact]
    public void Normal_clear_failure_remains_available_to_later_preemption()
    {
        var native = DispatchProxy.Create<IDaqmxApi, Api>(); var probe = (Api)(object)native;
        var api = new PreemptibleDaqmxApi(native);
        var task = api.CreateTask("first"); probe.FailClear = true;
        Assert.Throws<InstrumentException>(() => api.ClearTask(task));
        Assert.Equal(1, probe.Simulator.OpenTasks);
        probe.FailClear = false;
        api.Preempt("Retry");
        Assert.Equal(2, probe.Clears); Assert.Equal(0, probe.Simulator.OpenTasks);
    }

    [Fact]
    public async Task Hanging_cleanup_stays_registered_without_concurrent_clear_and_can_finish_late()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var native = DispatchProxy.Create<IDaqmxApi, Api>(); var probe = (Api)(object)native;
        var api = new PreemptibleDaqmxApi(native);
        var task = api.CreateTask("first");
        probe.BeforeClear = _ => { entered.Set(); release.Wait(); };
        var first = Task.Run(() => api.Preempt("Fixture"));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            Assert.Contains("bereits", Assert.Throws<InstrumentException>(() => api.ClearTask(task)).Message);
            Assert.Contains("nicht bestätigt", (await Assert.ThrowsAsync<InstrumentException>(() => first.WaitAsync(TimeSpan.FromSeconds(2)))).Message);
            Assert.Equal(1, probe.Clears);
            release.Set();
            await Until(() => probe.Simulator.OpenTasks == 0);
            api.Preempt("Already completed");
            Assert.Equal(1, probe.Clears);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Coordinator_receives_release_errors_and_safe_state_retries_old_waveform_task()
    {
        var native = DispatchProxy.Create<IDaqmxApi, Api>(); var probe = (Api)(object)native;
        using var driver = new DaqmxDevice("Dev1", native);
        var curve = new OutputCurve("review", 1000, null, [new OutputChannelData("L1", "V", [1.0, 2.0, 3.0])]);
        await driver.LoadAsync("AO", curve, default); await driver.TransferAsync("AO", default); await driver.StartAsync("AO", default);
        Assert.Equal(1, probe.Simulator.OpenTasks);
        var coordinator = new StationCoordinator(new(), new ResourceManager());
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("daq", driver);
        probe.FailStop = probe.FailClear = true;
        var problems = coordinator.PreemptAllEmergency("Fixture");
        Assert.Contains(problems, problem => problem.Contains("stop failed") && problem.Contains("clear failed"));
        Assert.Equal(1, probe.Simulator.OpenTasks);
        using (HardwareExecution.EnterEmergency()) await Assert.ThrowsAsync<InstrumentException>(() => driver.SafeStateAsync(default));
        probe.FailStop = probe.FailClear = false;
        using (HardwareExecution.EnterEmergency()) await driver.SafeStateAsync(default);
        Assert.Equal(0, probe.Simulator.OpenTasks);
        Assert.Equal(0, probe.Simulator.AoValue(0));
    }

    private static async Task Until(Func<bool> condition)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!condition()) await Task.Delay(10, stop.Token);
    }
    public class Api : DispatchProxy
    {
        public readonly SimulatedDaqmxApi Simulator = new(false);
        public volatile bool FailStop, FailClear;
        public int Stops, Clears;
        public nint? ClearFailureHandle;
        public readonly List<nint> Created = [];
        public Action<nint>? BeforeClear;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IDaqmxApi.StopTask))
            {
                Interlocked.Increment(ref Stops);
                if (FailStop) throw new InstrumentException("stop failed");
            }
            if (method.Name == nameof(IDaqmxApi.ClearTask))
            {
                Interlocked.Increment(ref Clears); BeforeClear?.Invoke((nint)args![0]!);
                if (FailClear || ClearFailureHandle == (nint)args![0]!) throw new InstrumentException("clear failed");
            }
            try
            {
                var result = method.Invoke(Simulator, args);
                if (method.Name == nameof(IDaqmxApi.CreateTask)) Created.Add((nint)result!);
                return result;
            }
            catch (TargetInvocationException error) { ExceptionDispatchInfo.Capture(error.InnerException!).Throw(); throw; }
        }
    }
}

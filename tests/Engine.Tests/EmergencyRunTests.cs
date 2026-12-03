using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence.Results;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class EmergencyRunTests
{
    [Theory]
    [InlineData(EmergencyTrigger.Test, false)]
    [InlineData(EmergencyTrigger.Manual, true)]
    public async Task Hanging_run_detaches_with_error_and_rejects_late_hardware_callbacks(EmergencyTrigger trigger, bool operatorAbort)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = new StepDefinition("zombie", "zombie", new DelegateAction(async context =>
        {
            entered.SetResult();
            await release.Task;
            try { await context.WriteAsync("OUT", 1); late.SetResult(null); }
            catch (Exception ex) { late.SetResult(ex); }
            return StepOutcome.Pass();
        }));
        var dut = Group("dut").Add(step); dut.IsDutRun = true; dut.Var("Kennung", VarType.String, "DUT-1");
        dut.ExitGroup = Group("exit").Add(Steps.Rate("exit-step", ResultRating.Pass));
        var run = new TestRun(Test(Group("loop").Add(dut)));
        var recorder = new ResultRecorder(run);
        var results = new List<ResultRun>(); recorder.RunRecorded += results.Add;
        var running = run.RunAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var cause = new EmergencyCause(trigger, DateTimeOffset.UtcNow, "A", "Fixture");
            Assert.True(run.EmergencyStop(cause));
            Assert.False(run.EmergencyStop(cause));
            var status = await running.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.Equal(ResultRating.Error, status.Rating);
            Assert.Equal(operatorAbort, status.OperatorAbort);
            Assert.Equal(EngineState.Completed, run.State);
            Assert.Single(results);
            Assert.Contains(run.Events.OfType<Diagnostic>(), item => item.Message.Contains("Notabschaltung"));
            release.TrySetResult();
            Assert.IsType<EmergencyStopException>(await late.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.DoesNotContain(run.Events.OfType<StepStarted>(), item => item.NodeId == "exit-step");
            Assert.Single(results);
        }
        finally { release.TrySetResult(); }
    }
}

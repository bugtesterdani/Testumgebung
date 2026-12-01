using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

#if DB_PROVIDERS
[Collection("Shared code workers")]
#endif
public sealed class LoopWatchdogCodeTests
{
    [Theory]
    [InlineData("C#", "Read(\"R\"); return NResult();")]
    [InlineData("Python", "read('R')\nreturn NResult()")]
    [InlineData("C++", "Read(\"R\"); return NResult();")]
    public async Task Worker_callbacks_mark_the_current_invocations_frames(string language, string source)
    {
        var step = BlockCatalog.Default.Create(BlockCatalog.Code, "code", parameters: new Dictionary<string, string>
            { ["Sprache"] = language, ["Quelltext"] = source });
        var group = Group("busy").Add(step); group.Repetition = Repetition.Endless;
        var adapter = new SimulationAdapter(); adapter.SetInput("x", 5);
        var run = new TestRun(Test(Group("loop").Add(group)), new TestRunOptions
        {
            Clock = new VirtualClock(), LoopWatchdog = new(Runden: 10),
            Hardware = new HardwareRegistry().Bind("R", adapter, "x"), CodeRuntime = CodeBlockTests.SharedRuntime.Value
        });
        run.EventRaised += item => { if (item is GroupIterationStarted { NodeId: "busy", GroupIteration: 25 }) run.RequestAbort(); };
        var task = run.RunAsync();
        try { await task.WaitAsync(TimeSpan.FromSeconds(60)); }
        finally { if (!task.IsCompleted) { run.RequestAbort(); await task.WaitAsync(TimeSpan.FromSeconds(10)); } }
        Assert.True(run.OperatorAborted);
        Assert.DoesNotContain(run.Events.OfType<Diagnostic>(), e => e.Message.StartsWith("Endlosschleife ohne Fortschritt:", StringComparison.Ordinal));
        Assert.Equal(24, run.Steps("code").Count());
        Assert.All(run.Steps("code"), s => Assert.Equal(ResultRating.NResult, s.Rating));
    }
}

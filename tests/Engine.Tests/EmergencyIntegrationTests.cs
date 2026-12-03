using Testumgebung.Cli;
using Testumgebung.Contracts;
using Testumgebung.Domain.Code;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence;
using Testumgebung.Workers;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class EmergencyIntegrationTests
{
    [Fact]
    public async Task Cli_emergency_detaches_an_uncooperative_step_and_reports_error()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exit = false;
        var loop = Group("loop").Add(new StepDefinition("hang", "hang", new DelegateAction(async _ =>
        { await release.Task; return StepOutcome.Pass(); })));
        loop.ExitGroup = Group("exit").Add(new StepDefinition("forbidden", "forbidden", new DelegateAction(_ =>
        { exit = true; return Task.FromResult(StepOutcome.Pass()); })));
        var path = Path.GetTempFileName();
        File.WriteAllText(path, """
            { "format":"testumgebung.szenario", "formatVersion":1, "name":"Notabschaltung", "project":"test.json",
              "realTime":true, "emergencyAfterSeconds":0.05, "timeoutSeconds":10, "expect":{"status":"ERROR"} }
            """);
        var scenario = Scenario.Load(path);
        var report = new Report();
        using var runtime = new CodeRuntime();
        try
        {
            await ScenarioRunner.RunAsync(scenario, new TestProject(Test(loop)), runtime, report, false).WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(0, report.Failed);
            Assert.Contains(report.Results, result => result.Name == "Gesamtergebnis" && result.Message == "ERROR");
            Assert.False(exit);
        }
        finally { release.TrySetResult(); File.Delete(path); }
    }

    [Fact]
    public async Task Emergency_kills_a_busy_code_worker_and_allows_a_fresh_worker_afterwards()
    {
        using var runtime = new CodeRuntime(new CodeRuntimeOptions
        { WorkerDirectory = Path.Combine(AppContext.BaseDirectory, "workers") });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var code = BlockCatalog.Default.Create(BlockCatalog.Code, "code", "code", new Dictionary<string, string>
        { ["Sprache"] = "C#", ["Quelltext"] = "Log(\"worker-ready\"); while (true) { System.Threading.Thread.Sleep(10); }", ["Timeout"] = "120" });
        var run = new TestRun(Test(Group("loop").Add(code)), new() { CodeRuntime = runtime });
        run.EventRaised += item => { if (item is Diagnostic { Message: "worker-ready" }) entered.TrySetResult(); };
        var running = run.RunAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            run.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "Worker hängt"));
            await Task.Run(runtime.EmergencyStop).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(ResultRating.Error, (await running.WaitAsync(TimeSpan.FromSeconds(1))).Rating);
            var compiled = await runtime.CompileAsync(new(CodeLanguage.CSharp, "return Pass();", []), default).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(compiled.Success, string.Join("; ", compiled.Diagnostics));
        }
        finally { runtime.EmergencyStop(); }
    }
}

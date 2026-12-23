using System.Text;
using System.Text.Json;
using Testumgebung.Contracts;
using Testumgebung.Domain.Scopes;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using static Testumgebung.Engine.Tests.Kit;
using Testumgebung.Persistence.Results;

namespace Testumgebung.Engine.Tests;

public class RunTraceTests
{
    [Fact]
    public void Variable_changes_inherit_context_and_ignore_equal_values()
    {
        var sink = new CollectingSink();
        using var run = RunTrace.Enter(sink);
        using var node = RunTrace.EnterNode("step", "root > step", 2);
        var root = new Scope("root", null, groupId: "root-id");
        root.Define("value", VarType.Int, 0);
        var child = new Scope("child", root, groupId: "child-id");
        child.Set("value", 0);
        child.Set("value", 1);
        var entry = Assert.Single(sink.Entries);
        Assert.Equal("step", entry.Node);
        Assert.Equal(2, entry.Iteration);
        var variable = Assert.IsType<VariableTraceValue>(entry.Payload);
        Assert.Equal("root-id", variable.GroupId);
        Assert.Equal(0L, variable.Old);
        Assert.Equal(1L, variable.New);
    }

    [Fact]
    public async Task Context_flows_to_hardware_task_and_thread()
    {
        var sink = new CollectingSink();
        using var run = RunTrace.Enter(sink);
        Assert.Same(sink, await Testumgebung.Instruments.HardwareExecution.Run(() => RunTrace.Current, CancellationToken.None));
        var result = new TaskCompletionSource<IRunTraceSink?>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() => result.SetResult(RunTrace.Current)).Start();
        Assert.Same(sink, await result.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void Recorder_masks_values_and_writes_ordered_json_lines()
    {
        using var stream = new MemoryStream();
        using var recorder = new RunTraceRecorder(() => stream, new { Program = "demo" }, secrets: ["private-value"]);
        RunTrace.Record(recorder, "variable", new VariableTraceValue("root", "Password", "String", "old-value", "new-value", null));
        RunTrace.Record(recorder, "device", new { Text = "send private-value", Hex = Convert.ToHexString(Encoding.UTF8.GetBytes("private-value")) });
        recorder.Complete("PASS");
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        var text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.DoesNotContain("private-value", text);
        Assert.DoesNotContain(Convert.ToHexString(Encoding.UTF8.GetBytes("private-value")), text);
        Assert.DoesNotContain("old-value", text);
        Assert.DoesNotContain("new-value", text);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        using var first = JsonDocument.Parse(lines[1]);
        using var second = JsonDocument.Parse(lines[2]);
        Assert.Equal(1, first.RootElement.GetProperty("seq").GetInt64());
        Assert.Equal(2, second.RootElement.GetProperty("seq").GetInt64());
        Assert.Contains("PASS", lines[3]);
    }

    [Theory]
    [InlineData("Pin3_Spannung", false, true)]
    [InlineData("Spindel", false, true)]
    [InlineData("pinning", false, true)]
    [InlineData("Messwert", false, false)]
    [InlineData("PIN", true, true)]
    [InlineData("user_pin", true, true)]
    [InlineData("userPin", true, true)]
    [InlineData("adminpin", true, true)]
    [InlineData("mypin", true, true)]
    [InlineData("customerpin", true, true)]
    [InlineData("customerpin2", true, true)]
    [InlineData("customerpincode", true, true)]
    [InlineData("machinePin2", true, true)]
    [InlineData("pinAuth", true, true)]
    [InlineData("pincode", true, true)]
    [InlineData("PINCode", true, true)]
    [InlineData("Pin3_Code", true, true)]
    [InlineData("pin3", true, true)]
    [InlineData("pin1234", true, true)]
    [InlineData("secretKey", true, true)]
    // Unbekannte PIN-Komposita in Geräteoptionen müssen weiterhin auch dann
    // als Werte maskiert werden, wenn ihr Name keine typische PIN-Form hat.
    [InlineData("pincredentialcustom", true, true)]
    [InlineData("pinsetting", false, true)]
    public void Recorder_masks_pin_credentials_but_preserves_measurement_variables(string name, bool masked, bool configuredMasked)
    {
        var setup = new Testumgebung.Persistence.Stations.StationSetup();
        setup.Devices.Add(new() { Name = "remote", Options = new() { [name] = "configured-value" } });
        var secrets = RunTraceFiles.Secrets(setup).ToArray();
        Assert.Equal(configuredMasked, secrets.Contains("configured-value"));
        using var stream = new MemoryStream();
        using var recorder = new RunTraceRecorder(() => stream, new { }, secrets: secrets);
        RunTrace.Record(recorder, "variable", new VariableTraceValue("root", name, "String", "old-marker", "new-marker", null));
        RunTrace.Record(recorder, "device", new Dictionary<string, object> { [name] = "dictionary-marker" });
        RunTrace.Record(recorder, "device", new { Text = "configured-value", Hex = Convert.ToHexString(Encoding.UTF8.GetBytes("configured-value")) });
        recorder.Complete("PASS");
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        var text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains(name, text);
        foreach (var value in new[] { "old-marker", "new-marker", "dictionary-marker" })
            Assert.Equal(!masked, text.Contains(value, StringComparison.Ordinal));
        Assert.Equal(!configuredMasked, text.Contains("configured-value", StringComparison.Ordinal));
        Assert.Equal(!configuredMasked, text.Contains(Convert.ToHexString(Encoding.UTF8.GetBytes("configured-value")), StringComparison.Ordinal));
    }

    [Fact]
    public void Full_queue_discards_without_waiting()
    {
        using var gate = new ManualResetEventSlim();
        using var stream = new MemoryStream();
        using var recorder = new RunTraceRecorder(() => { gate.Wait(); return stream; }, new { }, capacity: 1);
        try
        {
            RunTrace.Record(recorder, "note", "first");
            RunTrace.Record(recorder, "note", "second");
            recorder.Complete("PASS");
        }
        finally { gate.Set(); }
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        Assert.Contains("\"discarded\":1", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void Size_limit_writes_footer_and_does_not_wait_for_producers()
    {
        using var stream = new MemoryStream();
        using var recorder = new RunTraceRecorder(() => stream, new { Program = "demo" }, maxBytes: 1);
        RunTrace.Record(recorder, "note", "entry");
        recorder.Complete("PASS");
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        Assert.Contains("Grenze erreicht", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void Write_error_is_reported_once_and_never_thrown_to_producer()
    {
        var errors = new List<string>();
        using var recorder = new RunTraceRecorder(() => throw new IOException("Datenträger voll"), new { Program = "demo" }, error: errors.Add);
        RunTrace.Record(recorder, "note", "first");
        RunTrace.Record(recorder, "note", "second");
        recorder.Complete("PASS");
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        Assert.Contains("Ablaufaufzeichnung abgebrochen", Assert.Single(errors));
    }

    [Fact]
    public async Task Cli_recording_preserves_exit_code_and_creates_one_file_per_scenario()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root.Parent is not null && !File.Exists(Path.Combine(root.FullName, "Testumgebung.sln"))) root = root.Parent;
        var scenario = Path.Combine(root.FullName, "docs", "beispiele", "parallele-gruppen", "normal.tsim.json");
        var dir = Directory.CreateTempSubdirectory("run-trace-");
        try
        {
            var file = Path.Combine(dir.FullName, "trace.jsonl");
            var without = await Testumgebung.Cli.Cli.MainAsync(["simulate", scenario]);
            var with = await Testumgebung.Cli.Cli.MainAsync(["simulate", scenario, "--aufzeichnung", file]);
            Assert.Equal(0, without);
            Assert.Equal(without, with);
            Assert.Contains("footer", File.ReadAllText(file));
            var project = new Testumgebung.Persistence.ProjectSerializer().Load(Path.Combine(Path.GetDirectoryName(scenario)!, "parallel.tproj.json"));
            var index = RunTraceIndex.Build(file);
            var row = Enumerable.Range(0, index.Count).Select(index.Row).First(entry => entry.Node == "links.done");
            Assert.Equal(project.Definition.Name, row.Program);
            Assert.Equal(project.Definition.Version, row.Version);
            var shell = new Testumgebung.Presentation.ViewModels.ShellViewModel(project: project);
            shell.Login();
            shell.ShowNodeInEditor(row.Node, row.Program, row.Version, row.Path);
            Assert.Equal("links.done", shell.Editor.SelectedNode?.Id);
            Assert.Null(shell.Editor.Notice);
            var folder = Path.Combine(dir.FullName, "batch");
            Assert.Equal(without, await Testumgebung.Cli.Cli.MainAsync(["test", scenario, "--aufzeichnung", folder]));
            Assert.Single(Directory.GetFiles(folder, "*.jsonl"));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task While_entry_and_variable_events_survive_blocked_writer()
    {
        using var gate = new ManualResetEventSlim();
        using var stream = new MemoryStream();
        using var recorder = new RunTraceRecorder(() => { gate.Wait(); return stream; }, new { Program = "loop" });
        var group = Group("counter").Var("i", VarType.Int, 0).Add(Steps.Code("increment", "increment", ctx =>
        {
            ctx.Set("i", (long)ctx.Get("i") + 1);
            return StepOutcome.Pass();
        }));
        group.EntryCondition = "i == 0";
        group.Repetition = new(RepeatMode.While, Expression: "i < 3");
        var run = new TestRun(Test(Group("loop").Add(group)), new TestRunOptions { Clock = new VirtualClock(), Trace = recorder });
        recorder.Attach(run);
        try
        {
            var result = await run.RunAsync().WaitAsync(TimeSpan.FromSeconds(2));
            recorder.Complete(result);
            Assert.Equal(ResultRating.Pass, result.Rating);
        }
        finally { gate.Set(); }
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        var lines = Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Count(line => line.Contains("\"k\":\"variable\"", StringComparison.Ordinal)));
        Assert.Equal(5, lines.Count(line => line.Contains("\"k\":\"condition\"", StringComparison.Ordinal)));
        Assert.Contains(lines, line => line.Contains("\"k\":\"condition\"", StringComparison.Ordinal) && line.Contains("\"i\":3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Emergency_finishes_before_blocked_trace_stream_and_records_cause()
    {
        using var gate = new ManualResetEventSlim();
        using var stream = new MemoryStream();
        using var recorder = new RunTraceRecorder(() => { gate.Wait(); return stream; }, new { Program = "emergency" });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = new StepDefinition("wait", "wait", new DelegateAction(async ctx =>
        {
            entered.SetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, ctx.CancellationToken);
            return StepOutcome.Pass();
        }));
        var run = new TestRun(Test(Group("loop").Add(step)), new() { Trace = recorder });
        recorder.Attach(run);
        try
        {
            var running = run.RunAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            run.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "Trace blocked"));
            var result = await running.WaitAsync(TimeSpan.FromSeconds(2));
            recorder.Complete(result);
            Assert.Equal(ResultRating.Error, result.Rating);
        }
        finally { gate.Set(); }
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        Assert.Contains("Trace blocked", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public async Task Concurrent_runs_have_separate_contexts()
    {
        var first = new CollectingSink();
        var second = new CollectingSink();
        static TestRun Create(string name, IRunTraceSink sink) => new(Test(Group("loop").Var("value", VarType.String, "").Add(
            Steps.Code("set", "set", ctx => { ctx.Set("value", name); return StepOutcome.Pass(); }))), new TestRunOptions { Trace = sink });
        var a = Create("A", first);
        var b = Create("B", second);
        await Task.WhenAll(a.RunAsync(), b.RunAsync()).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("A", Assert.IsType<VariableTraceValue>(Assert.Single(first.Entries, entry => entry.Kind == "variable").Payload).New);
        Assert.Equal("B", Assert.IsType<VariableTraceValue>(Assert.Single(second.Entries, entry => entry.Kind == "variable").Payload).New);
        Assert.Null(RunTrace.Current);
    }

    [Fact]
    public async Task File_is_readable_while_writer_is_running()
    {
        var dir = Directory.CreateTempSubdirectory("trace-read-");
        try
        {
            var path = Path.Combine(dir.FullName, "active.jsonl");
            using var recorder = new RunTraceRecorder(() => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new { Program = "demo" });
            RunTrace.Record(recorder, "note", "readable");
            var stop = System.Diagnostics.Stopwatch.StartNew();
            string content = "";
            while (stop.Elapsed < TimeSpan.FromSeconds(2))
            {
                if (File.Exists(path))
                {
                    using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                    content = await reader.ReadToEndAsync();
                    if (content.Contains("readable", StringComparison.Ordinal)) break;
                }
                await Task.Delay(20);
            }
            Assert.Contains("readable", content);
            Assert.DoesNotContain("footer", content);
            recorder.Complete("PASS");
            Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void Cleanup_removes_oldest_and_preserves_open_file()
    {
        var dir = Directory.CreateTempSubdirectory("trace-clean-");
        try
        {
            var old = Path.Combine(dir.FullName, "old.jsonl");
            var current = Path.Combine(dir.FullName, "current.jsonl");
            File.WriteAllText(old, "old");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-20));
            using (var stream = new FileStream(current, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
                stream.WriteByte(42);
                stream.Flush();
                RunTraceFiles.Cleanup(dir.FullName, new() { AufbewahrungTage = 14, MaxGesamtGB = 0 });
                Assert.False(File.Exists(old));
                Assert.True(File.Exists(current));
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task Shared_scpi_session_records_only_own_commands_and_no_background_query()
    {
        using var session = new Testumgebung.Instruments.ScpiSession("shared", () => new SimulatedWire()) { CheckErrors = false };
        using var aStream = new MemoryStream();
        using var bStream = new MemoryStream();
        using var aRecorder = new RunTraceRecorder(() => aStream, new { Station = "A" });
        using var bRecorder = new RunTraceRecorder(() => bStream, new { Station = "B" });
        TestRun Create(string command, RunTraceRecorder recorder)
        {
            var step = new StepDefinition("query", "query", new DelegateAction(async ctx =>
            {
                await session.QueryAsync(command, ctx.CancellationToken);
                return StepOutcome.Pass();
            }));
            var run = new TestRun(Test(Group("loop").Add(step)), new() { Trace = recorder });
            recorder.Attach(run);
            return run;
        }
        var a = Create("A?", aRecorder);
        var b = Create("B?", bRecorder);
        await Task.WhenAll(a.RunAsync(), b.RunAsync()).WaitAsync(TimeSpan.FromSeconds(2));
        await session.QueryAsync("HEARTBEAT?");
        aRecorder.Complete("PASS");
        bRecorder.Complete("PASS");
        Assert.True(aRecorder.WaitForClose(TimeSpan.FromSeconds(2)));
        Assert.True(bRecorder.WaitForClose(TimeSpan.FromSeconds(2)));
        var first = Encoding.UTF8.GetString(aStream.ToArray());
        var second = Encoding.UTF8.GetString(bStream.ToArray());
        Assert.Contains("A?", first);
        Assert.DoesNotContain("B?", first);
        Assert.Contains("B?", second);
        Assert.DoesNotContain("A?", second);
        Assert.DoesNotContain("HEARTBEAT?", first);
        Assert.DoesNotContain("HEARTBEAT?", second);
    }

    [Fact]
    public async Task Debugger_variable_change_contains_user_and_paused_node()
    {
        var sink = new CollectingSink();
        var debug = new DebugController();
        var run = new TestRun(Test(Group("loop").Var("value", VarType.Int, 0).Add(Steps.Rate("pause", ResultRating.Pass))),
            new() { Trace = sink, Debugger = debug });
        debug.SetBreakpoint("pause");
        var paused = run.WaitFor<Paused>();
        var task = run.RunAsync();
        await paused.WaitAsync(TimeSpan.FromSeconds(2));
        debug.SetVariable("value", "3", "Dani");
        debug.Continue();
        await task.WaitAsync(TimeSpan.FromSeconds(2));
        var entry = Assert.Single(sink.Entries, entry => entry.Kind == "variable");
        Assert.Equal("pause", entry.Node);
        Assert.Equal("Dani", Assert.IsType<VariableTraceValue>(entry.Payload).User);
    }

    [Fact]
    public void Measurement_values_are_summarized_and_large_text_is_bounded()
    {
        using var stream = new MemoryStream();
        using var recorder = new RunTraceRecorder(() => stream, new { Program = "measure" });
        var wave = new Waveform("U", "V", 100, DateTimeOffset.UnixEpoch, new double[] { 1, 2, 3 });
        RunTrace.Record(recorder, "wave", new WaveformSet([wave]));
        RunTrace.Record(recorder, "text", new string('x', 2100));
        RunTrace.Record(recorder, "binary", new byte[300]);
        RunTrace.Record(recorder, "snapshot", new VariableSnapshot("token", VarType.String, "hidden-secret", "root"));
        RunTrace.Record(recorder, "snapshot", new DebugVariable("password", "password", VarType.String, "hidden-secret", "root"));
        RunTrace.Record(recorder, "snapshot", new CodeDebugVariable("pin", "hidden-secret"));
        RunTrace.Record(recorder, "developer", new DevelopmentEvent("Dani", "Variable geändert", "token=hidden-secret") { RunId = "trace", Time = DateTimeOffset.UtcNow });
        recorder.Complete("PASS");
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        var text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.DoesNotContain("Samples", text);
        Assert.Contains("\"Min\":1", text);
        Assert.Contains("\"Max\":3", text);
        Assert.Contains("\"length\":2100", text);
        Assert.Contains("\"length\":300", text);
        Assert.DoesNotContain(new string('x', 2001), text);
        Assert.DoesNotContain("hidden-secret", text);
    }

    [Fact]
    public async Task Failed_file_is_one_diagnostic_and_does_not_change_run_rating()
    {
        using var recorder = new RunTraceRecorder(() => throw new IOException("disk full"), new { Program = "demo" });
        var run = new TestRun(Test(Group("loop").Add(Steps.Rate("pass", ResultRating.Pass))), new() { Trace = recorder });
        recorder.Attach(run);
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        Assert.Equal(ResultRating.Pass, (await run.RunAsync().WaitAsync(TimeSpan.FromSeconds(2))).Rating);
        Assert.Single(run.Events.OfType<Diagnostic>(), item => item.Message.Contains("Ablaufaufzeichnung abgebrochen", StringComparison.Ordinal));
    }

    [Fact]
    public void Device_configured_password_is_masked_in_plain_and_binary_traffic()
    {
        var setup = new Testumgebung.Persistence.Stations.StationSetup();
        setup.Devices.Add(new() { Name = "remote", Options = new() { ["Passwort"] = "value-xyz", ["Port"] = "5025" } });
        using var stream = new MemoryStream();
        using var recorder = new RunTraceRecorder(() => stream, new { Program = "demo" }, secrets: RunTraceFiles.Secrets(setup));
        RunTrace.Record(recorder, "device", new { Text = "value-xyz 5025", Hex = Convert.ToHexString(Encoding.UTF8.GetBytes("value-xyz")) });
        recorder.Complete("PASS");
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        var text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.DoesNotContain("value-xyz", text);
        Assert.DoesNotContain(Convert.ToHexString(Encoding.UTF8.GetBytes("value-xyz")), text);
        Assert.Contains("5025", text);
    }

    [Fact]
    public async Task Cli_rejects_missing_duplicate_or_unsupported_recording_options()
    {
        foreach (var args in new string[][]
        {
            ["simulate", "scenario.tsim.json", "--aufzeichnung"],
            ["simulate", "scenario.tsim.json", "--aufzeichnung", ""],
            ["test", "project", "--aufzeichnung", "--junit"],
            ["test", "project", "--aufzeichnung", "logs", "--aufzeichnung", "other"],
            ["check", "project", "--aufzeichnung", "logs"],
            ["build", "project", "--aufzeichnung", "logs"],
            ["test", "project", "--junit", "report.xml", "--junit", "other.xml"],
        })
            Assert.Equal(2, await Testumgebung.Cli.Cli.MainAsync(args));
    }

    [Fact]
    public void Cli_recording_timeout_warns_about_incomplete_file_without_waiting_for_blocked_writer()
    {
        using var release = new ManualResetEventSlim();
        using var stream = new MemoryStream();
        using var recorder = new RunTraceRecorder(() => { release.Wait(); return stream; }, new { Program = "slow" });
        using var warnings = new StringWriter();
        try
        {
            RunTrace.Record(recorder, "note", "queued");
            Testumgebung.Cli.ScenarioRunner.FinishRecording(recorder, new RunStatus(ResultRating.Pass, false),
                "slow.jsonl", warnings, TimeSpan.Zero);
            Assert.Contains("slow.jsonl", warnings.ToString());
            Assert.Contains("unvollständig", warnings.ToString());
            Assert.Contains("Fußzeile", warnings.ToString());
            Assert.False(recorder.WaitForClose(TimeSpan.Zero));
        }
        finally { release.Set(); }
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        Assert.Contains("footer", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void Cli_recording_without_timeout_does_not_warn()
    {
        using var stream = new MemoryStream();
        using var recorder = new RunTraceRecorder(() => stream, new { Program = "normal" });
        using var warnings = new StringWriter();
        RunTrace.Record(recorder, "note", "queued");
        Testumgebung.Cli.ScenarioRunner.FinishRecording(recorder, new RunStatus(ResultRating.Pass, false),
            "normal.jsonl", warnings, TimeSpan.FromSeconds(2));
        Testumgebung.Cli.ScenarioRunner.FinishRecording(null, null, null, warnings, TimeSpan.Zero);
        Assert.Equal("", warnings.ToString());
        Assert.Contains("footer", Encoding.UTF8.GetString(stream.ToArray()));
    }

    private sealed class SimulatedWire : Testumgebung.Instruments.IInstrumentIo
    {
        public string Resource => "shared";
        public Task WriteAsync(byte[] data, TimeSpan timeout, CancellationToken ct) => Task.CompletedTask;
        public Task<Testumgebung.Instruments.IoChunk> ReadAsync(TimeSpan timeout, CancellationToken ct)
            => Task.FromResult(new Testumgebung.Instruments.IoChunk(Encoding.ASCII.GetBytes("12.5\n"), true));
        public Task ClearAsync(CancellationToken ct) => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class CollectingSink : IRunTraceSink
    {
        public List<RunTraceEntry> Entries { get; } = [];
        public void Record(RunTraceEntry entry) => Entries.Add(entry);
    }
}

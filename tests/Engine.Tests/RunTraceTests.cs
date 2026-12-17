using System.Text;
using System.Text.Json;
using Testumgebung.Contracts;
using Testumgebung.Domain.Scopes;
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
        var root = new Scope("root", null);
        root.Define("value", VarType.Int, 0);
        var child = new Scope("child", root);
        child.Set("value", 0);
        child.Set("value", 1);
        var entry = Assert.Single(sink.Entries);
        Assert.Equal("step", entry.Node);
        Assert.Equal(2, entry.Iteration);
        var variable = Assert.IsType<VariableTraceValue>(entry.Payload);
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
        RunTrace.Record(recorder, "device", new { Text = "send private-value" });
        recorder.Complete("PASS");
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        var text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.DoesNotContain("private-value", text);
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

    private sealed class CollectingSink : IRunTraceSink
    {
        public List<RunTraceEntry> Entries { get; } = [];
        public void Record(RunTraceEntry entry) => Entries.Add(entry);
    }
}

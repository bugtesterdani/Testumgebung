using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;

namespace Testumgebung.Engine.Tests;

public sealed class OperatorViewBridgeTests
{
    private sealed class ManualTime : TimeProvider
    {
        private long _time;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _time;
        public void Advance(long milliseconds) => _time += milliseconds;
    }

    [Fact]
    public async Task Inbox_filters_and_preserves_order_and_rejects_invalid_messages()
    {
        var box = new OperatorViewInbox();
        Assert.Equal(OperatorViewPostResult.Invalid, box.Post("not valid", "{}"));
        Assert.Equal(OperatorViewPostResult.Invalid, box.Post("x", "{"));
        Assert.Equal(OperatorViewPostResult.Invalid, box.Post("x", new string('a', OperatorViewInbox.MaximumBytes + 1)));
        Assert.Equal(OperatorViewPostResult.Accepted, box.Post("one", "1"));
        Assert.Equal(OperatorViewPostResult.Accepted, box.Post("two", "2"));
        Assert.Equal(OperatorViewPostResult.Accepted, box.Post("one", "3"));
        Assert.Equal("2", (await box.WaitAsync(new HashSet<string> { "two" }, TimeSpan.Zero))!.Json);
        var types = new HashSet<string> { "one" };
        Assert.Equal("1", (await box.WaitAsync(types, TimeSpan.Zero))!.Json);
        Assert.Equal("3", (await box.WaitAsync(types, TimeSpan.Zero))!.Json);
        Assert.Null(await box.WaitAsync(types, TimeSpan.Zero));
        box.Close();
        Assert.Equal(OperatorViewPostResult.Closed, box.Post("one", "4"));
        Assert.Null(await box.WaitAsync(types, TimeSpan.Zero));
    }

    [Fact]
    public async Task Inbox_limits_rate_and_discards_oldest_at_capacity()
    {
        var clock = new ManualTime();
        var box = new OperatorViewInbox(clock);
        for (var i = 0; i < OperatorViewInbox.Capacity; i++)
        {
            if (i % OperatorViewInbox.MaximumPerSecond == 0) clock.Advance(1000);
            Assert.Equal(OperatorViewPostResult.Accepted, box.Post("x", i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        Assert.Equal(OperatorViewPostResult.RateLimited, box.Post("x", "1000"));
        clock.Advance(1000);
        Assert.Equal(OperatorViewPostResult.DroppedOldest, box.Post("x", "1000"));
        Assert.Equal("1", (await box.WaitAsync(new HashSet<string> { "x" }, TimeSpan.Zero))!.Json);
    }

    [Fact]
    public async Task Waiting_is_cancellable_and_close_wakes_waiter()
    {
        var box = new OperatorViewInbox();
        var types = new HashSet<string> { "x" };
        using var cancel = new CancellationTokenSource();
        var waiting = box.WaitAsync(types, TimeSpan.FromSeconds(30), cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        waiting = box.WaitAsync(types, TimeSpan.FromSeconds(30));
        box.Close();
        Assert.Null(await waiting.WaitAsync(TimeSpan.FromSeconds(2)));
        var another = new OperatorViewInbox();
        Assert.Null(await another.WaitAsync(types, TimeSpan.FromMilliseconds(20)));
    }

    [Fact]
    public async Task Program_and_step_views_update_wait_and_close_in_order()
    {
        var catalog = BlockCatalog.Default;
        var loop = new GroupDefinition("loop", "Loop");
        loop.Variables.Add(new("result", VarType.Int, 0L));
        loop.Variables.Add(new("received", VarType.Bool, false));
        loop.Children.Add(catalog.Create(OperatorViewBlocks.Open, "open", parameters: new Dictionary<string, string>
        { ["Ansicht"] = "Step", ["Daten"] = "a = 1" }));
        loop.Children.Add(catalog.Create(OperatorViewBlocks.Update, "update", parameters: new Dictionary<string, string>
        { ["Daten"] = "b = 2", ["Modus"] = "zusammenführen" }));
        loop.Children.Add(catalog.Create(OperatorViewBlocks.Wait, "wait", parameters: new Dictionary<string, string>
        { ["Typen"] = "answer", ["Zuordnung"] = "result = number", ["Erhalten"] = "received" }));
        loop.Children.Add(catalog.Create(OperatorViewBlocks.Close, "close"));
        var definition = new TestDefinition("H3", "1", new("init", "Init"), loop, new("end", "End"));
        definition.OperatorViews.Add(new("Program", [new("index.html", [])]));
        definition.OperatorViews.Add(new("Step", [new("index.html", [])]));
        definition.ProgramOperatorView = "Program";
        var run = new TestRun(definition);
        run.EventRaised += item =>
        {
            if (item is OperatorViewOpened { IsProgramView: false } opened)
                Assert.Equal(OperatorViewPostResult.Accepted, run.PostViewMessage(opened.DisplayId, "answer", "{\"number\":42}"));
        };
        await run.RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var opened = run.Events.OfType<OperatorViewOpened>().ToArray();
        Assert.Equal(new[] { "Program", "Step" }, opened.Select(item => item.Name));
        Assert.True(opened[0].IsProgramView);
        var updated = Assert.Single(run.Events.OfType<OperatorViewUpdated>());
        Assert.True(updated.Merge);
        Assert.Equal(opened[1].DisplayId, updated.DisplayId);
        Assert.Equal(new[] { opened[1].DisplayId, opened[0].DisplayId }, run.Events.OfType<OperatorViewClosed>().Select(item => item.DisplayId));
        Assert.Contains(run.Events.OfType<Diagnostic>(), item => item.Message.Contains("Werkeransicht Step: answer", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Events.OfType<StepCompleted>(), item => item.Rating == ResultRating.Error);
        Assert.Equal(OperatorViewPostResult.Closed, run.PostViewMessage(opened[0].DisplayId, "answer", "{}"));
    }

    [Theory]
    [InlineData("weiter", false)]
    [InlineData("ERROR", true)]
    public async Task Empty_poll_sets_timeout_rating_and_replaced_view_is_closed(string timeoutMode, bool expectedError)
    {
        var catalog = BlockCatalog.Default;
        var loop = new GroupDefinition("loop", "Loop");
        loop.Variables.Add(new("received", VarType.Bool, true));
        foreach (var name in new[] { "First", "Second" })
            loop.Children.Add(catalog.Create(OperatorViewBlocks.Open, name, parameters: new Dictionary<string, string>
            { ["Ansicht"] = name }));
        loop.Children.Add(catalog.Create(OperatorViewBlocks.Wait, "wait", parameters: new Dictionary<string, string>
        { ["Typen"] = "answer", ["Erhalten"] = "received", ["Zeitlimit"] = "0", ["BeiZeitlimit"] = timeoutMode }));
        var definition = new TestDefinition("H3", "1", new("init", "Init"), loop, new("end", "End"));
        foreach (var name in new[] { "Program", "First", "Second" })
            definition.OperatorViews.Add(new(name, [new("index.html", [])]));
        definition.ProgramOperatorView = "Program";
        var run = new TestRun(definition);
        await run.RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var opened = run.Events.OfType<OperatorViewOpened>().ToArray();
        Assert.Equal(new[] { "Program", "First", "Second" }, opened.Select(item => item.Name));
        Assert.Equal(new[] { opened[1].DisplayId, opened[2].DisplayId, opened[0].DisplayId },
            run.Events.OfType<OperatorViewClosed>().Select(item => item.DisplayId));
        Assert.Equal(expectedError, run.Events.OfType<StepCompleted>().Any(item => item.Rating == ResultRating.Error));
    }
    [Fact]
    public async Task Program_view_persists_across_two_duts()
    {
        var dut = new GroupDefinition("dut", "DUT") { IsDutRun = true };
        dut.Variables.Add(new("Kennung", VarType.String, "DUT"));
        dut.Children.Add(BlockCatalog.Default.Create(OperatorViewBlocks.Open, "open", parameters: new Dictionary<string, string>
        { ["Ansicht"] = "Step" }));
        var loop = new GroupDefinition("loop", "Loop");
        loop.Children.Add(dut);
        var definition = new TestDefinition("H3", "1", new("init", "Init"), loop, new("end", "End"));
        definition.OperatorViews.Add(new("Program", [new("index.html", [])]));
        definition.OperatorViews.Add(new("Step", [new("index.html", [])]));
        definition.ProgramOperatorView = "Program";
        var run = new TestRun(definition, new() { ContinuousLoop = true, DutLimit = 2 });
        await run.RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var opened = run.Events.OfType<OperatorViewOpened>().ToArray();
        Assert.Equal(new[] { "Program", "Step", "Step" }, opened.Select(item => item.Name));
        Assert.Equal(2, run.DutsCompleted);
        Assert.Equal(new[] { opened[1].DisplayId, opened[2].DisplayId, opened[0].DisplayId },
            run.Events.OfType<OperatorViewClosed>().Select(item => item.DisplayId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Waiting_view_rejects_messages_after_abort_or_emergency(bool emergency)
    {
        var loop = new GroupDefinition("loop", "Loop");
        loop.Children.Add(BlockCatalog.Default.Create(OperatorViewBlocks.Wait, "wait", parameters: new Dictionary<string, string>
        { ["Typen"] = "answer", ["Zeitlimit"] = "30000" }));
        var definition = new TestDefinition("H3", "1", new("init", "Init"), loop, new("end", "End"));
        definition.OperatorViews.Add(new("Program", [new("index.html", [])]));
        definition.ProgramOperatorView = "Program";
        var run = new TestRun(definition);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        run.EventRaised += item => { if (item is StepStarted { NodeId: "wait" }) entered.TrySetResult(); };
        var running = run.RunAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var display = Assert.Single(run.Events.OfType<OperatorViewOpened>());
        if (emergency)
            run.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "HTML Fence"));
        else run.RequestAbort();
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(OperatorViewPostResult.Closed, run.PostViewMessage(display.DisplayId, "answer", "{}"));
        Assert.DoesNotContain(run.Events.OfType<Diagnostic>(), item => item.Message.Contains("Werkeransicht Program: answer", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Polling_counts_only_consumed_messages_as_watchdog_progress(bool messages)
    {
        var loop = new GroupDefinition("loop", "Loop");
        var polling = new GroupDefinition("poll", "Poll") { Repetition = Repetition.Endless };
        polling.Children.Add(BlockCatalog.Default.Create(OperatorViewBlocks.Wait, "wait", parameters: new Dictionary<string, string>
        { ["Typen"] = "answer", ["Zeitlimit"] = "0" }));
        loop.Children.Add(polling);
        var definition = new TestDefinition("H3", "1", new("init", "Init"), loop, new("end", "End"));
        definition.OperatorViews.Add(new("Program", [new("index.html", [])]));
        definition.ProgramOperatorView = "Program";
        var run = new TestRun(definition, new() { LoopWatchdog = new(Runden: 10) });
        var id = "";
        var rounds = 0;
        run.EventRaised += item =>
        {
            if (item is OperatorViewOpened view) id = view.DisplayId;
            if (item is GroupIterationStarted { NodeId: "poll" })
            {
                if (++rounds == 25) run.RequestAbort();
                else if (messages) Assert.Equal(OperatorViewPostResult.Accepted, run.PostViewMessage(id, "answer", "{}"));
            }
        };
        await run.RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(!messages, run.Events.OfType<Diagnostic>().Any(item => item.Message.StartsWith("Endlosschleife ohne Fortschritt:", StringComparison.Ordinal)));
        Assert.Equal(messages ? 25 : 10, rounds);
    }
    [Fact]
    public async Task Wait_mapping_resolves_shadowed_parent_variable_and_bool_by_scope_path()
    {
        var loop = new GroupDefinition("loop", "Loop");
        loop.Variables.Add(new("result", VarType.Int, 0L));
        loop.Variables.Add(new("received", VarType.Bool, false));
        var inner = new GroupDefinition("inner", "Inner");
        inner.Variables.Add(new("result", VarType.String, "local"));
        inner.Variables.Add(new("received", VarType.String, "local"));
        inner.Children.Add(BlockCatalog.Default.Create(OperatorViewBlocks.Wait, "wait", parameters: new Dictionary<string, string>
        { ["Typen"] = "answer", ["Zuordnung"] = "../result = number", ["Erhalten"] = "../received" }));
        object?[] observed = [];
        inner.Children.Add(new StepDefinition("capture", "Capture", new DelegateAction(ctx =>
        {
            observed = [ctx.Get("result"), ctx.Get("received"), ctx.Get("../result"), ctx.Get("../received")];
            return Task.FromResult(StepOutcome.Pass());
        })));
        loop.Children.Add(inner);
        var definition = new TestDefinition("H3", "1", new("init", "Init"), loop, new("end", "End"));
        definition.OperatorViews.Add(new("Program", [new("index.html", [])]));
        definition.ProgramOperatorView = "Program";
        Assert.Empty(OperatorViewValidation.Errors(definition));
        var run = new TestRun(definition);
        run.EventRaised += item =>
        {
            if (item is OperatorViewOpened view)
                Assert.Equal(OperatorViewPostResult.Accepted, run.PostViewMessage(view.DisplayId, "answer", "{\"number\":42}"));
        };
        await run.RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new object?[] { "local", "local", 42L, true }, observed);
        Assert.DoesNotContain(run.Events.OfType<StepCompleted>(), item => item.Rating == ResultRating.Error);
    }

    [Theory]
    [InlineData("../value", false, true)]
    [InlineData("../value", true, false)]
    [InlineData("../../../../value", false, false)]
    [InlineData("value", false, false)]
    public void Wait_mapping_validation_respects_scope_boundaries_and_boolean_type(string target, bool boundary, bool valid)
    {
        var loop = new GroupDefinition("loop", "Loop");
        loop.Variables.Add(new("value", VarType.Bool, false));
        var inner = new GroupDefinition("inner", "Inner") { IsInterfaceBoundary = boundary };
        inner.Variables.Add(new("value", VarType.String, "local"));
        inner.Children.Add(BlockCatalog.Default.Create(OperatorViewBlocks.Wait, "wait", parameters: new Dictionary<string, string>
        { ["Erhalten"] = target }));
        loop.Children.Add(inner);
        var definition = new TestDefinition("H3", "1", new("init", "Init"), loop, new("end", "End"));
        Assert.Equal(valid, !OperatorViewValidation.Errors(definition).Any());
    }
    [Fact]
    public async Task Configured_step_view_is_opened_and_closed_and_invalid_messages_warn()
    {
        var loop = new GroupDefinition("loop", "Loop");
        var step = new StepDefinition("configured", "Configured", new DelegateAction(_ => Task.FromResult(StepOutcome.Pass())))
        { OperatorView = "Step" };
        loop.Children.Add(step);
        var definition = new TestDefinition("H3", "1", new("init", "Init"), loop, new("end", "End"));
        definition.OperatorViews.Add(new("Program", [new("index.html", [])]));
        definition.OperatorViews.Add(new("Step", [new("index.html", [])]));
        definition.ProgramOperatorView = "Program";
        var run = new TestRun(definition);
        run.EventRaised += item =>
        {
            if (item is OperatorViewOpened { IsProgramView: false } view)
            {
                Assert.Equal(OperatorViewPostResult.Invalid, run.PostViewMessage(view.DisplayId, "invalid type", "{}"));
                Assert.Equal(OperatorViewPostResult.Invalid, run.PostViewMessage(view.DisplayId, "invalid type", "{}"));
            }
        };
        await run.RunAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var views = run.Events.OfType<OperatorViewOpened>().ToArray();
        Assert.Equal(new[] { "Program", "Step" }, views.Select(view => view.Name));
        Assert.Equal(new[] { views[1].DisplayId, views[0].DisplayId }, run.Events.OfType<OperatorViewClosed>().Select(view => view.DisplayId));
        Assert.Single(run.Events.OfType<Diagnostic>(), item => item.Message.Contains("Nachricht verworfen", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("index.html", "<script>testumgebung.ready({});</script>", false)]
    [InlineData("app.js", "testumgebung.onUpdate(console.log);", false)]
    [InlineData("app.mjs", "testumgebung.ready();", false)]
    [InlineData("styles.css", "/* testumgebung.ready() */", true)]
    [InlineData("app.js", "console.log('no bridge');", true)]
    public void Referenced_view_warns_only_when_no_script_mentions_bridge(string file, string text, bool warning)
    {
        var definition = new TestDefinition("H3", "1", new("init", "Init"), new("loop", "Loop"), new("end", "End"));
        var files = new List<OperatorViewFile> { new(file, System.Text.Encoding.UTF8.GetBytes(text)) };
        if (file != "index.html") files.Add(new("index.html", []));
        definition.OperatorViews.Add(new("Program", files));
        definition.ProgramOperatorView = "Program";
        Assert.Equal(warning, OperatorViewValidation.Warnings(definition).Any(message => message.Contains("JavaScript-Brückenfunktion", StringComparison.Ordinal)));
    }
}

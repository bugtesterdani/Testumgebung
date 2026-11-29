using Testumgebung.Contracts;
using Testumgebung.Domain.Code;
using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Expressions;
using Testumgebung.Domain.Scopes;
using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Releases;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

#if DB_PROVIDERS
[Collection("Shared code workers")]
#endif
public sealed class StationVariableTests
{
    [Theory]
    [InlineData("C#", false)]
    [InlineData("Python", false)]
    [InlineData("C++", false)]
    [InlineData("C#", true)]
    [InlineData("Python", true)]
    [InlineData("C++", true)]
    public async Task Parallel_runs_and_graphical_boundaries_pass_the_actual_station_to_code(string language, bool library)
    {
        var source = language == "Python" ? "log(Pruefplatz + '|' + var('Pruefplatz'))\nreturn Pass()"
            : language == "C++" ? "Log(Pruefplatz + \"|\" + VarText(\"Pruefplatz\")); return Pass();"
            : "Log(Pruefplatz + \"|\" + Var<string>(\"Pruefplatz\")); return Pass();";
        var step = Code(language, source, library);
        var body = Group("body").Add(step);
        body.EntryCondition = "Pruefplatz != \"\"";
        body.Repetition = Repetition.Times(2);
        var definition = Test(Group("loop").Add(BlockCatalog.Default.Create(BlockCatalog.GroupBlock, "call",
            parameters: new Dictionary<string, string> { ["Baustein"] = "graph" })));
        definition.GroupLibrary.Add(new GroupBlockDefinition("graph", "Graph", body));
        if (library) definition.Library.Add(new CodeBlockDefinition("lib", "Library") { Language = BlockCatalog.ParseLanguage(language), Source = source });
        var project = new TestProject(definition);
        var serializer = new ProjectSerializer(BlockCatalog.Default);
        var before = serializer.Serialize(project);
        var manifest = ReleasePackage.Build(project, "test", DateTimeOffset.UnixEpoch).Manifest;
        // Wie bei der Freigabeprüfung das native Artefakt fertig bauen, bevor zwei Worker es laden.
        if (language == "C++")
        {
            var ports = library ? StationCodeContext.Ports(definition.Library[0].Ports, CodeLanguage.Cpp)
                : CodeBlockConverter.VisibleVariables(definition, step.Id).Select(v => new CodePort(v.Name, v.Type, PortDirection.InOut)).ToArray();
            var compiled = await CodeBlockTests.SharedRuntime.Value.CompileAsync(new CodeRequest(CodeLanguage.Cpp, source, ports), CancellationToken.None);
            Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        }
        var left = Run(definition, "Prüfplatz 02");
        var right = Run(definition, "Endprüfung rechts");
        await Task.WhenAll(left.RunAsync(), right.RunAsync()).WaitAsync(TimeSpan.FromSeconds(90));
        foreach (var (run, expected) in new[] { (left, "Prüfplatz 02"), (right, "Endprüfung rechts") })
        {
            var results = run.Steps("code").ToArray();
            Assert.Equal(2, results.Length);
            Assert.All(results, result => Assert.Equal(ResultRating.Pass, result.Rating));
            Assert.Equal(2, run.Events.OfType<Diagnostic>().Count(item => item.Message == expected + "|" + expected));
        }
        Assert.Equal(before, serializer.Serialize(project));
        Assert.Equal(manifest.Entries, ReleasePackage.Build(project, "test", DateTimeOffset.UnixEpoch).Manifest.Entries);
    }

    [Theory]
    [InlineData("C#", false, false)]
    [InlineData("Python", false, false)]
    [InlineData("C++", false, false)]
    [InlineData("C#", true, false)]
    [InlineData("Python", true, false)]
    [InlineData("C++", true, false)]
    [InlineData("C#", false, true)]
    [InlineData("Python", false, true)]
    [InlineData("C++", false, true)]
    [InlineData("C#", true, true)]
    [InlineData("Python", true, true)]
    [InlineData("C++", true, true)]
    public async Task Code_cannot_overwrite_station_through_fields_or_host(string language, bool library, bool host)
    {
        var assignment = host ? (language == "Python" ? "set_var('Pruefplatz', 'changed')" : "SetVar(\"Pruefplatz\", \"changed\");")
            : (language == "Python" ? "Pruefplatz = 'changed'" : "Pruefplatz = \"changed\";");
        var source = assignment + (language == "Python" ? "\nreturn Pass()" : " return Pass();");
        var definition = Test(Group("loop").Add(Code(language, source, library)));
        if (library) definition.Library.Add(new CodeBlockDefinition("lib", "Library") { Language = BlockCatalog.ParseLanguage(language), Source = source });
        var run = Run(definition, "Original");
        await run.RunAsync().WaitAsync(TimeSpan.FromSeconds(90));
        var result = Assert.Single(run.Steps("code"));
        Assert.Equal(ResultRating.Error, result.Rating);
        Assert.Contains("schreibgeschützt", result.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Prüfplatz 01")]
    public async Task Expressions_text_exit_and_debugger_use_read_only_runtime_value(string station)
    {
        var prompts = new Prompts();
        var op = BlockCatalog.Default.Create(BlockCatalog.Operator, "operator", parameters: new Dictionary<string, string> { ["Text"] = "Platz: {Pruefplatz}" });
        var group = Group("g").Add(op);
        group.EntryCondition = "Pruefplatz == \"" + station + "\"";
        string? exit = null;
        group.ExitGroup = Group("exit").Add(Steps.Code("read-exit", "read", ctx => { exit = (string)ctx.Get("Pruefplatz"); return StepOutcome.Pass(); }));
        var debug = new DebugController();
        debug.SetBreakpoint("operator");
        var paused = false;
        debug.Paused += _ =>
        {
            paused = true;
            var variable = debug.ActiveVariables().First(v => v.LookupPath == "Pruefplatz");
            Assert.True(variable.IsReadOnly);
            Assert.Throws<InvalidOperationException>(() => debug.SetVariable("Pruefplatz", "changed", "test"));
            debug.Continue();
        };
        var run = new TestRun(Test(Group("loop").Add(group)), new TestRunOptions { StationName = station, Operator = prompts, Debugger = debug });
        await run.RunAsync().Within();
        Assert.True(paused);
        Assert.Equal(station, exit);
        Assert.Equal("Platz: " + station, Assert.Single(prompts.Items).Text);
    }

    [Fact]
    public void Scope_editor_conversion_and_validation_reserve_the_system_name()
    {
        var scope = Scope.CreateFor(Group("root"), null, "Line 3");
        var isolated = Scope.CreateFor(Group("isolated"), scope);
        Assert.Equal("Line 3", isolated.Get("Pruefplatz"));
        Assert.True(Expression.Parse("Pruefplatz == \"Line 3\"").EvaluateBool(isolated));
        Assert.Throws<InvalidOperationException>(() => isolated.Set("Pruefplatz", "other"));
        Assert.Throws<InvalidOperationException>(() => scope.Define("Pruefplatz", VarType.String));
        Assert.Equal("", Scope.CreateFor(Group("empty"), null).Get("Pruefplatz"));
        var row = new VariableRowViewModel(new VariableDefinition("Pruefplatz", VarType.String), () => { });
        Assert.Null(row.ToDefinition());
        var portRow = new PortRowViewModel(() => { }, new CodePort("Pruefplatz", VarType.String, PortDirection.Input));
        Assert.Null(portRow.ToPort());
        var code = Code("C#", "return Pass(Pruefplatz);", false);
        var group = Group("g").Add(code);
        var definition = Test(Group("loop").Add(group));
        Assert.Contains(ExpressionVariableChoices.ForNode(definition, "code"), v => v.Path == "Pruefplatz");
        Assert.DoesNotContain(ExpressionVariableChoices.ForNode(definition, "code", writable: true), v => v.Path.EndsWith("Pruefplatz"));
        var visible = CodeBlockConverter.VisibleVariables(definition, "code");
        Assert.Empty(CodeBlockConverter.Convert(code, visible, "converted", BlockCatalog.Default).Block.Ports);
        Assert.DoesNotContain(GroupBlockConverter.Analyze(definition, group, BlockCatalog.Default).Ports, p => p.Name == "Pruefplatz");
        code.Parameters["Quelltext"] = "Pruefplatz = \"x\"; return Pass();";
        Assert.Throws<InvalidOperationException>(() => CodeBlockConverter.Convert(code, visible, "invalid", BlockCatalog.Default));
        group.Variables.Add(new VariableDefinition("Pruefplatz", VarType.String));
        definition.Library.Add(new CodeBlockDefinition("lib", "Library"));
        definition.Library[0].Ports.Add(new CodePort("Pruefplatz", VarType.String, PortDirection.Input));
        var graphic = new GroupBlockDefinition("graphic", "Graphic", Group("body"));
        graphic.Ports.Add(new CodePort("Pruefplatz", VarType.String, PortDirection.Output));
        definition.GroupLibrary.Add(graphic);
        Assert.Equal(3, definition.Validate().Count(d => d.Contains("Pruefplatz")));
        Assert.Throws<InvalidOperationException>(() => StationCodeContext.Ports(definition.Library[0].Ports));
        CodePort[] connector = [new("Input", VarType.String, PortDirection.Input)];
        Assert.Same(connector, StationCodeContext.Ports(connector, CodeLanguage.LabView));
    }

    [Theory]
    [InlineData("C#")]
    [InlineData("Python")]
    [InlineData("C++")]
    public async Task Library_editor_build_and_standalone_test_have_station_context(string language)
    {
        var source = language == "Python" ? "log(Pruefplatz)\nreturn Pass()" : "Log(Pruefplatz); return Pass();";
        var block = new CodeBlockDefinition("lib", "Library") { Language = BlockCatalog.ParseLanguage(language), Source = source };
        var definition = Test(Group("loop")); definition.Library.Add(block);
        var editor = new EditorViewModel(new TestProject(definition)) { CodeRuntime = CodeBlockTests.SharedRuntime.Value };
        var vm = new LibraryBlockViewModel(editor, block);
        await vm.BuildAsync(); Assert.True(vm.BuildOk, vm.BuildStatus);
        await vm.TestAsync(); Assert.StartsWith("PASS", vm.TestResult);
        Assert.Empty(block.Ports);
    }

    private static TestRun Run(TestDefinition definition, string station) => new(definition, new TestRunOptions
        { StationName = station, CodeRuntime = CodeBlockTests.SharedRuntime.Value });

    [Theory]
    [InlineData("C#")]
    [InlineData("Python")]
    [InlineData("C++")]
    public async Task Command_line_build_accepts_library_station_context(string language)
    {
        var source = language == "Python" ? "log(Pruefplatz)\nreturn Pass()" : "Log(Pruefplatz); return Pass();";
        var block = new CodeBlockDefinition("station-library", "Station library")
            { Language = BlockCatalog.ParseLanguage(language), Source = source };
        var definition = Test(Group("loop"));
        definition.Library.Add(block);
        var report = new Testumgebung.Cli.Report();
        await Testumgebung.Cli.ProjectChecks.BuildAsync("station.tproj.json", new TestProject(definition),
            CodeBlockTests.SharedRuntime.Value, report, CancellationToken.None);
        var result = Assert.Single(report.Results);
        Assert.True(result.Outcome == Testumgebung.Cli.CheckOutcome.Passed, result.Message);
        Assert.Empty(block.Ports);
    }

    private static StepDefinition Code(string language, string source, bool library) => BlockCatalog.Default.Create(
        library ? BlockCatalog.LibraryBlock : BlockCatalog.Code, "code", parameters: library
            ? new Dictionary<string, string> { ["Baustein"] = "lib", ["Timeout"] = "30" }
            : new Dictionary<string, string> { ["Sprache"] = language, ["Quelltext"] = source, ["Timeout"] = "30" });
    private sealed class Prompts : IOperatorInterface
    {
        public List<OperatorPrompt> Items { get; } = [];
        public Task<object?> AskAsync(string runId, OperatorPrompt prompt, CancellationToken cancellationToken)
        { Items.Add(prompt); return Task.FromResult<object?>(true); }
    }
}

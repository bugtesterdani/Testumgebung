using System.Text.Json.Nodes;
using Testumgebung.Contracts;
using Testumgebung.Domain.Code;
using Testumgebung.Domain.Definitions;
using Testumgebung.Workers;
using Testumgebung.Engine.Blocks;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

#if DB_PROVIDERS
[Collection("Shared code workers")]
#endif
public sealed class WorkerNumericTests
{
    private sealed class Host : ICodeHost
    {
        public Dictionary<string, object?> Values { get; } = new();
        public int DeviceCalls { get; private set; }
        public int Writes { get; private set; }
        public List<CodeDebugEvent> DebugEvents { get; } = new();
        public Task<CodeDebugStop> DebugAsync(CodeDebugEvent e)
        {
            DebugEvents.Add(e);
            return Task.FromResult(new CodeDebugStop("continue", [], true));
        }
        public object Get(string path) => Values[path]!;
        public void Set(string path, object? value) => Values[path] = value;
        public Task<double> ReadAsync(string resource) => Task.FromResult(double.NegativeInfinity);
        public Task WriteAsync(string resource, double value) { Writes++; return Task.CompletedTask; }
        public Task<object?> DeviceAsync(string operation, IReadOnlyDictionary<string, object?> arguments)
        {
            DeviceCalls++;
            return Task.FromResult<object?>(arguments.GetValueOrDefault("address") switch
            {
                "HR1" => double.NaN,
                "HR2" => double.NegativeInfinity,
                _ => double.PositiveInfinity,
            });
        }
        public Task<object?> AskAsync(OperatorPrompt prompt) => throw new NotSupportedException();
        public void Log(string message) { }
    }

    private static readonly TimeSpan Slow = TimeSpan.FromMinutes(2);

    [Theory]
    [InlineData(CodeLanguage.CSharp, "return long.MinValue == vmin && long.MaxValue == vmax && large == 9007199254740993L && double.IsNaN(missing) && double.IsPositiveInfinity(over) && double.IsNegativeInfinity(under) ? Pass(large) : Fail();")]
    [InlineData(CodeLanguage.Python, "import math\nreturn Pass(large) if vmin == -9223372036854775808 and vmax == 9223372036854775807 and large == 9007199254740993 and math.isnan(missing) and over == float('inf') and under == -float('inf') else Fail()")]
    public Task Int64_und_nichtendliche_Scopevariablen_bleiben_exakt(CodeLanguage language, string source)
        => VerifyVariables(language, source);

    [CppFact]
    public Task Native_Int64_und_nichtendliche_Scopevariablen_bleiben_exakt()
        => VerifyVariables(CodeLanguage.Cpp, "return vmin == (-9223372036854775807LL - 1) && vmax == 9223372036854775807LL && large == 9007199254740993LL && std::isnan(missing) && std::isinf(over) && over > 0 && std::isinf(under) && under < 0 ? Pass() : Fail();");

    private static async Task VerifyVariables(CodeLanguage language, string source)
    {
        var runtime = CodeBlockTests.SharedRuntime.Value;
        var values = new Dictionary<string, object?>
        {
            ["vmin"] = long.MinValue, ["vmax"] = long.MaxValue, ["large"] = 9007199254740993L,
            ["missing"] = double.NaN, ["over"] = double.PositiveInfinity, ["under"] = double.NegativeInfinity,
            ["ordinary"] = 42.0, ["text"] = "[\"$tu.nonfinite\",\"NaN\"]",
        };
        var ports = values.Select(pair => new CodePort(pair.Key, TypedValue.TypeOf(pair.Value)!.Value, PortDirection.InOut)).ToArray();
        using var cts = new CancellationTokenSource(Slow);
        var result = await runtime.InvokeAsync(new CodeRequest(language, source, ports), values, new Host(), TimeSpan.FromSeconds(2), cts.Token).WaitAsync(Slow);
        Assert.Equal(ResultRating.Pass, result.Rating);
        foreach (var (name, value) in values) Assert.Equal(value, result.Values[name]);
        if (language != CodeLanguage.Cpp) Assert.Equal(values["large"], result.Value);
    }

    [Theory]
    [InlineData("C#", "missing = double.NaN; large++; return Pass();")]
    [InlineData("Python", "missing = float('nan')\nlarge += 1\nreturn Pass()")]
    public Task CodeBlock_belaesst_NaN_Scope_und_Aenderungen_bleiben_exakt(string language, string source)
        => VerifyScopeRun(language, source);

    [CppFact]
    public Task Native_CodeBlock_belaesst_NaN_Scope_und_Aenderungen_bleiben_exakt()
        => VerifyScopeRun("C++", "missing = std::nan(\"\"); large++; return Pass();");

    private static async Task VerifyScopeRun(string language, string source)
    {
        var code = BlockCatalog.Default.Create(BlockCatalog.Code, "code", "Code", new Dictionary<string, string>
        {
            ["Sprache"] = language,
            ["Quelltext"] = source,
            ["Timeout"] = "2",
        });
        var loop = Group("loop").Var("unused", VarType.Double, double.NaN).Var("missing", VarType.Double, 1.0)
            .Var("large", VarType.Int, 9007199254740993L)
            .Add(code, Steps.Code("read", "Ablesen", ctx =>
                StepOutcome.Unrated(double.IsNaN((double)ctx.Get("missing")) && double.IsNaN((double)ctx.Get("unused"))
                    && (long)ctx.Get("large") == 9007199254740994L)));
        var run = new TestRun(Test(loop), new TestRunOptions { Clock = new VirtualClock(), CodeRuntime = CodeBlockTests.SharedRuntime.Value });
        await run.RunAsync().WaitAsync(Slow);
        Assert.Equal(ResultRating.Pass, run.Steps("code").Single().Rating);
        Assert.Equal(true, run.Steps("read").Single().Value);
    }

    [CppFact]
    public async Task Native_Rueckrufe_erhalten_nichtendliche_Double_Werte()
    {
        var host = new Host();
        using var cts = new CancellationTokenSource(Slow);
        var source = "SetVar(\"n\", INFINITY); return std::isinf(Var(\"n\")) && VarText(\"n\") == \"Infinity\" && Read(\"r\") == -INFINITY ? Pass() : Fail();";
        var result = await CodeBlockTests.SharedRuntime.Value.InvokeAsync(new(CodeLanguage.Cpp, source, []), new Dictionary<string, object?>(), host, TimeSpan.FromSeconds(2), cts.Token).WaitAsync(Slow);
        Assert.Equal(ResultRating.Pass, result.Rating);
        Assert.Equal(double.PositiveInfinity, host.Values["n"]);
    }

    [Theory]
    [InlineData(CodeLanguage.CSharp, "SetVar(\"n\", double.PositiveInfinity); SetVar(\"i\", long.MaxValue); return double.IsPositiveInfinity(Var<double>(\"n\")) && Var<long>(\"i\") == long.MaxValue && double.IsNegativeInfinity(Read(\"r\")) ? Pass() : Fail();")]
    [InlineData(CodeLanguage.Python, "set_var('n', float('inf'))\nset_var('i', 9223372036854775807)\nreturn Pass() if var('n') == float('inf') and var('i') == 9223372036854775807 and read('r') == -float('inf') else Fail()")]
    public async Task Rueckrufe_erhalten_nichtendliche_Variablen_und_Int64(CodeLanguage language, string source)
    {
        var host = new Host();
        using var cts = new CancellationTokenSource(Slow);
        var result = await CodeBlockTests.SharedRuntime.Value.InvokeAsync(new(language, source, []), new Dictionary<string, object?>(), host, TimeSpan.FromSeconds(2), cts.Token).WaitAsync(Slow);
        Assert.Equal(ResultRating.Pass, result.Rating);
        Assert.Equal(double.PositiveInfinity, host.Values["n"]);
        Assert.Equal(long.MaxValue, host.Values["i"]);
    }

    [Theory]
    [InlineData(CodeLanguage.Python, "write('r', float('nan'))")]
    [InlineData(CodeLanguage.Python, "modbus_write('r', 'HR0', float('inf'))")]
    public Task Nichtendliche_Sollwerte_erreichen_das_Geraet_nicht(CodeLanguage language, string source)
        => VerifyInvalidDeviceWrite(language, source);

    [CppFact]
    public Task Nichtendlicher_nativer_Geraete_Sollwert_wird_abgewiesen()
        => VerifyInvalidDeviceWrite(CodeLanguage.Cpp, "ModbusWrite(\"r\", \"HR0\", INFINITY);");

    private static async Task VerifyInvalidDeviceWrite(CodeLanguage language, string source)
    {
        var host = new Host();
        using var cts = new CancellationTokenSource(Slow);
        var exception = await Assert.ThrowsAsync<CodeExecutionException>(() => CodeBlockTests.SharedRuntime.Value.InvokeAsync(
            new(language, source, []), new Dictionary<string, object?>(), host, TimeSpan.FromSeconds(2), cts.Token).WaitAsync(Slow));
        Assert.Contains("endlich", exception.Message);
        Assert.Equal(0, host.DeviceCalls);
        Assert.Equal(0, host.Writes);
    }

    [CppFact]
    public async Task Native_Debug_Snapshot_enthaelt_nichtendliche_Werte_und_Int64()
    {
        var host = new Host();
        using var cts = new CancellationTokenSource(Slow);
        var source = "double missing = std::nan(\"\");\ndouble over = INFINITY;\ndouble under = -INFINITY;\nlong long integer = 9007199254740993LL;\nreturn Pass();";
        var result = await CodeBlockTests.SharedRuntime.Value.InvokeAsync(
            new CodeRequest(CodeLanguage.Cpp, source, [], Debug: new CodeDebugConfig(true, [], false, true)),
            new Dictionary<string, object?>(), host, TimeSpan.FromSeconds(2), cts.Token).WaitAsync(Slow);
        Assert.Equal(ResultRating.Pass, result.Rating);
        Assert.Contains(host.DebugEvents, e => Equals(e.Variables.GetValueOrDefault("missing"), double.NaN)
            && Equals(e.Variables.GetValueOrDefault("over"), double.PositiveInfinity)
            && Equals(e.Variables.GetValueOrDefault("under"), double.NegativeInfinity)
            && Equals(e.Variables.GetValueOrDefault("integer"), 9007199254740993L));
    }

    [Theory]
    [InlineData(CodeLanguage.CSharp, "return double.IsPositiveInfinity(ModbusRead(\"r\", \"HR0\")) && double.IsNaN(ModbusRead(\"r\", \"HR1\")) && double.IsNegativeInfinity(ModbusRead(\"r\", \"HR2\")) ? Pass() : Fail();")]
    [InlineData(CodeLanguage.Python, "import math\nreturn Pass() if modbus_read('r', 'HR0') == float('inf') and math.isnan(modbus_read('r', 'HR1')) and modbus_read('r', 'HR2') == -float('inf') else Fail()")]
    public Task Nichtendliche_Geraete_Lesewerte_eindeutig_uebertragen(CodeLanguage language, string source)
        => VerifyDeviceRead(language, source);

    [CppFact]
    public Task Nichtendliche_native_Geraete_Lesewerte_eindeutig_uebertragen()
        => VerifyDeviceRead(CodeLanguage.Cpp, "return ModbusRead(\"r\", \"HR0\") == INFINITY && std::isnan(ModbusRead(\"r\", \"HR1\")) && ModbusRead(\"r\", \"HR2\") == -INFINITY ? Pass() : Fail();");

    private static async Task VerifyDeviceRead(CodeLanguage language, string source)
    {
        var host = new Host();
        using var cts = new CancellationTokenSource(Slow);
        var result = await CodeBlockTests.SharedRuntime.Value.InvokeAsync(new(language, source, []), new Dictionary<string, object?>(), host, TimeSpan.FromSeconds(2), cts.Token).WaitAsync(Slow);
        Assert.Equal(ResultRating.Pass, result.Rating);
        Assert.Equal(3, host.DeviceCalls);
    }

    [Theory]
    [InlineData(CodeLanguage.Python, "return Pass(float('nan'))")]
    [InlineData(CodeLanguage.Python, "return NResult(float('-inf'))")]
    [InlineData(CodeLanguage.Python, "return Measured(1, 0, float('inf'))")]
    [InlineData(CodeLanguage.CSharp, "return Pass(float.NaN);")]
    [InlineData(CodeLanguage.CSharp, "return Measured(1, double.NegativeInfinity, 2);")]
    public Task Nichtendliches_Ergebnis_gibt_sofort_Codefehler(CodeLanguage language, string source)
        => VerifyInvalidOutcome(language, source);

    [CppTheory]
    [InlineData("return Pass(std::nan(\"\"));")]
    [InlineData("return Measured(1, 0, INFINITY);")]
    public Task Nichtendliches_natives_Ergebnis_gibt_sofort_Codefehler(string source)
        => VerifyInvalidOutcome(CodeLanguage.Cpp, source);

    private static async Task VerifyInvalidOutcome(CodeLanguage language, string source)
    {
        var runtime = CodeBlockTests.SharedRuntime.Value;
        var values = new Dictionary<string, object?>();
        using var cts = new CancellationTokenSource(Slow);
        var exception = await Assert.ThrowsAsync<CodeExecutionException>(() => runtime.InvokeAsync(new(language, source, []), values, new Host(), TimeSpan.FromSeconds(2), cts.Token).WaitAsync(Slow));
        Assert.Contains("endlich", exception.Message);
        var result = await runtime.InvokeAsync(new(language, language == CodeLanguage.Python ? "return Pass()" : "return Pass();", []), values, new Host(), TimeSpan.FromSeconds(2), cts.Token).WaitAsync(Slow);
        Assert.Equal(ResultRating.Pass, result.Rating);
    }

    [Fact]
    public async Task Python_Ganzzahl_ausserhalb_Int64_wird_nicht_gerundet()
    {
        var runtime = CodeBlockTests.SharedRuntime.Value;
        var ports = new[] { new CodePort("i", VarType.Int, PortDirection.InOut) };
        using var cts = new CancellationTokenSource(Slow);
        var resultError = await Assert.ThrowsAsync<CodeExecutionException>(() => runtime.InvokeAsync(
            new(CodeLanguage.Python, "return Pass(9223372036854775808)", ports), new Dictionary<string, object?> { ["i"] = 0L }, new Host(), TimeSpan.FromSeconds(2), cts.Token).WaitAsync(Slow));
        Assert.Contains("Int64", resultError.Message);
        var variableError = await Assert.ThrowsAsync<CodeExecutionException>(() => runtime.InvokeAsync(
            new(CodeLanguage.Python, "i = 9223372036854775808", ports), new Dictionary<string, object?> { ["i"] = 0L }, new Host(), TimeSpan.FromSeconds(2), cts.Token).WaitAsync(Slow));
        Assert.Contains("Variable 'i'", variableError.Message);
    }

    [Fact]
    public void Host_Json_Skalare_und_Alttypen()
    {
        var date = new DateTime(2026, 12, 23, 1, 0, 0, DateTimeKind.Utc);
        foreach (var (value, json) in new (object?, string)[]
        {
            (null, "null"), (true, "true"), (false, "false"), (42, "42"), (42L, "42"), (42.0, "42.0"),
            (42.0f, "42.0"), (double.NaN, "[\"$tu.nonfinite\",\"NaN\"]"),
            ("NaN", "\"NaN\""), (date, "\"" + date.ToString("O", System.Globalization.CultureInfo.InvariantCulture) + "\""),
            (ResultRating.Pass, "\"Pass\""),
        })
            Assert.Equal(json, CodeRuntime.ToJson(value)?.ToJsonString() ?? "null");
    }

    [Fact]
    public void Int_wire_Alttypen_und_ungueltige_Werte()
    {
        Assert.Equal(long.MaxValue, WireNumber.ReadInt(JsonNode.Parse("9223372036854775807")!));
        Assert.Equal(123L, WireNumber.ReadInt(JsonNode.Parse("123.9")!));
        Assert.Equal(123L, WireNumber.ReadInt(JsonNode.Parse("\"123\"")!));
        Assert.Throws<InvalidOperationException>(() => WireNumber.ReadInt(JsonNode.Parse("true")!));
        Assert.Throws<OverflowException>(() => WireNumber.ReadInt(JsonNode.Parse("9223372036854775808")!));
    }

    [Theory]
    [InlineData("9223372036854775807", long.MaxValue)]
    [InlineData("-9223372036854775808", long.MinValue)]
    [InlineData("9007199254740993", 9007199254740993L)]
    [InlineData("42.0", 42.0)]
    [InlineData("1e2", 100.0)]
    [InlineData("\"NaN\"", "NaN")]
    [InlineData("[\"$tu.nonfinite\",\"NaN\"]", double.NaN)]
    [InlineData("[\"$tu.nonfinite\",\"Infinity\"]", double.PositiveInfinity)]
    [InlineData("[\"$tu.nonfinite\",\"-Infinity\"]", double.NegativeInfinity)]
    [InlineData("[\"$tu.nonfinite\",\"text\"]", "[\"$tu.nonfinite\",\"text\"]")]
    [InlineData("[\"$tu.nonfinite\",1]", "[\"$tu.nonfinite\",1]")]
    [InlineData("[\"$tu.nonfinite\",{}]", "[\"$tu.nonfinite\",{}]")]
    [InlineData("[\"other\",\"NaN\"]", "[\"other\",\"NaN\"]")]
    [InlineData("[\"$tu.nonfinite\",\"NaN\",1]", "[\"$tu.nonfinite\",\"NaN\",1]")]
    [InlineData("{\"$tu.nonfinite\":\"NaN\"}", "{\"$tu.nonfinite\":\"NaN\"}")]
    [InlineData("[1,\"NaN\"]", "[1,\"NaN\"]")]
    public void JSON_Legacywerte_und_reservierter_Skalarmarker(string json, object expected)
        => Assert.Equal(expected, CodeRuntime.FromJson(JsonNode.Parse(json)));
}

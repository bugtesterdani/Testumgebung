using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed class HtmlOperatorBridgeTests
{
    private sealed class ManualTime : TimeProvider
    {
        public long Time;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Time;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Html_prompt_validation_and_live_rate_preserve_engine_operator_answer(bool withImage)
    {
        Sta.Run(dispatcher =>
        {
            var image = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".png");
            if (withImage) File.WriteAllBytes(image, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a8PgAAAAASUVORK5CYII="));
            var catalog = BlockCatalog.Default;
            var prompt = catalog.Create(BlockCatalog.Operator, "input", parameters: new Dictionary<string, string>
            {
                ["Bild"] = withImage ? image : "", ["Art"] = "Eingabe", ["Text"] = "Zahl eingeben", ["Datentyp"] = "Ganzzahl", ["Pflicht"] = "true", ["Warten"] = "true",
            });
            var wait = catalog.Create(BlockCatalog.Wait, "wait", parameters: new Dictionary<string, string> { ["Dauer"] = "60000" });
            var definition = new TestDefinition("Bridge", "1", new("init", "Init"),
                new GroupDefinition("loop", "Loop").Add(prompt).Add(wait), new("fin", "End"));
            definition.OperatorViews.Add(new("page", [new("index.html", [])]));
            definition.ProgramOperatorView = "page";
            var project = new TestProject(definition);
            var station = new StationViewModel("P1", () => project, new ResourceManager(),
                new WpfUiDispatcher(dispatcher), clock: SystemClock.Instance, operatorViewRuntimeAvailable: () => true);
            var run = station.StartSimulationAsync();
            try
            {
                Until(dispatcher, () => station.CurrentHtmlOperatorDisplay is not null && station.ActiveContent is { IsAwaiting: true });
                var display = station.CurrentHtmlOperatorDisplay!;
                var messages = new List<JsonElement>();
                var clock = new ManualTime();
                var bridge = new HtmlOperatorBridge(station, display.DisplayId, json =>
                {
                    using var doc = JsonDocument.Parse(json);
                    messages.Add(doc.RootElement.Clone());
                }, clock);
                Assert.False(bridge.HandlesPrompts);
                bridge.Receive("[]");
                bridge.Receive("{\"v\":2}");
                bridge.Receive("{\"v\":\"1\"}");
                bridge.Receive("{\"v\":1,\"kind\":\"unknown\"}");
                bridge.Receive(new string('x', OperatorViewInbox.MaximumBytes + 1));
                bridge.Receive("{\"v\":1,\"kind\":\"answer\",\"id\":\"native\"}");
                Assert.False(Reply(messages, "native").GetProperty("ok").GetBoolean());
                bridge.BeginReadyWindow();
                // Inject a trace snapshot without requiring hardware in the UI test.
                typeof(StationViewModel).GetProperty(nameof(StationViewModel.LastHtmlTrace))!.SetValue(station, new WaveformSet([]));
                bridge.Receive("{\"v\":1,\"kind\":\"ready\",\"prompts\":true,\"traces\":true}");
                Assert.True(bridge.HandlesPrompts);
                var id = station.ActiveContent!.DisplayId;
                bridge.Receive("{\"v\":1,\"kind\":\"answer\",\"id\":\"missingDialog\",\"promptId\":\"missing\"}");
                Assert.False(Reply(messages, "missingDialog").GetProperty("ok").GetBoolean());
                bridge.Receive(JsonSerializer.Serialize(new { v = 1, kind = "answer", id = "missingValue", promptId = id }));
                Assert.False(Reply(messages, "missingValue").GetProperty("ok").GetBoolean());
                bridge.Receive(JsonSerializer.Serialize(new { v = 1, kind = "answer", id = "nonScalar", promptId = id, value = new[] { 1, 2 } }));
                Assert.False(Reply(messages, "nonScalar").GetProperty("ok").GetBoolean());
                var publishedPrompt = Assert.Single(messages, message => message.GetProperty("kind").GetString() == "prompt").GetProperty("data")[0];
                Assert.Equal(withImage, publishedPrompt.GetProperty("hasImage").GetBoolean());
                if (withImage)
                {
                    Assert.StartsWith("data:image/png;base64,", publishedPrompt.GetProperty("image").GetString());
                    Assert.DoesNotContain(image, publishedPrompt.GetRawText());
                }
                else Assert.Equal(JsonValueKind.Null, publishedPrompt.GetProperty("image").ValueKind);
                bridge.Receive(JsonSerializer.Serialize(new { v = 1, kind = "answer", id = "bad", promptId = id, value = "invalid" }));
                Assert.True(station.ActiveContent.IsAwaiting);
                Assert.False(Reply(messages, "bad").GetProperty("ok").GetBoolean());
                bridge.Receive(JsonSerializer.Serialize(new { v = 1, kind = "answer", id = "good", promptId = id, value = 42 }));
                Assert.True(Reply(messages, "good").GetProperty("ok").GetBoolean());
                Until(dispatcher, () => station.Run!.Events.OfType<OperatorAnswered>().Any());
                Assert.Equal(42L, Assert.Single(station.Run!.Events.OfType<OperatorAnswered>()).Value);

                for (var tick = 0; tick < 20; tick++)
                {
                    for (var i = 0; i < 100; i++) bridge.Publish();
                    clock.Time += 50;
                }
                Assert.InRange(messages.Count(message => message.GetProperty("kind").GetString() == "live"), 1, 10);
                Assert.InRange(messages.Count(message => message.GetProperty("kind").GetString() == "live"
                    && message.GetProperty("data").GetProperty("traces").ValueKind == JsonValueKind.Array), 1, 4);
                bridge.Receive("{\"v\":1,\"kind\":\"getState\",\"id\":\"state\"}");
                Assert.Equal(JsonValueKind.Object, Reply(messages, "state").GetProperty("data").ValueKind);
                Assert.Empty(Reply(messages, "state").GetProperty("prompts").EnumerateArray());
            }
            finally
            {
                station.RequestAbort();
                Until(dispatcher, () => run.IsCompleted);
                if (withImage) File.Delete(image);
            }
        });
    }

    private static JsonElement Reply(IEnumerable<JsonElement> messages, string id)
        => Assert.Single(messages, message => message.GetProperty("kind").GetString() == "reply"
            && message.GetProperty("id").GetString() == id).GetProperty("data");

    private static void Until(Dispatcher dispatcher, Func<bool> done)
    {
        if (done()) return;
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (done() || DateTime.UtcNow >= deadline) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
        Assert.True(done());
    }
}

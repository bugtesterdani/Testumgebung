using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Testumgebung.Desktop.Views;
using Testumgebung.Domain.Definitions;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed class OperatorViewPreviewTests
{
    private sealed class Host : IOperatorViewHost
    {
        public bool IsRuntimeAvailable => true;
        public List<JsonElement> Sent { get; } = [];
        public bool Disposed { get; private set; }
        public event EventHandler<OperatorViewMessageEventArgs>? MessageReceived;
        public event EventHandler<OperatorViewFailureEventArgs>? Failed { add { } remove { } }
        public Task OpenAsync(OperatorViewDefinition definition, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void SendJson(string json) { using var doc = JsonDocument.Parse(json); Sent.Add(doc.RootElement.Clone()); }
        public void Receive(string json) => MessageReceived?.Invoke(this, new OperatorViewMessageEventArgs(json));
        public void SetVisible(bool visible) { }
        public void Close() { }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Preview_exchanges_only_mock_data_and_dialogs_and_disposes_renderer()
    {
        Sta.Run(dispatcher =>
        {
            var host = new Host();
            var preview = new OperatorViewPreviewWindow(new("preview", [new("index.html", [])]), surface => host);
            preview.Show();
            try
            {
                var panel = Assert.IsType<DockPanel>(preview.Content);
                var tools = Assert.IsType<WrapPanel>(panel.Children[0]);
                var input = Assert.Single(tools.Children.OfType<TextBox>());
                var log = Assert.IsType<TextBox>(panel.Children[1]);
                host.Receive("invalid");
                host.Receive("{\"v\":1}");
                host.Receive("{\"v\":1,\"kind\":\"ready\",\"prompts\":true}");
                input.Text = "{\"phase\":\"demo\"}";
                Click(tools, "Daten senden");
                Click(tools, "Nächster Live-Stand");
                Click(tools, "Dialog auslösen");
                host.Receive("{\"v\":1,\"kind\":\"answer\",\"id\":\"bad\",\"promptId\":\"preview\",\"value\":\"\"}");
                host.Receive("{\"v\":1,\"kind\":\"answer\",\"id\":\"ok\",\"promptId\":\"preview\",\"value\":\"DEMO\"}");
                host.Receive("{\"v\":1,\"kind\":\"getState\",\"id\":\"state\"}");
                host.Receive("{\"v\":1,\"kind\":\"send\",\"type\":\"test\",\"payload\":{}}");
                Assert.Contains("test", log.Text);
                Assert.False(Reply(host, "bad").GetProperty("ok").GetBoolean());
                Assert.True(Reply(host, "ok").GetProperty("ok").GetBoolean());
                Assert.Equal("demo", Reply(host, "state").GetProperty("data").GetProperty("phase").GetString());
                Assert.Empty(Reply(host, "state").GetProperty("prompts").EnumerateArray());
            }
            finally { preview.Close(); }
            Assert.True(host.Disposed);
        });
    }

    private static void Click(Panel panel, string title)
        => Assert.Single(panel.Children.OfType<Button>(), item => Equals(item.Content, title)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static JsonElement Reply(Host host, string id)
        => Assert.Single(host.Sent, message => message.GetProperty("kind").GetString() == "reply"
            && message.GetProperty("id").GetString() == id).GetProperty("data");
}

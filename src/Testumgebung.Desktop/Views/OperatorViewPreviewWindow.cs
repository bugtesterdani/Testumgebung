using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

/// <summary>Developer-only renderer with synthetic data; no station, devices or run are attached.</summary>
public sealed class OperatorViewPreviewWindow : Window
{
    private readonly IOperatorViewHost _host;
    private readonly Queue<long> _messages = new();
    private readonly TextBox _input = new() { Text = "{\"auftrag\":\"DEMO\"}", MinWidth = 250 };
    private readonly TextBox _log = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 110 };
    private readonly OperatorViewDefinition _definition;
    private JsonElement _data = JsonSerializer.SerializeToElement(new { });
    private JsonElement _live = JsonSerializer.SerializeToElement(new { dutId = "DEMO-001", dutNumber = 1, step = "Vorschau", rating = "NRESULT", measurements = Array.Empty<object>() });
    private JsonElement _prompts = JsonSerializer.SerializeToElement(Array.Empty<object>());
    private JsonElement[] _frames = [];
    private int _frame;
    private bool _ready;
    private bool _handlesPrompts;

    public OperatorViewPreviewWindow(OperatorViewDefinition definition, Func<ContentControl, IOperatorViewHost>? createHost = null)
    {
        _definition = definition;
        Title = $"Entwickler-Vorschau · {definition.Name}";
        Width = 1100; Height = 760;
        var panel = new DockPanel();
        var tools = new WrapPanel { Margin = new Thickness(8) };
        tools.Children.Add(new TextBlock { Text = "Offline-Vorschau · keine Geräte", Margin = new Thickness(4) });
        tools.Children.Add(_input);
        AddButton(tools, "Daten senden", SendData);
        AddButton(tools, "Live-Datei laden", LoadLive);
        AddButton(tools, "Nächster Live-Stand", NextLive);
        AddButton(tools, "Dialog auslösen", ShowPrompt);
        DockPanel.SetDock(tools, Dock.Top); panel.Children.Add(tools);
        DockPanel.SetDock(_log, Dock.Bottom); panel.Children.Add(_log);
        var surface = new ContentControl();
        panel.Children.Add(surface); Content = panel;
        _host = createHost?.Invoke(surface) ?? new WebViewOperatorHost(surface);
        _host.MessageReceived += (_, e) => Receive(e.Json);
        _host.Failed += (_, e) => Log("Rendererfehler: " + e);
        Loaded += async (_, _) => await OpenAsync();
        Closed += (_, _) => _host.Dispose();
    }

    private async Task OpenAsync()
    {
        try { await _host.OpenAsync(_definition); }
        catch (Exception ex) { Log(ex.Message); }
    }

    private static void AddButton(Panel panel, string title, Action action)
    {
        var button = new Button { Content = title, Margin = new Thickness(4), Padding = new Thickness(6) };
        button.Click += (_, _) => action();
        panel.Children.Add(button);
    }

    private void SendData()
    {
        try
        {
            using var json = JsonDocument.Parse(_input.Text);
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("JSON-Objekt erwartet.");
            _data = json.RootElement.Clone();
            Send("update", _data);
        }
        catch (JsonException ex) { Log(ex.Message); }
    }

    private void LoadLive()
    {
        var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _frames = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(dialog.FileName)) ?? [];
            _frame = 0;
            NextLive();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { Log(ex.Message); }
    }

    private void NextLive()
    {
        if (_frames.Length > 0) _live = _frames[_frame++ % _frames.Length];
        Send("live", _live);
    }

    private void ShowPrompt()
    {
        if (!_handlesPrompts) { Log("Die Seite hat prompts:true nicht aktiviert; Dialog wäre nativ."); return; }
        _prompts = JsonSerializer.SerializeToElement(new[] { new { id = "preview", title = "Vorschau", text = "Seriennummer eingeben", kind = "Input", required = true, input = "" } });
        Send("prompt", _prompts);
    }

    private void Receive(string json)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(json) > OperatorViewInbox.MaximumBytes || !AcceptRate()) { Log("Nachrichtengröße oder Rate überschritten."); return; }
        Log(json);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var version) || version.GetRawText() != "1") return;
            Handle(root);
        }
        catch (JsonException ex) { Log(ex.Message); }
        catch (InvalidOperationException ex) { Log(ex.Message); }
    }

    private bool AcceptRate()
    {
        var now = Environment.TickCount64;
        while (_messages.TryPeek(out var oldest) && now - oldest >= 1000) _messages.Dequeue();
        if (_messages.Count >= OperatorViewInbox.MaximumPerSecond) return false;
        _messages.Enqueue(now);
        return true;
    }

    private void Handle(JsonElement root)
    {
        if (!root.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String) return;
        switch (kind.GetString())
        {
            case "ready":
                _ready = true;
                _handlesPrompts = root.TryGetProperty("prompts", out var flag) && flag.ValueKind == JsonValueKind.True;
                Send("update", _data); Send("live", _live);
                break;
            case "getState":
                Reply(root, new { data = _data, live = _live, prompts = _prompts });
                break;
            case "answer":
                Answer(root);
                break;
            // send / abort are logged, never executed.
        }
    }

    private void Answer(JsonElement root)
    {
        var ok = _handlesPrompts && _prompts.GetArrayLength() > 0 && ValidAnswer(root);
        Reply(root, new { ok, fehler = ok ? null : "Offener Dialog und Text erforderlich." });
        if (!ok) return;
        _prompts = JsonSerializer.SerializeToElement(Array.Empty<object>());
        Send("prompt", _prompts);
    }

    private static bool ValidAnswer(JsonElement root)
        => root.TryGetProperty("promptId", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() == "preview" &&
           root.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString());

    private void Reply(JsonElement root, object data)
    {
        if (root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
            _host.SendJson(JsonSerializer.Serialize(new { v = 1, kind = "reply", id = id.GetString(), data }));
    }

    private void Send(string kind, object data)
    {
        if (_ready) _host.SendJson(JsonSerializer.Serialize(new { v = 1, kind, data }));
    }

    private void Log(string message)
    {
        _log.AppendText(message[..Math.Min(message.Length, 4096)] + Environment.NewLine);
        if (_log.Text.Length > 32000) _log.Text = _log.Text[^16000..];
        _log.ScrollToEnd();
    }
}

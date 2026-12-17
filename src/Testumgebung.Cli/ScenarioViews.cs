using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;
using Testumgebung.Engine.Blocks;

namespace Testumgebung.Cli;

/// <summary>Headless view driver: the engine remains the only consumer of browser messages.</summary>
public sealed class ScenarioViews(Scenario scenario, TestRun run, ConcurrentQueue<string> problems) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _pending = [];
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _displayData = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _data = new(StringComparer.OrdinalIgnoreCase);
    private string? _program;
    private string? _step;

    public static IEnumerable<string> Validate(Scenario scenario)
    {
        if (scenario.ViewMessages is null || scenario.Expect.ViewData is null)
            throw new InvalidDataException("viewMessages und expect.viewData dürfen nicht null sein.");
        return ValidateMessages(scenario).Concat(ValidateExpectedData(scenario));
    }

    private static IEnumerable<string> ValidateMessages(Scenario scenario)
    {
        foreach (var (step, messages) in scenario.ViewMessages)
        {
            if (string.IsNullOrWhiteSpace(step) || messages is null)
                yield return "viewMessages benötigt eine Schritt-ID und eine Nachrichtenliste.";
            else foreach (var message in messages.Where(message => !ValidMessage(message, scenario.TimeoutSeconds)))
                yield return $"viewMessages.{step}: ungültiger Typ, Payload, Größe oder afterSeconds.";
        }
    }

    private static IEnumerable<string> ValidateExpectedData(Scenario scenario)
    {
        foreach (var (name, data) in scenario.Expect.ViewData)
            if (string.IsNullOrWhiteSpace(name) || data.ValueKind != JsonValueKind.Object)
                yield return $"expect.viewData.{name}: JSON-Objekt erwartet.";
    }

    private static bool ValidMessage(ScenarioViewMessage? message, int timeout)
        => message is not null && OperatorViewInbox.ValidType(message.Type) &&
           message.Payload.ValueKind != JsonValueKind.Undefined &&
           Encoding.UTF8.GetByteCount(message.Payload.GetRawText()) <= OperatorViewInbox.MaximumBytes &&
           double.IsFinite(message.AfterSeconds) && message.AfterSeconds >= 0 && message.AfterSeconds < timeout;

    public static IEnumerable<string> CheckProject(Scenario scenario, TestDefinition definition)
    {
        foreach (var key in scenario.ViewMessages.Keys)
            if (definition.Find(key) is not StepDefinition { BlockType: OperatorViewBlocks.Wait })
                yield return $"viewMessages.{key}: kein Schritt 'Auf Werkeransicht warten'.";
        foreach (var name in scenario.Expect.ViewData.Keys)
            if (!definition.OperatorViews.Any(view => OperatorViewValidation.SameName(view.Name, name)))
                yield return $"expect.viewData.{name}: Werkeransicht fehlt.";
    }

    public void Handle(EngineEvent item)
    {
        switch (item)
        {
            case OperatorViewOpened opened:
                _names[opened.DisplayId] = opened.Name;
                _data[opened.Name] = opened.Json;
                _displayData[opened.DisplayId] = opened.Json;
                if (opened.IsProgramView) _program = opened.DisplayId;
                else _step = opened.DisplayId;
                break;
            case OperatorViewUpdated update:
                Update(update);
                break;
            case OperatorViewClosed closed:
                if (_step == closed.DisplayId) _step = null;
                if (_program == closed.DisplayId) _program = null;
                _names.Remove(closed.DisplayId);
                _displayData.Remove(closed.DisplayId);
                break;
            case StepStarted started:
                Schedule(started.NodeId);
                break;
        }
    }

    private void Update(OperatorViewUpdated update)
    {
        if (!_names.TryGetValue(update.DisplayId, out var name)) return;
        var json = update.Merge ? TestRun.MergeViewObjects(_displayData[update.DisplayId], update.Json) : update.Json;
        _displayData[update.DisplayId] = json;
        _data[name] = json;
    }

    private void Schedule(string step)
    {
        if (!scenario.ViewMessages.TryGetValue(step, out var messages)) return;
        var id = _step ?? _program;
        if (id is null)
        {
            problems.Enqueue($"viewMessages.{step}: keine sichtbare Ansicht.");
            return;
        }
        foreach (var message in messages.Where(message => message.AfterSeconds == 0)) Send(step, id, message);
        foreach (var message in messages.Where(message => message.AfterSeconds > 0))
            _pending.Add(SendLaterAsync(step, id, message, _stop.Token));
    }

    private async Task SendLaterAsync(string step, string id, ScenarioViewMessage message, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(message.AfterSeconds), token).ConfigureAwait(false);
            if (!token.IsCancellationRequested) Send(step, id, message);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void Send(string step, string id, ScenarioViewMessage message)
    {
        var result = run.PostViewMessage(id, message.Type, message.Payload.GetRawText());
        if (result != OperatorViewPostResult.Accepted)
            problems.Enqueue($"viewMessages.{step}: Nachricht '{message.Type}' abgelehnt ({result}).");
    }

    public async Task FinishAsync()
    {
        _stop.Cancel();
        await Task.WhenAll(_pending).ConfigureAwait(false);
    }

    public void Compare(string suite, Report report)
    {
        foreach (var (name, expected) in scenario.Expect.ViewData)
        {
            var label = "Werkeransicht " + name;
            if (!_data.TryGetValue(name, out var actual))
            {
                report.Fail(suite, label, "Ansicht wurde nicht geöffnet.");
                continue;
            }
            using var json = JsonDocument.Parse(actual);
            if (JsonElement.DeepEquals(expected, json.RootElement)) report.Pass(suite, label, actual, actual);
            else report.Fail(suite, label, $"erwartet {expected.GetRawText()}, erhalten {actual}");
        }
    }

    public void Dispose() => _stop.Dispose();
}

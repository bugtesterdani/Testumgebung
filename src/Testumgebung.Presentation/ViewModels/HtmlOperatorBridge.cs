using System.Text;
using System.Text.Json;
using Testumgebung.Engine;

namespace Testumgebung.Presentation.ViewModels;

/// <summary>One browser session. All operations are mediated by its owning station.</summary>
public sealed class HtmlOperatorBridge(StationViewModel station, string displayId, Action<string> send, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Queue<long> _messages = new();
    private long? _lastWarning;
    private string? _lastData;
    private string? _lastPrompts;
    private long? _lastLive;
    private long? _lastTrace;
    private long? _readySince;
    private object? _traceSnapshot;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<OperatorContentViewModel, PromptImage> _promptImages = new();
    private sealed record PromptImage(string? DataUrl);

    public void BeginReadyWindow() => _readySince ??= _clock.GetTimestamp();

    public bool Ready { get; private set; }
    public bool HandlesPrompts { get; private set; }
    public bool WantsTraces { get; private set; }

    private HtmlOperatorDisplay? Display => station.IsRunning && !station.StartupBlocked && !station.EmergencyBlocked
        && station.Run is { IsEmergencyStopped: false } && station.FindHtmlDisplay(displayId) is { } display ? display : null;

    private bool IsActive => station.CurrentHtmlOperatorDisplay?.DisplayId == displayId;

    public void Receive(string json)
    {
        if (Display is null) return;
        if (Encoding.UTF8.GetByteCount(json) > OperatorViewInbox.MaximumBytes || !AcceptRate())
        {
            Warn("Nachrichtengröße oder Rate überschritten.");
            return;
        }
        try
        {
            using var document = JsonDocument.Parse(json);
            Dispatch(ValidateEnvelope(document.RootElement));
        }
        catch (JsonException) { Warn("Ungültige HTML-Nachricht."); }
        catch (InvalidOperationException) { Warn("Ungültige HTML-Nachricht."); }
    }

    private static JsonElement ValidateEnvelope(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var version)
            || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v != 1)
            throw new JsonException("Unbekannte Brückenversion.");
        return root;
    }

    private void Dispatch(JsonElement root)
    {
        switch (ReadString(root, "kind"))
        {
            case "ready":
                AcceptReady(root);
                break;
            case "send":
                var type = ReadString(root, "type") ?? "";
                var payload = root.TryGetProperty("payload", out var value) ? value.GetRawText() : "null";
                station.PostHtmlViewMessage(displayId, type, payload);
                break;
            case "getState":
                Reply(root, State());
                break;
            case "answer":
                Reply(root, Answer(root));
                break;
            case "abort":
                if (IsActive && station.CanAbort) station.RequestAbort();
                break;
            default:
                Warn("Unbekannte HTML-Nachricht.");
                break;
        }
    }

    private void AcceptReady(JsonElement root)
    {
        Ready = true;
        HandlesPrompts = ReadFlag(root, "prompts") && (_readySince is null || _clock.GetElapsedTime(_readySince.Value) <= TimeSpan.FromSeconds(2));
        WantsTraces = ReadFlag(root, "traces");
        _lastData = _lastPrompts = null;
        Publish();
    }

    private static string? ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static bool ReadFlag(JsonElement root, string name)
        => root.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.True;

    private object Answer(JsonElement root)
    {
        if (!HandlesPrompts || !IsActive) return new { ok = false, fehler = "Native Dialoge sind aktiv." };
        var id = ReadString(root, "promptId");
        var prompt = station.Contents.FirstOrDefault(content => content.IsAwaiting && content.DisplayId == id);
        if (prompt is null) return new { ok = false, fehler = "Dialog ist nicht mehr offen." };
        if (!CanHandlePrompt(prompt)) return new { ok = false, fehler = "Dieser Dialog wird nativ bestätigt." };
        if (!root.TryGetProperty("value", out var value)) return new { ok = false, fehler = "Antwort fehlt." };
        try
        {
            var error = prompt.TryAnswerFromView(Scalar(value));
            return new { ok = error is null, fehler = error };
        }
        catch (JsonException) { return new { ok = false, fehler = "Antwort muss skalar sein." }; }
    }

    private static object? Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when value.TryGetInt64(out var n) => n,
        JsonValueKind.Number => value.GetDouble(),
        _ => throw new JsonException("Antwort muss skalar sein."),
    };

    private object State() => new
    {
        data = ParseData(Display?.Json ?? "{}"),
        live = Display?.LiveData == true ? Live(includeTrace: true) : null,
        traces = WantsTraces ? _traceSnapshot : null,
        prompts = Prompts(),
    };

    private static JsonElement ParseData(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private object Live(bool includeTrace) => new
    {
        state = station.State.ToString(),
        status = station.StatusText,
        dutId = station.CurrentDutId,
        dutNumber = station.DutCount,
        step = station.CurrentStepName,
        path = station.CurrentStepPath,
        rating = station.DutResultText,
        recentRatings = station.Protocol.Reverse().Where(row => row.Rating is not null && row.NodeId is not null).Take(20)
            .Select(row => new { row.NodeId, name = row.Text, rating = row.Rating!.Value.ToString(), row.Time }).ToArray(),
        measurements = station.Measurements.Select(row => new
        { row.Name, row.Value, row.Unit, row.Limits, rating = row.Rating.ToString() }).ToArray(),
        abortRequested = station.IsAborting,
        paused = station.State == Testumgebung.Contracts.EngineState.PausedBeforeResultReturn,
        traces = WantsTraces && includeTrace ? _traceSnapshot : null,
    };

    private object[] Prompts(bool includeImage = true) => !IsActive ? [] : station.Contents.Where(content => content.IsAwaiting && (!content.HasImage || ImageFor(content) is not null)).Select(content => (object)new
    {
        id = content.DisplayId, title = content.Title, text = content.Text,
        kind = content.Prompt.Kind.ToString(), content.Required, content.Unit, content.Choices,
        content.RangeText, content.Input, content.Error, hasImage = content.HasImage,
        image = includeImage ? ImageFor(content) : null,
    }).ToArray();

    public bool CanHandlePrompt(OperatorContentViewModel prompt)
        => HandlesPrompts && (!prompt.HasImage || ImageFor(prompt) is not null);

    private string? ImageFor(OperatorContentViewModel prompt)
        => !prompt.HasImage ? null : _promptImages.GetValue(prompt, item => new(ReadPromptImage(item.ImagePath))).DataUrl;

    // Only the explicitly displayed image is copied, never its file path.
    // Unsupported or oversized images stay in the native overlay.
    private static string? ReadPromptImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        try
        {
            var mime = PromptImageMime(path);
            if (mime is null) return null;
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > 5 * 1024 * 1024) return null;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (!MatchesImageSignature(mime, bytes)) return null;
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private static string? PromptImageMime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => null,
    };

    private static bool MatchesImageSignature(string mime, ReadOnlySpan<byte> bytes) => mime switch
    {
        "image/png" => bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
        "image/jpeg" => bytes.StartsWith(new byte[] { 255, 216, 255 }),
        "image/gif" => bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8),
        "image/webp" => bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8),
        _ => false,
    };

    public void Publish()
    {
        var display = Display;
        if (!Ready || display is null) return;
        if (_lastData != display.Json)
        {
            _lastData = display.Json;
            Send("update", ParseData(display.Json));
        }
        PublishPrompts();
        PublishLive(display);
    }

    private void PublishPrompts()
    {
        if (!HandlesPrompts) return;
        var prompts = JsonSerializer.Serialize(Prompts(false), JsonOptions);
        if (_lastPrompts == prompts) return;
        _lastPrompts = prompts;
        Send("prompt", Prompts());
    }

    private void PublishLive(HtmlOperatorDisplay display)
    {
        var now = _clock.GetTimestamp();
        if (display.LiveData && (_lastLive is null || _clock.GetElapsedTime(_lastLive.Value, now) >= TimeSpan.FromMilliseconds(100)))
        {
            _lastLive = now;
            var traceUpdated = RefreshTrace(now);
            Send("live", Live(traceUpdated));
        }
    }

    private bool RefreshTrace(long now)
    {
        if (!WantsTraces || (_lastTrace is { } last && _clock.GetElapsedTime(last, now) < TimeSpan.FromMilliseconds(250))) return false;
        _lastTrace = now;
        _traceSnapshot = station.LastHtmlTrace?.Channels.Take(8).Select(channel =>
        {
            // Bound the display payload independently of the full result recording.
            var count = Math.Min(512, channel.Count);
            var points = Enumerable.Range(0, count).Select(index => TracePoint(channel,
                count < 2 ? 0 : (int)((long)index * (channel.Count - 1) / (count - 1)))).ToArray();
            return new { channel.Channel, channel.Unit, totalSamples = channel.Count, points };
        }).ToArray();
        return true;
    }

    private static object TracePoint(Testumgebung.Contracts.Waveform channel, int index)
    {
        var time = channel.TimeOf(index);
        var value = channel.Values[index];
        return new { time = double.IsFinite(time) ? (double?)time : null, value = double.IsFinite(value) ? (double?)value : null };
    }

    private void Reply(JsonElement root, object data)
    {
        if (ReadString(root, "id") is { Length: > 0 and <= 64 } id)
            send(JsonSerializer.Serialize(new { v = 1, kind = "reply", id, data }, JsonOptions));
    }

    private void Send(string kind, object data)
        => send(JsonSerializer.Serialize(new { v = 1, kind, data }, JsonOptions));

    private bool AcceptRate()
    {
        var now = _clock.GetTimestamp();
        while (_messages.TryPeek(out var oldest) && _clock.GetElapsedTime(oldest, now) >= TimeSpan.FromSeconds(1))
            _messages.Dequeue();
        if (_messages.Count >= OperatorViewInbox.MaximumPerSecond) return false;
        _messages.Enqueue(now);
        return true;
    }

    private void Warn(string reason)
    {
        var now = _clock.GetTimestamp();
        if (_lastWarning is { } previous && _clock.GetElapsedTime(previous, now) < TimeSpan.FromSeconds(1)) return;
        _lastWarning = now;
        station.LogHtmlBridgeWarning(reason);
    }
}

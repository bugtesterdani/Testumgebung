using System.Collections;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Testumgebung.Contracts;
using Testumgebung.Engine;
using Testumgebung.Domain.Scopes;

namespace Testumgebung.Persistence.Results;

/// <summary>Diagnostic-only, bounded producer queue. A dedicated thread owns the stream.</summary>
public sealed class RunTraceRecorder : IRunTraceSink, IDisposable
{
    private readonly Channel<object> _queue;
    private readonly Thread _writer;
    private readonly Func<Stream> _open;
    private readonly object _header;
    private readonly long _limit;
    private readonly Action<string>? _error;
    private readonly string[] _secrets;
    private long _drops;
    private long _sequence;
    private long _reportedDrops;
    private long _bytes;
    private object? _result;
    private int _closed;
    private TestRun? _run;
    private string? _failure;
    private int _failureReported;
    private readonly Dictionary<string, DateTimeOffset> _stepStarts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _suppressed = new(StringComparer.Ordinal);
    private readonly Action? _afterClose;
    private readonly Dictionary<string, DateTimeOffset> _last = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, Converters = { new JsonStringEnumConverter() } };
    private static readonly string[] Sensitive = ["passwort", "password", "kennwort", "token", "secret", "apikey"];
    // PIN als eigenes Namenssegment oder typische Anmeldewortbildung, nicht als
    // Teil von „Spindel“ bzw. einer nummerierten elektrischen Kontaktbezeichnung.
    private static readonly Regex PinName = new(
        @"pin(?:(?![\p{L}\p{N}])|\d+(?=$|[^\p{L}\p{N}_])|(?:\d+[_ -]?)?(?:code|nummer|number|wert|value|credential|zugang|login|auth|key|schluessel|schlüssel))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PinCamelCase = new(
        @"(?<=[\p{Ll}\p{Nd}])(?:Pin|PIN)(?:(?![\p{Ll}\p{Nd}])|\d+(?=$|[^\p{L}\p{N}_]))|(?<![\p{L}\p{N}])(?:pin|Pin|PIN)(?=\p{Lu})",
        RegexOptions.CultureInvariant);

    public RunTraceRecorder(Func<Stream> open, object header, long maxBytes = 500L * 1024 * 1024,
        int capacity = 100_000, Action<string>? error = null, IEnumerable<string>? secrets = null, Action? afterClose = null)
    {
        _open = open;
        _afterClose = afterClose;
        _header = header;
        _limit = maxBytes;
        _error = error;
        _secrets = secrets?.Where(value => !string.IsNullOrEmpty(value)).ToArray() ?? [];
        _queue = Channel.CreateBounded<object>(new BoundedChannelOptions(capacity)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "Ablaufaufzeichnung" };
        _writer.Start();
    }

    public void Attach(TestRun run)
    {
        _run = run;
        run.EventRaised += OnEvent;
        if (Volatile.Read(ref _closed) != 0) run.EventRaised -= OnEvent;
        ReportFailureToRun();
    }

    private void OnEvent(EngineEvent value) => Enqueue(value);
    public void Record(RunTraceEntry entry) => Enqueue(entry);

    internal void RecordSnapshot(IEnumerable<object> entries)
    {
        foreach (var entry in entries) Enqueue(entry);
    }

    private void Enqueue(object value)
    {
        if (Volatile.Read(ref _closed) != 0) return;
        if (!_queue.Writer.TryWrite(value)) Interlocked.Increment(ref _drops);
    }

    public void Complete(object? result)
    {
        _result = result;
        Interlocked.Exchange(ref _closed, 1);
        _queue.Writer.TryComplete();
        if (_run is { } run) run.EventRaised -= OnEvent;
    }

    /// <summary>True as soon as the recorder stops accepting entries, even if the footer is still being written.</summary>
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    public bool WaitForClose(TimeSpan timeout) => _writer.Join(timeout);
    public void Dispose() => Complete(_result);

    private void WriteLoop()
    {
        try
        {
            using var stream = _open();
            Write(stream, new { k = "header", format = 1, metadata = Clean(_header), t = Timestamp(DateTimeOffset.Now) });
            var reason = Drain(stream);
            FinishFile(stream, reason);
            stream.Flush();
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _closed, 1);
            _queue.Writer.TryComplete();
            try { var message = "Ablaufaufzeichnung abgebrochen: " + ex.Message; Volatile.Write(ref _failure, message); ReportFailureToRun(); _error?.Invoke(message); }
            catch (Exception) { }
        }
        finally
        {
            if (_run is { } run) run.EventRaised -= OnEvent;
            while (_queue.Reader.TryRead(out _)) { }
            try { _afterClose?.Invoke(); } catch (Exception) { }
        }
    }

    private string Drain(Stream stream)
    {
        var lastFlush = Stopwatch.StartNew();
        while (true)
        {
            if (_queue.Reader.TryRead(out var entry))
            {
                if (_bytes >= _limit)
                {
                    Interlocked.Increment(ref _drops);
                    return "Grenze erreicht";
                }
                try { ReportDrops(stream); WriteEntry(stream, entry); }
                catch (TraceLimitReachedException)
                {
                    _sequence--;
                    Interlocked.Increment(ref _drops);
                    return "Grenze erreicht";
                }
            }
            else if (_queue.Reader.Completion.IsCompleted) return "abgeschlossen";
            else Thread.Sleep(20);
            if (lastFlush.ElapsedMilliseconds >= 900)
            {
                stream.Flush();
                lastFlush.Restart();
            }
        }
    }

    private void FinishFile(Stream stream, string reason)
    {
        Interlocked.Exchange(ref _closed, 1);
        _queue.Writer.TryComplete();
        while (_queue.Reader.TryRead(out _)) Interlocked.Increment(ref _drops);
        if (reason != "Grenze erreicht")
        {
            try
            {
                ReportDrops(stream);
                foreach (var (key, count) in _suppressed) Write(stream, new { t = Timestamp(DateTimeOffset.Now), seq = ++_sequence, k = "summarized", key, count }, bounded: true);
            }
            catch (TraceLimitReachedException) { _sequence--; reason = "Grenze erreicht"; }
        }
        Write(stream, new { k = "footer", t = Timestamp(DateTimeOffset.Now), result = Clean(_result), entries = _sequence, discarded = Interlocked.Read(ref _drops), reason });
    }

    private void ReportFailureToRun()
    {
        if (Volatile.Read(ref _failure) is { } message && _run is { } run && Interlocked.Exchange(ref _failureReported, 1) == 0)
            run.ReportTraceFailure(message);
    }

    private void ReportDrops(Stream stream)
    {
        var total = Interlocked.Read(ref _drops);
        if (total == _reportedDrops) return;
        Write(stream, new { t = DateTimeOffset.Now, seq = ++_sequence, k = "discarded", count = total - _reportedDrops }, bounded: true);
        _reportedDrops = total;
    }

    private void WriteEntry(Stream stream, object entry)
    {
        if (entry is EngineEvent ev) WriteEngineEvent(stream, ev);
        else if (entry is RunTraceEntry trace)
            Write(stream, new { t = Timestamp(trace.Time), seq = ++_sequence, k = trace.Kind, node = trace.Node, path = trace.Path, it = trace.Iteration, data = Clean(trace.Payload) }, bounded: true);
    }

    private void WriteEngineEvent(Stream stream, EngineEvent ev)
    {
        if (!AllowEvent(ev)) return;
        var (node, path, iteration) = EventContext(ev);
        var durationMs = StepDuration(ev);
        Write(stream, new { t = Timestamp(ev.Time), seq = ++_sequence, k = ev.GetType().Name, node, path, it = iteration, durationMs, data = Clean(ev) }, bounded: true);
    }

    private static (string? Node, string? Path, int? Iteration) EventContext(EngineEvent ev) => ev switch
    {
        NodeEvent node => (node.NodeId, node.Path, node.Iteration),
        Diagnostic diagnostic => (diagnostic.NodeId, diagnostic.Path, diagnostic.Iteration),
        TraceUpdated trace => (trace.NodeId, trace.Path, trace.Iteration),
        _ => (null, null, null),
    };

    private bool AllowEvent(EngineEvent ev) => ev switch
    {
        TraceUpdated curve => Allow("curve:" + curve.NodeId + ":" + string.Join(",", curve.Data.Channels.Select(channel => channel.Channel)), ev.Time, 1000),
        LiveOutputReported live => Allow("live:" + live.NodeId, ev.Time, 100),
        _ => true,
    };

    private double? StepDuration(EngineEvent ev)
    {
        if (ev is not NodeEvent node) return null;
        var key = $"{node.NodeId}|{node.Path}|{node.Iteration}";
        if (ev is StepStarted) _stepStarts[key] = ev.Time;
        if (ev is StepCompleted && _stepStarts.Remove(key, out var started)) return (ev.Time - started).TotalMilliseconds;
        return null;
    }

    private bool Allow(string key, DateTimeOffset time, int milliseconds)
    {
        if (_last.TryGetValue(key, out var last) && (time - last).TotalMilliseconds < milliseconds)
        {
            _suppressed[key] = _suppressed.GetValueOrDefault(key) + 1;
            return false;
        }
        _last[key] = time;
        return true;
    }

    private static string Timestamp(DateTimeOffset time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture);

    private sealed class TraceLimitReachedException : Exception { }

    private void Write(Stream stream, object value, bool bounded = false)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Json) + "\n");
        if (bounded && _bytes + bytes.Length + 4096 > _limit) throw new TraceLimitReachedException();
        stream.Write(bytes);
        _bytes += bytes.Length;
    }

    internal static bool IsSecret(string name) => Sensitive.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase))
        || PinName.IsMatch(name) || PinCamelCase.IsMatch(name);

    // Gerätekonfiguration kann beliebig benannte Zugangsdaten enthalten. Dort
    // bleibt die bisherige konservative PIN-Suche auch für unbekannte Komposita.
    internal static bool IsConfiguredSecret(string name)
        => IsSecret(name) || name.Contains("pin", StringComparison.OrdinalIgnoreCase);

    private object CleanString(string text)
    {
        foreach (var secret in _secrets)
        {
            text = text.Replace(secret, "***", StringComparison.Ordinal);
            var bytes = Encoding.UTF8.GetBytes(secret);
            text = text.Replace(Convert.ToHexString(bytes), "***", StringComparison.OrdinalIgnoreCase);
            text = text.Replace(string.Join(" ", bytes.Select(value => value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture))), "***", StringComparison.OrdinalIgnoreCase);
        }
        return text.Length <= 2000 ? text : new { text = text[..2000], length = text.Length };
    }

    private object? Clean(object? value, int depth = 0)
    {
        if (value is null || depth > 12) return null;
        if (value is string text) return CleanString(text);
        if (IsScalar(value)) return value;
        if (value is Waveform or WaveformSet or byte[]) return CleanMeasurement(value, depth);
        if (value is IDictionary dictionary) return CleanDictionary(dictionary, depth);
        if (value is IEnumerable list) return list.Cast<object?>().Select(item => Clean(item, depth + 1)).ToArray();
        return CleanProperties(MaskNamedValue(value), depth);
    }

    private static bool IsScalar(object value) => value.GetType().IsPrimitive || value.GetType().IsEnum ||
        value is decimal or DateTimeOffset or DateTime or TimeSpan or Guid;

    private static object MaskNamedValue(object value) => value switch
    {
        VariableTraceValue variable when IsSecret(variable.Name) => variable with { Old = "***", New = "***" },
        DebugVariable debug when IsSecret(debug.Name) => debug with { Value = "***" },
        CodeDebugVariable code when IsSecret(code.Name) => code with { Value = "***" },
        VariableSnapshot snapshot when IsSecret(snapshot.Name) => snapshot with { Value = "***" },
        DevelopmentEvent development when IsSecret(development.Details) => new { development.User, development.Kind, Details = "***" },
        _ => value,
    };

    private object CleanMeasurement(object value, int depth) => value switch
    {
        Waveform wave => new { wave.Channel, wave.Unit, wave.Count, Min = wave.Values.DefaultIfEmpty().Min(), Max = wave.Values.DefaultIfEmpty().Max() },
        WaveformSet set => set.Channels.Select(channel => Clean(channel, depth + 1)).ToArray(),
        byte[] bytes => new { hex = CleanString(Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 256)))), length = bytes.Length },
        _ => throw new ArgumentException("Unbekannter Messwerttyp.", nameof(value)),
    };

    private Dictionary<string, object?> CleanDictionary(IDictionary dictionary, int depth)
    {
        var fields = new Dictionary<string, object?>();
        foreach (DictionaryEntry item in dictionary)
            if (item.Key is string key) fields[key] = IsSecret(key) ? "***" : Clean(item.Value, depth + 1);
        return fields;
    }

    private Dictionary<string, object?> CleanProperties(object value, int depth) => value.GetType().GetProperties()
        .Where(property => property.CanRead && property.GetIndexParameters().Length == 0)
        .ToDictionary(property => property.Name, property => IsSecret(property.Name) ? "***" : Clean(property.GetValue(value), depth + 1));

}

using Testumgebung.Contracts;
using Testumgebung.Engine;
using Testumgebung.Persistence.Stations;

namespace Testumgebung.Persistence.Results;

/// <summary>In-memory diagnostic sink. Only a capture starts an independent writer.</summary>
public sealed class FlightRecorder : IFlightRecorder
{
    private readonly FlightRecorderBuffer _buffer;
    private readonly FlightRecorderRateLimit _rate;
    private readonly StationSetup _setup;
    private readonly string _directory, _runId;
    private readonly object _header;
    private readonly Action<Exception> _log;
    private readonly Action? _completed;
    private readonly Action<string, object, object[]> _write;
    private readonly object _captureGate = new();
    private bool _closed;

    public FlightRecorder(int capacity, FlightRecorderRateLimit rate, StationSetup setup, string directory,
        string runId, object header, Action<Exception>? log = null, Action<string, object, object[]>? write = null, Action? completed = null)
    {
        _buffer = new(capacity);
        _rate = rate;
        _setup = setup;
        _directory = directory;
        _runId = runId;
        _header = header;
        _log = log ?? (_ => { });
        _write = write ?? WriteSnapshot;
        _completed = completed;
    }

    public void Record(RunTraceEntry entry) => _buffer.Add(entry);
    public void RecordEvent(EngineEvent entry) => _buffer.Add(entry);

    public string? Capture(string reason, object details)
    {
        lock (_captureGate)
        {
            if (_closed) return null;
            if (!_rate.TryReserve(out var suppressed)) return null;
            var now = DateTimeOffset.UtcNow;
            var path = Path.Combine(_directory, RunTraceFiles.FlightFileName(_runId, now));
            _buffer.Add(new RunTraceEntry(now, "flight-trigger", null, null, 0, details));
            var entries = _buffer.Snapshot(out var versionBeforeSnapshot);
            var header = new { Art = "Flugschreiber", Anlass = reason, UnterdrueckteDateien = suppressed, RunId = _runId, Lauf = _header, Zeitpunkt = now, VersionBeforeSnapshot = versionBeforeSnapshot };
            var worker = new Thread(() => Export(path, header, entries)) { IsBackground = true, Name = "Flugschreiber-Export" };
            worker.Start();
            return path;
        }
    }

    private void Export(string path, object header, object[] entries)
    {
        try { _write(path, header, entries); }
        catch (Exception ex) { TryLog(ex); }
    }

    private void WriteSnapshot(string path, object header, object[] entries)
    {
        var recorder = RunTraceFiles.CreateAtPath(_setup, path, header,
            afterClose: _completed, error: message => TryLog(new IOException(message)), capacity: Math.Max(1, entries.Length));
        recorder.RecordSnapshot(entries);
        recorder.Complete(null);
    }

    public void Close()
    {
        lock (_captureGate)
        {
            _closed = true;
            _buffer.Close();
        }
    }

    private void TryLog(Exception ex)
    {
        try { _log(ex); }
        catch (Exception) { }
    }
}

using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;
using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence.Stations;

namespace Testumgebung.Presentation.ViewModels;

/// <summary>Only the native plot is throttled; the engine, recorder and HTML bridge retain their own paths.</summary>
public sealed partial class StationViewModel
{
    private TraceUpdated? _pendingTrace;
    private DateTimeOffset _lastTraceDraw;
    private bool _traceStarted, _traceViolation, _traceScheduled;

    private TimeSpan TraceInterval => TimeSpan.FromMilliseconds(_coordinator?.Setup.Anzeige.KurveAktualisierungMs ?? DisplaySettings.DefaultCurveUpdateMs);

    private void ReceiveLiveTrace(TraceUpdated trace)
    {
        LastHtmlTrace = trace.Data;
        _pendingTrace = trace;
        var violation = FirstTraceViolation(trace);
        if (!_traceStarted || violation || _clock.Now - _lastTraceDraw >= TraceInterval)
            FlushLiveTrace();
        else ScheduleLiveTrace();
    }

    private bool FirstTraceViolation(TraceUpdated trace)
        => !_traceViolation && (trace.HasEnvelopeViolation ?? trace.Data.Channels.Any(channel => EnvelopeTraceMetadata.Decode(channel.Quality)?.Violations.Length > 0));

    private void ScheduleLiveTrace()
    {
        if (_traceScheduled) return;
        var due = _lastTraceDraw + TraceInterval;
        var remaining = due - _clock.Now;
        if (remaining <= TimeSpan.Zero) { FlushLiveTrace(); return; }
        _traceScheduled = true;
        _ui.PostBackground(() => OnTraceTimer(due), remaining);
    }

    private void OnTraceTimer(DateTimeOffset due)
    {
        _traceScheduled = false;
        if (_pendingTrace is null) return;
        // Simple host dispatchers may execute a delayed callback immediately. Do not spin or
        // draw early: a later sample or an acquisition/run boundary will flush the pending data.
        if (_clock.Now < due) return;
        if (_clock.Now - _lastTraceDraw >= TraceInterval) FlushLiveTrace();
        else ScheduleLiveTrace(); // A forced draw may have moved the next ordinary deadline.
    }

    private void FlushLiveTrace()
    {
        if (_pendingTrace is not { } trace) return;
        _pendingTrace = null;
        LiveWaveform.SetData(trace.Data);
        _lastTraceDraw = _clock.Now;
        _traceStarted = true;
        _traceViolation = LiveWaveform.HasEnvelopeViolation;
        LiveWaveformTitle = _traceViolation ? "Messwertverlauf · FAIL festgestellt · Aufnahme läuft" : "Messwertverlauf · Aufnahme läuft";
    }

    private void BeginLiveTrace()
    {
        FlushLiveTrace();
        _traceStarted = _traceViolation = false;
    }

    private void ResetLiveTrace()
    {
        _pendingTrace = null;
        _traceStarted = _traceViolation = false;
        // An already posted callback is harmless. Keep its reservation until it runs.
        LiveWaveform.Clear();
        LiveWaveformTitle = null;
    }

    private string? TraceBlock(string nodeId) => (_run?.Definition.Find(nodeId) as StepDefinition)?.BlockType;

    private void BeginTraceStep(StepStarted step)
    {
        if (TraceBlock(step.NodeId) is TraceBlocks.Start or TraceBlocks.Record) BeginLiveTrace();
    }

    private void FinishTraceStep(StepCompleted step)
    {
        if (step.Value is WaveformSet { Channels.Count: > 0 } waves)
        {
            _pendingTrace = null;
            _traceStarted = _traceViolation = false;
            LiveWaveform.SetData(waves);
            LiveWaveformTitle = $"{Last(step.Path)} · {step.Time.ToLocalTime():HH:mm:ss} · {waves}";
            return;
        }
        // A manual point step completes after each sample; only final/cancelled acquisitions
        // force the preview through. Otherwise that step would bypass the throttle.
        if (_pendingTrace is null) return;
        var block = TraceBlock(step.NodeId);
        if (step.Cancelled || block is TraceBlocks.Stop or TraceBlocks.Record ||
            (_pendingTrace.NodeId == step.NodeId && block != TraceBlocks.Point))
            FlushLiveTrace();
    }
}

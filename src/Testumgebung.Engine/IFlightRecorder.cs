using Testumgebung.Contracts;

namespace Testumgebung.Engine;

/// <summary>Optional diagnostic sink. Implementations must not perform disk I/O or wait for a writer on the caller.</summary>
public interface IFlightRecorder : IRunTraceSink
{
    void RecordEvent(EngineEvent entry);
    string? Capture(string reason, object details);
    void Close();
}

public sealed partial class TestRun
{
    private int _pendingAbortPublications;
    private int _flightCloseRequested;

    private void BeginAbortPublication() => Interlocked.Increment(ref _pendingAbortPublications);

    private void EndAbortPublication()
    {
        if (Interlocked.Decrement(ref _pendingAbortPublications) == 0) TryCloseFlightAfterAbortPublication();
    }

    private void RequestFlightClose()
    {
        if (Options.FlightRecorder is null) return;
        Volatile.Write(ref _flightCloseRequested, 1);
        TryCloseFlightAfterAbortPublication();
    }

    // Cancellation may finish the execution before the abort event reaches the recorder.
    // The run itself never waits for the requesting thread or an output writer.
    private void TryCloseFlightAfterAbortPublication()
    {
        if (Volatile.Read(ref _pendingAbortPublications) != 0 || IsEmergencyStopped) return;
        if (Interlocked.Exchange(ref _flightCloseRequested, 0) != 0 && !IsEmergencyStopped)
            CloseFlightRecorder();
    }

    private void RecordFlightEvent(EngineEvent entry)
    {
        if (Options.FlightRecorder is not { } flight) return;
        try
        {
            flight.RecordEvent(entry);
            if (IsEmergencyStopped) return; // Emergency export is exclusively scheduled after the safe rounds.
            if (entry is OperatorAbortRequested) flight.Capture("Werkerabbruch", entry);
            else if (entry is DutRunCompleted { Status: { Rating: ResultRating.Error, OperatorAbort: false } })
                flight.Capture("Prüfling ERROR", entry);
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Flugschreiber: " + ex.Message); }
    }

    /// <summary>Reserve an asynchronous snapshot; emergency callers must wait until the safe rounds are over.</summary>
    public string? CaptureFlightRecorder(string reason, object details)
    {
        try { return Options.FlightRecorder?.Capture(reason, details); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Flugschreiber: " + ex.Message); return null; }
    }

    public void CloseFlightRecorder()
    {
        try { Options.FlightRecorder?.Close(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Flugschreiber: " + ex.Message); }
    }

    private async Task<RunStatus> ObserveFlightExecutionAsync(Task<RunStatus> execution)
    {
        try { return await execution.ConfigureAwait(false); }
        catch (Exception ex)
        {
            if (!IsEmergencyStopped) CaptureFlightRecorder("Unbehandelte Ausnahme", new { Type = ex.GetType().Name, ex.Message });
            throw;
        }
        finally
        {
            if (!IsEmergencyStopped) RequestFlightClose();
        }
    }
}

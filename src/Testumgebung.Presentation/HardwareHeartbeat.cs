using System.Diagnostics;
using Testumgebung.Instruments;
using Testumgebung.Persistence.Stations;

namespace Testumgebung.Presentation;

/// <summary>Exclusive scalar outputs; a stopped or blocked thread cannot generate further edges.</summary>
public sealed record HardwareHeartbeatIo(IReadOnlyList<Action<bool>> Outputs, Func<bool>? Feedback);

public sealed class HardwareHeartbeat(HardwareWatchdogOptions options, Func<HardwareHeartbeatIo> bind,
    Func<bool> healthy, Action<string> fault, Action<string> audit)
{
    private readonly ManualResetEvent _stop = new(false);
    private readonly TaskCompletionSource<bool> _startup = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _thread;
    private HardwareHeartbeatIo? _io;
    private int _ready, _failed, _auditReported, _stopped, _extraClearStarted;
    private long _lastProgress;
    private Thread[] _extraClear = [];
    private bool _level;
    public bool Ready => Volatile.Read(ref _ready) != 0 && Volatile.Read(ref _stopped) == 0 && !IsOverdue && healthy();
    public bool IsOverdue => Volatile.Read(ref _ready) != 0 &&
        Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastProgress)) > TimeSpan.FromMilliseconds(Math.Max(500, options.Halbperiode * 2 + 250));
    public bool StartupPending => !_startup.Task.IsCompleted;
    public bool Finished => (_thread is null || !_thread.IsAlive) && Volatile.Read(ref _extraClear).All(worker => !worker.IsAlive);
    public Task<bool> Start()
    {
        if (!options.Aktiv) { _startup.TrySetResult(true); return _startup.Task; }
        if (_thread is not null) throw new InvalidOperationException("Hardware-Watchdog wurde bereits gestartet.");
        _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "Hardware-Watchdog" };
        _thread.Start();
        return _startup.Task;
    }

    public void RequestStop()
    {
        Volatile.Write(ref _stopped, 1);
        _stop.Set();
        Volatile.Write(ref _ready, 0);
    }

    public void Stop()
    {
        RequestStop();
        if (_thread is { } worker && worker != Thread.CurrentThread && !worker.Join(TimeSpan.FromSeconds(1)))
        {
            if (Interlocked.Exchange(ref _extraClearStarted, 1) == 0)
                Volatile.Write(ref _extraClear, StartClearWorkers());
            throw new TimeoutException("Hardware-Watchdog: Herzschlag gestoppt, Nullpegel nicht bestätigt.");
        }
    }

    public void Fail(string message)
    {
        RequestStop();
        if (Interlocked.Exchange(ref _failed, 1) != 0) return;
        _startup.TrySetResult(false);
        if (options.Selbsttest && options.Rueckmeldung is not null) ReportSelfTest("Hardware-Watchdog Selbsttest nicht bestanden: " + message);
        try { fault(message); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Hardware-Watchdog Fehlermeldung: " + ex.Message); }
    }

    private void Run()
    {
        using var scope = HardwareExecution.EnterEmergency();
        try
        {
            Volatile.Write(ref _io, bind());
            WaitForHealth();
            if (options.Selbsttest && _io.Feedback is not null) SelfTest();
            else WaitReady();
            Interlocked.Exchange(ref _lastProgress, Stopwatch.GetTimestamp());
            Volatile.Write(ref _ready, 1);
            _startup.TrySetResult(true);
            while (!_stop.WaitOne(options.Halbperiode))
            {
                CheckHealth();
                if (_io.Feedback is not null && !FeedbackReady())
                    throw new InvalidOperationException("Sicherheitskette abgefallen (Rückmeldung)");
                Pulse();
                CheckHealth();
                Interlocked.Exchange(ref _lastProgress, Stopwatch.GetTimestamp());
            }
        }
        catch (OperationCanceledException) when (_stop.WaitOne(0)) { }
        catch (Exception ex) { Fail("Hardware-Watchdog: " + ex.Message); }
        finally
        {
            Volatile.Write(ref _ready, 0);
            _startup.TrySetResult(false);
            ClearOutputs();
        }
    }

    private void WaitForHealth()
    {
        var elapsed = Stopwatch.StartNew();
        while (!healthy())
        {
            if (_stop.WaitOne(20)) throw new OperationCanceledException();
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(10))
                throw new TimeoutException("Software-Watchdog meldet nicht bereit.");
        }
    }

    private void CheckHealth()
    {
        if (_stop.WaitOne(0)) throw new OperationCanceledException();
        if (!healthy()) throw new InvalidOperationException("Software-Watchdog meldet nicht gesund.");
        if (IsOverdue) throw new TimeoutException("Herzschlag-Zeitlimit überschritten.");
    }

    private void Pulse()
    {
        CheckHealth();
        _level = !_level;
        foreach (var output in _io!.Outputs)
        {
            CheckHealth();
            output(_level);
        }
    }

    private bool FeedbackReady() => _io!.Feedback?.Invoke() == options.BereitPegel;

    private void WaitReady()
    {
        var elapsed = Stopwatch.StartNew();
        do
        {
            Pulse();
            if (_io!.Feedback is null || FeedbackReady()) return;
            if (_stop.WaitOne(options.Halbperiode)) throw new OperationCanceledException();
        } while (elapsed.ElapsedMilliseconds < Math.Max(options.Abfallzeit, options.Halbperiode * 2));
        throw new TimeoutException("Sicherheitskette nicht bereit.");
    }

    private void SelfTest()
    {
        try
        {
            WaitReady();
            foreach (var output in _io!.Outputs) { CheckHealth(); output(false); }
            _level = false;
            var elapsed = Stopwatch.StartNew();
            while (FeedbackReady())
            {
                CheckHealth();
                if (elapsed.ElapsedMilliseconds >= options.Abfallzeit)
                    throw new TimeoutException("Selbsttest: Sicherheitskette ist nicht abgefallen.");
                if (_stop.WaitOne(Math.Min(20, options.Abfallzeit))) throw new OperationCanceledException();
            }
            WaitReady();
            ReportSelfTest("Hardware-Watchdog Selbsttest bestanden.");
        }
        catch (Exception ex)
        {
            ReportSelfTest("Hardware-Watchdog Selbsttest nicht bestanden: " + ex.Message);
            throw;
        }
    }

    private void ReportSelfTest(string message)
    {
        if (Interlocked.Exchange(ref _auditReported, 1) != 0) return;
        try { audit(message); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Hardware-Watchdog Audit: " + ex.Message); }
    }

    private void ClearOutputs()
    {
        foreach (var worker in StartClearWorkers()) worker.Join();
    }

    private Thread[] StartClearWorkers()
    {
        if (_io is null) return [];
        // Each output is attempted even if another driver blocks.
        var workers = _io.Outputs.Select(output => new Thread(() =>
        {
            using var scope = HardwareExecution.EnterEmergency();
            try { output(false); }
            catch (Exception ex) { Fail("Hardware-Watchdog Nullpegel: " + ex.Message); }
        }) { IsBackground = true, Name = "Hardware-Watchdog Nullpegel" }).ToArray();
        foreach (var worker in workers) worker.Start();
        return workers;
    }
}

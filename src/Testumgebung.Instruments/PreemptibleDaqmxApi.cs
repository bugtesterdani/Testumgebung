using System.Collections.Concurrent;
using System.Diagnostics;
using Testumgebung.Contracts;

namespace Testumgebung.Instruments;

/// <summary>Logical task handles never get reused: a late old call cannot address a new native task.</summary>
internal sealed class PreemptibleDaqmxApi(IDaqmxApi inner) : IDaqmxApi, IPreemptibleAdapter
{
    private sealed class NativeTask(nint handle)
    {
        internal readonly nint Handle = handle;
        internal int Retired, Cleaning, Released, NeedsRetry;
    }
    private readonly ConcurrentDictionary<nint, NativeTask> _tasks = new();
    private long _next;
    private int _epoch;
    public bool IsAvailable => inner.IsAvailable;
    public IReadOnlyList<string> DeviceNames() => inner.DeviceNames();
    public DaqDeviceInfo DeviceInfo(string device) => inner.DeviceInfo(device);
    private nint Native(nint task) => _tasks.TryGetValue(task, out var native) && Volatile.Read(ref native.Retired) == 0 ? native.Handle
        : throw new InstrumentException("DAQmx-Task durch Notabschaltung unterbrochen oder bereits freigegeben.");
    public nint CreateTask(string name)
    {
        var epoch = Volatile.Read(ref _epoch);
        var native = inner.CreateTask(name);
        var task = (nint)Interlocked.Increment(ref _next);
        _tasks[task] = new(native);
        if (epoch != Volatile.Read(ref _epoch))
        {
            ClearTask(task);
            throw new InstrumentException("DAQmx-Task während Notabschaltung angelegt und verworfen.");
        }
        return task;
    }
    public void ClearTask(nint task)
    {
        if (!_tasks.TryGetValue(task, out var native)) return;
        Interlocked.Exchange(ref native.Retired, 1);
        ReleaseTask(task, native, stop: false);
    }
    public void Preempt(string reason)
    {
        Interlocked.Increment(ref _epoch);
        var tasks = _tasks.ToArray();
        foreach (var task in tasks)
        {
            Interlocked.Exchange(ref task.Value.Retired, 1);
            Interlocked.Exchange(ref task.Value.NeedsRetry, 1);
        }
        ReleaseTasks(tasks);
    }
    internal void RetryRetired() => ReleaseTasks(_tasks.Where(task => Volatile.Read(ref task.Value.NeedsRetry) != 0).ToArray());
    private void ReleaseTask(nint task, NativeTask native, bool stop)
    {
        if (Interlocked.CompareExchange(ref native.Cleaning, 1, 0) != 0)
            throw new InstrumentException("DAQmx-Taskfreigabe läuft bereits; weiterer Aufräumversuch erforderlich.");
        try
        {
            if (Volatile.Read(ref native.Released) != 0) return;
            var errors = new List<Exception>();
            if (stop)
            {
                try { inner.StopTask(native.Handle); }
                catch (Exception ex) { errors.Add(ex); }
            }
            try
            {
                inner.ClearTask(native.Handle);
                Volatile.Write(ref native.Released, 1);
                _tasks.TryRemove(task, out _);
            }
            catch (Exception ex) { Volatile.Write(ref native.NeedsRetry, 1); errors.Add(ex); }
            if (errors.Count > 0) throw new InstrumentException("DAQmx-Taskfreigabe fehlgeschlagen: " + string.Join("; ", errors.Select(error => error.Message)), new AggregateException(errors));
        }
        finally { Volatile.Write(ref native.Cleaning, 0); }
    }
    private void ReleaseTasks(KeyValuePair<nint, NativeTask>[] tasks)
    {
        var errors = new ConcurrentQueue<Exception>();
        var workers = new List<Thread>();
        var watch = Stopwatch.StartNew();
        foreach (var task in tasks)
        {
            var worker = new Thread(() =>
            {
                try { ReleaseTask(task.Key, task.Value, stop: true); }
                catch (Exception ex) { errors.Enqueue(ex); Trace.TraceWarning($"DAQmx-Task {task.Key}: {ex.Message}"); }
            }) { IsBackground = true, Name = "DAQmx-Task unterbrechen" };
            try { worker.Start(); workers.Add(worker); }
            catch (Exception ex) { errors.Enqueue(ex); }
        }
        foreach (var worker in workers)
        {
            var remaining = TimeSpan.FromMilliseconds(800) - watch.Elapsed;
            if (!worker.Join(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero))
                errors.Enqueue(new TimeoutException("DAQmx-Taskfreigabe nach Preemption noch nicht bestätigt."));
        }
        if (!errors.IsEmpty) throw new InstrumentException("DAQmx-Aufräumen nicht bestätigt: " + string.Join("; ", errors.Select(error => error.Message)), new AggregateException(errors));
    }
    private T Invoke<T>(nint task, Func<nint, T> operation)
    {
        var result = operation(Native(task));
        _ = Native(task);
        return result;
    }
    private void Invoke(nint task, Action<nint> operation) => Invoke(task, native => { operation(native); return true; });
    public void StartTask(nint task) => Invoke(task, native => inner.StartTask(native));
    public void StopTask(nint task) => Invoke(task, native => inner.StopTask(native));
    public void CreateAIVoltageChan(nint task, string physical, AiTerminal terminal, double min, double max) => Invoke(task, native => inner.CreateAIVoltageChan(native, physical, terminal, min, max));
    public void CreateAOVoltageChan(nint task, string physical, double min, double max) => Invoke(task, native => inner.CreateAOVoltageChan(native, physical, min, max));
    public void CreateDOChan(nint task, string lines) => Invoke(task, native => inner.CreateDOChan(native, lines));
    public void CreateDIChan(nint task, string lines) => Invoke(task, native => inner.CreateDIChan(native, lines));
    public void CfgSampClkTiming(nint task, double rate, bool continuous, long samplesPerChannel) => Invoke(task, native => inner.CfgSampClkTiming(native, rate, continuous, samplesPerChannel));
    public void CfgDigEdgeStartTrig(nint task, string source, bool rising) => Invoke(task, native => inner.CfgDigEdgeStartTrig(native, source, rising));
    public void SetWriteRegenMode(nint task, bool allow) => Invoke(task, native => inner.SetWriteRegenMode(native, allow));
    public double ReadAnalogScalar(nint task, double timeout) => Invoke(task, native => inner.ReadAnalogScalar(native, timeout));
    public int ReadAnalogInterleaved(nint task, int samplesPerChannel, double timeout, double[] buffer) => Invoke(task, native => inner.ReadAnalogInterleaved(native, samplesPerChannel, timeout, buffer));
    public void WriteAnalogScalar(nint task, double value, double timeout) => Invoke(task, native => inner.WriteAnalogScalar(native, value, timeout));
    public int WriteAnalogByChannel(nint task, int samplesPerChannel, bool autoStart, double timeout, double[] data) => Invoke(task, native => inner.WriteAnalogByChannel(native, samplesPerChannel, autoStart, timeout, data));
    public void WriteDigitalLines(nint task, byte[] states, double timeout) => Invoke(task, native => inner.WriteDigitalLines(native, states, timeout));
    public byte[] ReadDigitalLines(nint task, int lines, double timeout) => Invoke(task, native => inner.ReadDigitalLines(native, lines, timeout));
}

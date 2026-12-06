using System.Collections.Concurrent;
using System.Diagnostics;
using Testumgebung.Contracts;

namespace Testumgebung.Instruments;

/// <summary>Logical task handles never get reused: a late old call cannot address a new native task.</summary>
internal sealed class PreemptibleDaqmxApi(IDaqmxApi inner) : IDaqmxApi, IPreemptibleAdapter
{
    private readonly ConcurrentDictionary<nint, nint> _tasks = new();
    private long _next;
    private int _epoch;
    public bool IsAvailable => inner.IsAvailable;
    public IReadOnlyList<string> DeviceNames() => inner.DeviceNames();
    public DaqDeviceInfo DeviceInfo(string device) => inner.DeviceInfo(device);
    private nint Native(nint task) => _tasks.TryGetValue(task, out var native) ? native
        : throw new InstrumentException("DAQmx-Task durch Notabschaltung unterbrochen oder bereits freigegeben.");
    public nint CreateTask(string name)
    {
        var epoch = Volatile.Read(ref _epoch);
        var native = inner.CreateTask(name);
        var task = (nint)Interlocked.Increment(ref _next);
        _tasks[task] = native;
        if (epoch != Volatile.Read(ref _epoch))
        {
            ClearTask(task);
            throw new InstrumentException("DAQmx-Task während Notabschaltung angelegt und verworfen.");
        }
        return task;
    }
    public void ClearTask(nint task) { if (_tasks.TryRemove(task, out var native)) inner.ClearTask(native); }
    public void Preempt(string reason)
    {
        Interlocked.Increment(ref _epoch);
        var workers = new List<Thread>();
        foreach (var task in _tasks.Keys)
        {
            if (!_tasks.TryRemove(task, out var native)) continue;
            var worker = new Thread(() =>
            {
                try { inner.StopTask(native); }
                catch (Exception ex) { Trace.TraceWarning($"DAQmx StopTask: {ex.Message}"); }
                finally
                {
                    try { inner.ClearTask(native); }
                    catch (Exception ex) { Trace.TraceWarning($"DAQmx ClearTask: {ex.Message}"); }
                }
            }) { IsBackground = true, Name = "DAQmx-Task unterbrechen" };
            worker.Start(); workers.Add(worker);
        }
        var watch = Stopwatch.StartNew();
        foreach (var worker in workers)
        {
            var remaining = TimeSpan.FromMilliseconds(800) - watch.Elapsed;
            if (!worker.Join(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero))
                throw new TimeoutException("DAQmx-Taskfreigabe nach Preemption noch nicht bestätigt.");
        }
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

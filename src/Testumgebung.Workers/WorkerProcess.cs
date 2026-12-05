/**
 * @file
 * @brief Transportiert JSON-Lines zwischen Host und isoliertem Prozess und verteilt Antworten nach Aufrufkennung.
 */

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Testumgebung.Workers;

/// <summary>
/// Ein isolierter Worker-Prozess mit JSON-Lines-Protokoll über stdin/stdout.
/// Nachrichten mit einer <c>id</c> werden an den registrierten Empfänger verteilt.
/// </summary>
public sealed partial class WorkerProcess : IDisposable, IProcessTerminationTarget
{
    private readonly Process _process;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, Action<JsonObject>> _handlers = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource<string> _hello = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly StringBuilder _stderr = new();
    private int _disposed;

    private WorkerProcess(Process process)
    {
        _process = process;
    }

    /// <summary>Wird ausgelöst, wenn der Prozess endet (regulär, Absturz oder Kill).</summary>
    public event Action<WorkerProcess>? Exited;

    public bool IsAlive => Volatile.Read(ref _disposed) == 0 && !ProcessTerminationBatch.Exited(_process);

    public int ProcessId => ReadTargetId();

    /// <summary>Beschreibung der Laufzeit aus der „hello“-Nachricht.</summary>
    public Task<string> RuntimeInfo => _hello.Task;

    public string StandardError
    {
        get { lock (_stderr) return _stderr.ToString(); }
    }

    public static WorkerProcess Start(string fileName, IEnumerable<string> arguments, IDictionary<string, string>? environment = null,
        string? processHost = null, Action<WorkerProcess>? onStarted = null)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONUNBUFFERED"] = "1";
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        if (environment is not null)
            foreach (var (key, value) in environment) info.Environment[key] = value;

        var plan = new WorkerLaunchPlan(info, processHost);
        var process = new Process { StartInfo = plan.Start, EnableRaisingEvents = true };
        var worker = new WorkerProcess(process);
        worker._directory = plan.Directory; worker._signalHost = plan.SignalHost; worker._name = Path.GetFileName(fileName);
        process.Exited += (_, _) => worker.OnExited();
        try
        {
            if (!process.Start()) throw new InvalidOperationException($"Worker '{fileName}' konnte nicht gestartet werden.");
            worker._hostId = process.Id;
            if (plan.Directory is not null) worker._job = ProcessJob.Attach(process);
            onStarted?.Invoke(worker); // Publish before the proxy is allowed to start executable user code.
            plan.SendStartup(process, () => worker.EmergencyStopping);
        }
        catch { worker.EmergencyStop(); worker.Dispose(); throw; }
        process.StandardInput.AutoFlush = true;
        _ = Task.Run(worker.ReadLoopAsync);
        process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is null) return;
            lock (worker._stderr)
            {
                if (worker._stderr.Length < 20_000) worker._stderr.AppendLine(eventArgs.Data);
            }
        };
        process.BeginErrorReadLine();
        return worker;
    }

    public void Register(string id, Action<JsonObject> handler) => _handlers[id] = handler;

    public void Unregister(string id) => _handlers.TryRemove(id, out _);

    public void Send(JsonObject message)
    {
        var text = message.ToJsonString();
        // Mehrere Rückrufe können gleichzeitig senden. Die Sperre umfasst eine ganze JSON-Zeile,
        // damit der Empfänger niemals ineinander verschachtelte Nachrichten lesen muss.
        lock (_writeLock)
        {
            if (!IsAlive) throw new InvalidOperationException("Worker-Prozess läuft nicht.");
            _process.StandardInput.WriteLine(text);
        }
    }

    /// <summary>Prozessabbruch (Timeout-Strategie für nicht kooperativen Fremdcode).</summary>
    public void Kill()
    {
        EmergencyStop();
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            // stdout ist der Protokollkanal, stderr der Diagnosekanal. Beide werden unabhängig
            // gelesen, damit ein voller Diagnosepuffer den Worker nicht am Antworten hindert.
            while (await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JsonObject msg;
                try
                {
                    msg = JsonNode.Parse(line)!.AsObject();
                }
                catch (System.Text.Json.JsonException)
                {
                    continue; // Fremdausgabe (z. B. print im Nutzercode vor dem Protokoll) ignorieren
                }
                if ((string?)msg["t"] == "hello")
                {
                    _hello.TrySetResult((string?)msg["runtime"] ?? "");
                    continue;
                }
                if ((string?)msg["id"] is { } id && _handlers.TryGetValue(id, out var handler)) handler(msg);
            }
        }
        catch (Exception) when (!IsAlive)
        {
        }
    }

    private void OnExited()
    {
        // Keep the Process handle readable until startup can report a failed target launch.
        // Closing the job still reaps descendants of a worker that exited normally.
        if (!EmergencyStopping) _job?.Dispose();
        _hello.TrySetException(new InvalidOperationException("Worker beendet: " + StandardError.Trim()));
        Exited?.Invoke(this);
    }

    public void Dispose()
    {
        if (EmergencyStopping && Volatile.Read(ref _terminationFinished) == 0) { Volatile.Write(ref _disposeRequested, 1); return; }
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        try
        {
            if (!_process.HasExited && !EmergencyStopping)
            {
                lock (_writeLock) _process.StandardInput.WriteLine("{\"t\":\"exit\"}");
                if (!_process.WaitForExit(1000)) _process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
        }
        _job?.Dispose();
        _process.Dispose();
        if (_directory is not null)
        {
            try { Directory.Delete(_directory, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceWarning(ex.Message); }
        }
    }

    /// <summary>Bypass a writer held by an unresponsive worker; no cooperative protocol or writer lock.</summary>
    public void EmergencyStop()
    {
        try { if (_job is not null) _job.Terminate(); else if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }
}

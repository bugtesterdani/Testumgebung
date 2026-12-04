using System.Diagnostics;
using System.Text.Json;

namespace Testumgebung.Workers;

internal sealed class WorkerLaunchPlan
{
    public ProcessStartInfo Start { get; }
    public string? Directory { get; }
    public string SignalHost { get; }
    private readonly ProcessStartInfo _target;
    public WorkerLaunchPlan(ProcessStartInfo target, string? host)
    {
        _target = target;
        var bundledHost = Path.Combine(AppContext.BaseDirectory, "workers", "csharp", "Testumgebung.Workers.CSharp.exe");
        SignalHost = host is not null && File.Exists(host) ? host : bundledHost;
        if (!OperatingSystem.IsWindows()) { Start = target; return; }
        if (!File.Exists(SignalHost)) throw new FileNotFoundException("Prozesshost für Windows-Worker fehlt.", SignalHost);
        Directory = Path.Combine(Path.GetTempPath(), "Testumgebung", "worker-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(Directory);
        Start = new(SignalHost)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false),
            StandardOutputEncoding = new System.Text.UTF8Encoding(false), StandardErrorEncoding = new System.Text.UTF8Encoding(false)
        };
        Start.ArgumentList.Add("--process-proxy");
    }
    public void SendStartup(Process process, Func<bool> stopping)
    {
        if (Directory is null) return;
        var executable = ResolveExecutable(_target.FileName);
        var command = new
        {
            Executable = executable, Arguments = _target.ArgumentList.ToArray(),
            WorkingDirectory = string.IsNullOrEmpty(_target.WorkingDirectory) ? Environment.CurrentDirectory : _target.WorkingDirectory,
            Environment = _target.Environment.Where(item => item.Value is not null).ToDictionary(item => item.Key, item => item.Value!),
            ShowWindow = false, CaptureOutput = true, ErrorFile = Path.Combine(Directory, "error.txt"), Encoding = "utf-8"
        };
        var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(command) + "\n");
        process.StandardInput.BaseStream.Write(bytes); process.StandardInput.BaseStream.Flush();
        var elapsed = Stopwatch.StartNew();
        while (!File.Exists(Path.Combine(Directory, "target.pid")))
        {
            if (stopping()) throw new Testumgebung.Contracts.EmergencyStopException("Notabschaltung während des Worker-Starts.");
            if (process.HasExited) throw new System.ComponentModel.Win32Exception(File.ReadAllText(Path.Combine(Directory, "error.txt")));
            if (elapsed.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Worker-Prozessgruppenstart nicht bestätigt.");
            Thread.Sleep(5);
        }
    }

    private static string ResolveExecutable(string executable)
    {
        if (Path.IsPathFullyQualified(executable)) return executable;
        if (File.Exists(executable)) return Path.GetFullPath(executable);
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var candidate = Path.Combine(directory.Trim('"'), Path.HasExtension(executable) ? executable : executable + ".exe");
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        return executable; // CreateProcess returns the actual startup error.
    }
}

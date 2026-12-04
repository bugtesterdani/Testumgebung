using Testumgebung.Instruments;

namespace Testumgebung.Presentation;

internal sealed class EmergencyWorker
{
    private readonly Thread _thread;
    private readonly string _name;
    private string? _error;
    private int _expired;
    public EmergencyWorker(string name, Action action, Action<Exception> log)
    {
        _name = name;
        _thread = new Thread(() =>
        {
            using var scope = HardwareExecution.EnterEmergency();
            try { action(); } catch (Exception ex) { _error = ex.Message; }
            if (Volatile.Read(ref _expired) != 0) log(new InvalidOperationException($"{name}: nach Zeitlimit beendet; {_error ?? "Abschluss nachträglich bestätigt"}."));
        }) { IsBackground = true, Name = name };
        _thread.Start();
    }
    public string? Join(TimeSpan budget)
    {
        if (_thread.Join(budget)) return _error is null ? null : $"{_name}: {_error}";
        Volatile.Write(ref _expired, 1);
        return $"{_name}: Zeitlimit, Abschluss nicht bestätigt.";
    }
}

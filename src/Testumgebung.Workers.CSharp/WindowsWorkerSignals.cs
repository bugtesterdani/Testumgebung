using System.Runtime.InteropServices;

namespace Testumgebung.Workers;

internal static class WindowsWorkerSignals
{
    private delegate bool Handler(uint signal);
    private static Handler? _handler;
    public static void Register(Action interrupt)
    {
        if (!OperatingSystem.IsWindows()) return;
        _handler = signal =>
        {
            if (signal is not (0 or 1)) return false;
            try { interrupt(); } catch (Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            return true;
        };
        SetConsoleCtrlHandler(IntPtr.Zero, false);
        SetConsoleCtrlHandler(_handler, true);
    }
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(Handler handler, bool add);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
}

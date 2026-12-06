using System;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Interop;

namespace Testumgebung.Desktop.UiTests;

/// <summary>
/// STA-/Dispatcher-Rahmen für WPF-Tests ohne Zusatzpaket: führt Testkörper nacheinander auf einem langlebigen
/// UI-Thread aus und pumpt die Dispatcher-Warteschlange auf Wunsch ab (FocusBehavior
/// setzt den Fokus über <c>BeginInvoke(DispatcherPriority.Input)</c>, muss also abgepumpt werden).
/// </summary>
internal static class Sta
{
    private static readonly object TraceGate = new();
    private static readonly object ExecutionGate = new();
    private static readonly Lazy<Dispatcher> Shared = new(CreateDispatcher);
    private static Dispatcher CreateDispatcher()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            ready.SetResult(dispatcher);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "WPF UI tests" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }
    public static void Run(Action<Dispatcher> body)
    {
        // Bitmap-Prüfungen auch auf CI-Runnern ohne angeschlossenen Bildschirm
        // rendern. Diese Schalter gelten nur für den kurzlebigen Testprozess.
        AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);
        AppContext.SetSwitch("Switch.System.Windows.Media.ShouldNotRenderInNonInteractiveWindowStation", false);
        // Keep the STA alive for the process lifetime: .NET 10/WPF can issue a late TSF COM
        // callback during native thread teardown (dotnet/wpf#11785). This also matches the app.
        var dispatcher = Shared.Value;
        if (dispatcher.CheckAccess()) { body(dispatcher); return; }
        lock (ExecutionGate)
        {
            ExceptionDispatchInfo? error = null;
            dispatcher.Invoke(() =>
            {
                TraceLifecycle(body, "start");
                try { body(dispatcher); }
                catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
                finally
                {
                    TraceLifecycle(body, "before-native-cleanup");
                    try
                    {
                        // Closed popups may still own HWNDs while their closing animation is pending.
                        foreach (var source in PresentationSource.CurrentSources.OfType<HwndSource>()
                            .Where(source => source.Dispatcher.CheckAccess()).ToArray()) source.Dispose();
                    }
                    catch (Exception ex) { error ??= ExceptionDispatchInfo.Capture(ex); }
                    finally { TraceLifecycle(body, "scope-cleaned"); }
                }
            });
            error?.Throw();
        }
    }

    private static void TraceLifecycle(Action<Dispatcher> body, string phase)
    {
        var workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE");
        if (string.IsNullOrEmpty(workspace)) return;
        try
        {
            var threads = new List<string>();
            using var process = Process.GetCurrentProcess();
            foreach (ProcessThread thread in process.Threads)
            {
                var handle = OpenThread(0x0800, false, (uint)thread.Id);
                if (handle == 0) continue;
                nint description = 0;
                try
                {
                    if (GetThreadDescription(handle, out description) >= 0 && description != 0)
                    {
                        var name = Marshal.PtrToStringUni(description);
                        if (!string.IsNullOrEmpty(name)) threads.Add($"{thread.Id}:{name}");
                    }
                }
                finally { if (description != 0) LocalFree(description); CloseHandle(handle); }
            }
            lock (TraceGate)
            {
                var directory = Path.Combine(workspace, "artifacts", "coverage", "ci");
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "sta-lifecycle.log"),
                    $"{DateTimeOffset.UtcNow:O} tid={GetCurrentThreadId()} {phase} {body.Method.DeclaringType?.FullName}.{body.Method.Name} [{string.Join(";", threads)}]{Environment.NewLine}");
            }
        }
        catch (Exception) { /* Test diagnostics must not hide the original test failure. */ }
    }
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern nint OpenThread(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint id);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern int GetThreadDescription(nint thread, out nint description);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(nint handle);

    /// <summary>Alle anstehenden Dispatcher-Arbeiten bis einschließlich Priorität <c>Input</c> abarbeiten.</summary>
    public static void Flush(Dispatcher dispatcher)
    {
        // Ein Rahmen, der sich selbst bei Background-Priorität beendet: alles Höhere (u. a. Input) läuft vorher.
        for (var i = 0; i < 2; i++)
        {
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }

    /// <summary>
    /// Ein unsichtbares (abseits des Bildschirms liegendes) Fenster mit dem übergebenen Inhalt zeigen – ohne den
    /// Vordergrund zu stehlen. Der Rückgabewert ist das Fenster; Aufrufer schließen es am Ende.
    /// </summary>
    public static Window ShowHost(UIElement content)
    {
        var window = new Window
        {
            Content = content,
            Width = 200,
            Height = 120,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000,
            WindowStyle = WindowStyle.None,
        };
        window.Show();
        return window;
    }
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Testumgebung.Presentation;

namespace Testumgebung.Desktop;

/// <summary>Dedicated native message thread. No UI, logging, waits or shutdown work runs in the hook callback.</summary>
public sealed class EscapeKeyHook : IEscapeKeySource, IDisposable
{
    private readonly EscapeKeySignal _signal;
    private readonly Func<bool> _foreground;
    private readonly ManualResetEventSlim _ready = new();
    private static readonly uint ProcessId = (uint)Environment.ProcessId;
    private readonly HookProcedure _callback;
    private Thread? _thread;
    private uint _threadId;
    private int _stopping;
    private int _finalized;
    private Dispatcher? _ownerDispatcher;
    private Exception? _error;
    private nint _hook;
    public EscapeKeyHook() : this(IsForeground, TimeProvider.System) { }
    internal EscapeKeyHook(Func<bool> foreground, TimeProvider clock)
    {
        _foreground = foreground;
        _signal = new(clock);
        _callback = Callback;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }
    public bool IsRunning => Volatile.Read(ref _hook) != 0;
    public static bool IsApplicationForeground => IsForeground();
    public EscapeKeySnapshot Read() => _signal.Read(_foreground());
    public IReadOnlyList<EscapeKeySnapshot> ReadCompleted() => _signal.ReadCompleted(_foreground());
    private static bool IsForeground()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var process);
        return process == ProcessId;
    }
    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _stopping) != 0, this);
        if (_thread is not null) throw new InvalidOperationException("ESC-Hook wurde bereits gestartet.");
        _ownerDispatcher = Dispatcher.FromThread(Thread.CurrentThread);
        if (_ownerDispatcher is not null) _ownerDispatcher.ShutdownStarted += OnOwnerShutdown;
        _thread = new Thread(MessageLoop) { IsBackground = true, Name = "ESC-Tastatur-Hook" };
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(3))) { Dispose(); throw new TimeoutException("ESC-Hook konnte nicht gestartet werden."); }
        if (_error is not null) throw new InvalidOperationException("ESC-Hook konnte nicht installiert werden.", _error);
    }
    private void MessageLoop()
    {
        try
        {
            Volatile.Write(ref _threadId, GetCurrentThreadId());
            PeekMessage(out _, 0, 0, 0, 0); // create queue before publishing readiness
            if (Volatile.Read(ref _stopping) != 0) return;
            var hook = SetWindowsHookEx(13, _callback, GetModuleHandle(null), 0);
            if (hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            Volatile.Write(ref _hook, hook);
            _ready.Set();
            while (Volatile.Read(ref _stopping) == 0)
            {
                var result = GetMessage(out var message, 0, 0, 0);
                if (result == 0) break;
                if (result < 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        catch (Exception ex) { _error = ex; }
        finally
        {
            var hook = Interlocked.Exchange(ref _hook, 0);
            if (hook != 0) UnhookWindowsHookEx(hook);
            // Deliver any already-sent native callbacks while this CLR thread is still attached.
            // No new hook callbacks can be scheduled after UnhookWindowsHookEx.
            for (var count = 0; count < 64 && PeekMessage(out var pending, 0, 0, 0, 1); count++)
            {
                if (pending.Message == 0x12) continue;
                TranslateMessage(ref pending);
                DispatchMessage(ref pending);
            }
            _ready.Set();
        }
    }
    private nint Callback(int code, nuint message, nint data)
    {
        try
        {
            if (code >= 0) RecordKey(Marshal.ReadInt32(data), message);
        }
        catch (Exception) { /* Never unwind a managed exception into the Windows hook chain. */ }
        return CallNextHookEx(0, code, message, data);
    }
    internal void RecordKey(int virtualKey, nuint message)
    {
        if (virtualKey != 0x1B) return;
        if (message is 0x100 or 0x104) _signal.KeyDown(_foreground());
        else if (message is 0x101 or 0x105) _signal.KeyUp(_foreground());
    }
    public void Dispose()
    {
        if (Volatile.Read(ref _finalized) != 0) return;
        var firstStop = Interlocked.Exchange(ref _stopping, 1) == 0;
        var thread = _thread;
        var id = Volatile.Read(ref _threadId);
        if (firstStop && id != 0) PostThreadMessage(id, 0x12, 0, 0);
        if (thread is not null && (thread == Thread.CurrentThread || !thread.Join(TimeSpan.FromSeconds(1)))) return;
        if (Interlocked.Exchange(ref _finalized, 1) != 0) return;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        if (_ownerDispatcher is not null) _ownerDispatcher.ShutdownStarted -= OnOwnerShutdown;
        _ready.Dispose();
    }
    private void OnProcessExit(object? sender, EventArgs args) => Dispose();
    private void OnOwnerShutdown(object? sender, EventArgs args) => Dispose();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint HookProcedure(int code, nuint message, nint data);
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public nint Window;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int kind, HookProcedure callback, nint module, uint thread);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nuint message, nint data);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int GetMessage(out NativeMessage message, nint window, uint minimum, uint maximum);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PeekMessage(out NativeMessage message, nint window, uint minimum, uint maximum, uint remove);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref NativeMessage message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DispatchMessage(ref NativeMessage message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostThreadMessage(uint thread, uint message, nuint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ProcessProbe;

internal static class InterruptProbe
{
    private delegate bool Handler(uint signal);
    private static Handler? _handler;
    public static int Run(string[] args)
    {
        var mode = args[0]; var ready = args[1]; var cleanup = args[2];
        using var done = new ManualResetEventSlim();
        SetConsoleCtrlHandler(IntPtr.Zero, false);
        var handled = 0;
        _handler = signal =>
        {
            if (mode == "break" && signal == 1 && Interlocked.Exchange(ref handled, 1) == 0)
            { File.WriteAllText(cleanup, "Ctrl+Break"); done.Set(); }
            return true;
        };
        SetConsoleCtrlHandler(_handler, true);
        if (mode == "window") return RunWindow(ready, cleanup);
        if (mode == "tree")
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "interrupt", "ignore", ready + ".child", cleanup + ".child" }) start.ArgumentList.Add(argument);
            using var child = Process.Start(start)!;
        }
        File.WriteAllText(ready, Environment.ProcessId.ToString());
        done.Wait();
        return 0;
    }

    private delegate IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    private static WindowProcedure? _procedure;
    private static int RunWindow(string ready, string cleanup)
    {
        _procedure = (window, message, wparam, lparam) =>
        {
            if (message != 0x0010) return DefWindowProc(window, message, wparam, lparam);
            File.WriteAllText(cleanup, "WM_CLOSE"); DestroyWindow(window); PostQuitMessage(0); return IntPtr.Zero;
        };
        var name = "ProcessProbe-" + Guid.NewGuid().ToString("N");
        var type = new WindowClass { Procedure = Marshal.GetFunctionPointerForDelegate(_procedure), Name = name, Instance = GetModuleHandle(null) };
        if (RegisterClass(ref type) == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var window = CreateWindowEx(0, name, "Testfenster", 0x00CF0000, 0, 0, 100, 100, IntPtr.Zero, IntPtr.Zero, type.Instance, IntPtr.Zero);
        if (window == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        // A hidden top-level window exercises WM_CLOSE without opening a test UI on the user's desktop.
        File.WriteAllText(ready, Environment.ProcessId.ToString());
        while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref message); DispatchMessage(ref message); }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public IntPtr Procedure;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background, Menu;
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public IntPtr Window; public uint Id; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private; }
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(Handler handler, bool add);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClass(ref WindowClass type);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint extended, string type, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameters);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int exitCode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetMessage(out Message message, IntPtr window, uint minimum, uint maximum);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DispatchMessage(ref Message message);
}

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Testumgebung.Workers.CSharp;

/// <summary>Starts the target in its own console process group, inheriting only its three streams.</summary>
internal static class WindowsProcessGroup
{
    private static readonly ControlHandler IgnoreControl = _ => true;

    public static void PrepareConsole(int codePage, bool visible)
    {
        // A console-subsystem proxy started with CREATE_NO_WINDOW already owns an
        // isolated, windowless console. AllocConsole would replace it with a new
        // visible console, which Windows Terminal can show in a different window.
        if (visible || GetConsoleCP() == 0)
        {
            var streams = new[] { GetStdHandle(-10), GetStdHandle(-11), GetStdHandle(-12) };
            var redirected = streams.Select(handle => GetFileType(handle) is 1 or 3).ToArray();
            FreeConsole();
            if (!AllocConsole()) throw new Win32Exception(Marshal.GetLastWin32Error(), "Konsole anlegen: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            for (var i = 0; i < streams.Length; i++)
                if (redirected[i]) SetStdHandle(-10 - i, streams[i]);
            ShowWindow(GetConsoleWindow(), visible ? 5 : 0);
        }
        SetConsoleCP((uint)codePage); SetConsoleOutputCP((uint)codePage);
        // Ctrl+C is broadcast to this isolated console; the proxy must outlive its target.
        SetConsoleCtrlHandler(IgnoreControl, true);
    }

    public static void EnableControlC() => SetConsoleCtrlHandler(IntPtr.Zero, false);

    public static Process Start(ProcessStartInfo start, string pidFile)
    {
        start.Environment.TryGetValue("PATH", out var searchPath);
        var executable = Testumgebung.Workers.ProcessExecutablePath.Resolve(start.FileName, searchPath);
        using var input = Inherit(GetStdHandle(-10));
        using var output = Inherit(GetStdHandle(-11));
        using var error = Inherit(GetStdHandle(-12));
        var handles = new[] { input.DangerousGetHandle(), output.DangerousGetHandle(), error.DangerousGetHandle() };
        using var attributes = new HandleAttributes(handles);
        var info = new StartupInfoEx { Attributes = attributes.List };
        info.Startup.Size = Marshal.SizeOf<StartupInfoEx>();
        info.Startup.Flags = 0x100; // STARTF_USESTDHANDLES
        info.Startup.Input = handles[0]; info.Startup.Output = handles[1]; info.Startup.Error = handles[2];
        var command = new StringBuilder(string.Join(" ", new[] { executable }.Concat(start.ArgumentList).Select(Quote)));
        var environment = string.Join('\0', start.Environment.Where(item => item.Value is not null)
            .OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase).Select(item => item.Key + "=" + item.Value)) + "\0\0";
        var block = Marshal.StringToHGlobalUni(environment);
        try
        {
            // Suspended until the parent can identify the process; job membership is inherited from the proxy.
            if (!CreateProcess(executable, command, IntPtr.Zero, IntPtr.Zero, true,
                0x200 | 0x400 | 0x80000 | 4, block, start.WorkingDirectory, ref info, out var created))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Prozessgruppe starten: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            using var processHandle = new SafeFileHandle(created.Process, true);
            using var threadHandle = new SafeFileHandle(created.Thread, true);
            var process = Process.GetProcessById(created.Id);
            try
            {
                _ = process.Handle;
                File.WriteAllText(pidFile, created.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (ResumeThread(threadHandle) == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
                return process;
            }
            catch { process.Kill(true); process.Dispose(); throw; }
        }
        finally { Marshal.FreeHGlobal(block); }
    }

    private static SafeFileHandle Inherit(IntPtr handle)
    {
        if (!DuplicateHandle(GetCurrentProcess(), handle, GetCurrentProcess(), out var copy, 0, true, 2))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Prozessstreams übernehmen: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        return copy;
    }

    internal static string Quote(string value)
    {
        var result = new StringBuilder("\"");
        var slashes = 0;
        foreach (var character in value)
        {
            if (character == '\\') { slashes++; continue; }
            result.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
            result.Append(character); slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    private sealed class HandleAttributes : IDisposable
    {
        public IntPtr List { get; }
        private readonly IntPtr _handles;
        private bool _initialized;
        public HandleAttributes(IntPtr[] handles)
        {
            nuint size = 0;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            List = Marshal.AllocHGlobal((nint)size);
            _handles = Marshal.AllocHGlobal(handles.Length * IntPtr.Size);
            try
            {
                Marshal.Copy(handles, 0, _handles, handles.Length);
                _initialized = InitializeProcThreadAttributeList(List, 1, 0, ref size);
                if (!_initialized || !UpdateProcThreadAttribute(List, 0, (nuint)0x20002, _handles, (nuint)(handles.Length * IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            catch { Dispose(); throw; }
        }
        public void Dispose() { if (_initialized) DeleteProcThreadAttributeList(List); Marshal.FreeHGlobal(List); Marshal.FreeHGlobal(_handles); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        public ushort Show, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx { public StartupInfo Startup; public IntPtr Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { public IntPtr Process, Thread; public int Id, ThreadId; }
    private delegate bool ControlHandler(uint signal);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AllocConsole();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FreeConsole();
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int standard);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool SetStdHandle(int standard, IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("kernel32.dll")] private static extern uint GetConsoleCP();
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCP(uint codePage);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleOutputCP(uint codePage);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(ControlHandler handler, bool add);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DuplicateHandle(IntPtr source, IntPtr handle, IntPtr target, out SafeFileHandle copy, uint access, bool inherit, uint options);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment, string directory, ref StartupInfoEx startup, out ProcessInformation process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, uint flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, nuint attribute, IntPtr value, nuint size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
}

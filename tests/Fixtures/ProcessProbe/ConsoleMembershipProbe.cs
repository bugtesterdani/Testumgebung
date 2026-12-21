using System.Runtime.InteropServices;

namespace ProcessProbe;

internal static class ConsoleMembershipProbe
{
    public static async Task<int> RunAsync(uint proxy)
    {
        if (!OperatingSystem.IsWindows()) return 2;
        using var input = new StreamReader(Console.OpenStandardInput());
        using var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        FreeConsole();
        if (!AttachConsole(proxy))
        {
            await output.WriteLineAsync($"AttachConsole failed: {Marshal.GetLastWin32Error()}");
            return 3;
        }
        try
        {
            await output.WriteLineAsync("attached");
            if (await input.ReadLineAsync() is null) return 4;
            var members = new uint[16];
            var count = GetConsoleProcessList(members, (uint)members.Length);
            if (count == 0 || count > members.Length) return 5;
            await output.WriteLineAsync(string.Join(',', members.Take((int)count)));
            return 0;
        }
        finally { FreeConsole(); }
    }

    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll")] private static extern uint GetConsoleProcessList([Out] uint[] processes, uint length);
}

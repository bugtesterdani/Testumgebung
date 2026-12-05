using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Testumgebung.Workers;

namespace Testumgebung.Workers.CSharp;

/// <summary>Console changes stay inside this short-lived helper, never in the WPF/CLI process.</summary>
internal static class ConsoleSignalHost
{
    public static int Run(string input, string output)
    {
        var requests = JsonSerializer.Deserialize<ConsoleSignalRequest[]>(File.ReadAllText(input)) ?? [];
        var replies = new List<ConsoleSignalReply>();
        var consoles = new Dictionary<int, bool>();
        var breaks = new Dictionary<int, bool>();
        foreach (var request in requests)
        {
            try
            {
                using var process = Process.GetProcessById(request.ProcessId);
                if (process.StartTime.ToUniversalTime().Ticks != request.StartedUtcTicks || process.HasExited) continue;
                CloseWindows(request.ProcessId, replies);
                SendConsole(request, consoles, breaks, replies);
            }
            catch (Exception ex) { replies.Add(new(request.ProcessId, "Konsole", false, ex.Message)); }
        }
        CompleteSharedSignals(requests, breaks, consoles, replies);
        File.WriteAllText(output, JsonSerializer.Serialize(replies));
        return 0;
    }

    private static void CompleteSharedSignals(ConsoleSignalRequest[] requests, Dictionary<int, bool> groups,
        Dictionary<int, bool> consoles, List<ConsoleSignalReply> replies)
    {
        // A group/console signal can terminate a later request before its PID lookup.
        // Keep the confirmed delivery even when that subsequent lookup no longer succeeds.
        AddConfirmedSignals(requests, groups, "Ctrl+Break", "An die Prozessgruppe bereits gesendet.", replies);
        AddConfirmedSignals(requests, consoles, "Ctrl+C", "An die gemeinsame Konsole bereits gesendet.", replies);
    }

    private static void AddConfirmedSignals(ConsoleSignalRequest[] requests, Dictionary<int, bool> confirmed,
        string signal, string detail, List<ConsoleSignalReply> replies)
    {
        foreach (var request in requests)
        {
            if (!confirmed.TryGetValue(request.ProcessId, out var sent) || !sent) continue;
            if (replies.Any(reply => reply.ProcessId == request.ProcessId && reply.Signal == signal && reply.Sent)) continue;
            replies.Add(new(request.ProcessId, signal, true, detail));
        }
    }

    private static void SendConsole(ConsoleSignalRequest request, Dictionary<int, bool> consoles, Dictionary<int, bool> breaks, List<ConsoleSignalReply> replies)
    {
        FreeConsole();
        if (!AttachConsole((uint)request.ProcessId))
        { replies.Add(new(request.ProcessId, "AttachConsole", false, new Win32Exception(Marshal.GetLastWin32Error()).Message)); return; }
        try
        {
            SetConsoleCtrlHandler(IntPtr.Zero, true);
            var group = SendBreak(request.GroupId, breaks);
            replies.Add(new(request.ProcessId, "Ctrl+Break", group, Error(group)));
            if (request.ProcessId != request.GroupId)
            {
                var ownGroup = SendBreak(request.ProcessId, breaks);
                replies.Add(new(request.ProcessId, "Ctrl+Break (eigene Gruppe)", ownGroup, Error(ownGroup)));
            }
            if (!consoles.TryGetValue(request.ProcessId, out var controlC))
            {
                var members = new uint[4096];
                var count = Math.Min(GetConsoleProcessList(members, (uint)members.Length), (uint)members.Length);
                controlC = GenerateConsoleCtrlEvent(0, 0);
                for (var i = 0; i < count; i++) consoles[(int)members[i]] = controlC;
            }
            replies.Add(new(request.ProcessId, "Ctrl+C", controlC, controlC ? "An die isolierte Konsole gesendet; Verarbeitung abhängig vom Zielprogramm." : Error(false)));
        }
        finally { FreeConsole(); }
    }

    private static bool SendBreak(int group, Dictionary<int, bool> sent)
    {
        if (sent.TryGetValue(group, out var result)) return result;
        result = GenerateConsoleCtrlEvent(1, (uint)group);
        sent[group] = result;
        return result;
    }

    private static string? Error(bool success) => success ? null : new Win32Exception(Marshal.GetLastWin32Error()).Message;

    private static void CloseWindows(int pid, List<ConsoleSignalReply> replies)
    {
        var found = 0;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner != pid) return true;
            found++;
            var sent = PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE, never wait on a hung window.
            replies.Add(new(pid, "WM_CLOSE", sent, Error(sent)));
            return true;
        }, IntPtr.Zero);
        if (found == 0) replies.Add(new(pid, "WM_CLOSE", false, "Kein Top-Level-Fenster vorhanden."));
    }

    private delegate bool WindowVisitor(IntPtr window, IntPtr state);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GenerateConsoleCtrlEvent(uint signal, uint group);
    [DllImport("kernel32.dll")] private static extern uint GetConsoleProcessList([Out] uint[] processes, uint length);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visitor, IntPtr state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
}

/**
 * @file
 * @brief Bindet einen gesperrten Starter vor dem Zielstart an eine Windows-Prozessgruppe.
 */

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Testumgebung.Workers;

/// <summary>Owns a Windows job before the gated proxy is allowed to start the target.</summary>
internal sealed class ProcessJob : IDisposable
{
    private readonly SafeFileHandle _handle;
    private ProcessJob(SafeFileHandle handle) => _handle = handle;
    public static ProcessJob Attach(Process process, bool killOnClose = true)
    {
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var limits = new ExtendedLimits();
            limits.Basic.LimitFlags = killOnClose ? 0x2000u : 0; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()) ||
                !AssignProcessToJobObject(handle, process.Handle))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return new ProcessJob(handle);
        }
        catch { handle.Dispose(); throw; }
    }
    public void Dispose() => _handle.Dispose();
    public void Terminate()
    {
        if (!_handle.IsClosed && !TerminateJobObject(_handle, 1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        Dispose();
    }
    public IReadOnlyList<int> ActiveProcessIds
    {
        get
        {
            if (_handle.IsClosed) return [];
            for (var capacity = 16; capacity <= 1048576; capacity *= 2)
            {
                var size = 8 + capacity * IntPtr.Size;
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (QueryInformationJobObject(_handle, 3, buffer, (uint)size, out _))
                    {
                        var count = Marshal.ReadInt32(buffer, 4);
                        return Enumerable.Range(0, count).Select(i => checked((int)Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size))).ToArray();
                    }
                    if (Marshal.GetLastWin32Error() != 234) throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            throw new InvalidOperationException("Zu viele Prozesse im Job-Objekt.");
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits limits, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, IntPtr data, uint length, out uint returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
}

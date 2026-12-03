using System.Diagnostics;

namespace Testumgebung.Engine.Tests;

public sealed class EmergencyPoolIndependenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Production_emergency_path_runs_actual_drivers_with_the_only_pool_worker_blocked(bool pcWide)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "fixtures", "emergency", "EmergencyProbe.exe");
        var start = new ProcessStartInfo(executable)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (pcWide) start.ArgumentList.Add("pc");
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(process.ExitCode == 0, await output + await errors);
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}

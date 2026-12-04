using System.Diagnostics;
using Testumgebung.Domain.Processes;
using Testumgebung.Workers;

namespace Testumgebung.Engine.Tests;

public sealed class ProcessEmergencyTests
{
    [Fact]
    public async Task Catalog_retains_independent_process_after_session_disposal()
    {
        var catalog = new ProcessCatalog();
        var session = new ProcessSession(catalog: catalog);
        var probe = Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe");
        var started = session.Start(new(ExternalProcessKind.Executable, probe, ["sleep", "60000"], AppContext.BaseDirectory,
            new Dictionary<string, string>(), Bound: false), "completed-run", Path.Combine(AppContext.BaseDirectory, "workers"), null);
        using var process = Process.GetProcessById(started.ProcessId);
        try
        {
            session.Dispose();
            Assert.False(process.HasExited);
            var result = Assert.Single(catalog.TerminateAll(TimeSpan.Zero));
            Assert.Equal(ProcessTerminationStatus.Killed, result.Status);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { if (!process.HasExited) process.Kill(true); session.Dispose(); }
    }
}

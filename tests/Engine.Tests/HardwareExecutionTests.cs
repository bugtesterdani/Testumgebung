using Testumgebung.Instruments;

namespace Testumgebung.Engine.Tests;

public sealed class HardwareExecutionTests
{
    [Fact]
    public async Task Emergency_scope_restores_normal_scheduling_and_propagates_failures()
    {
        Assert.False(HardwareExecution.IsEmergency);
        using (HardwareExecution.EnterEmergency())
        {
            var thread = Environment.CurrentManagedThreadId;
            Assert.Equal(thread, await HardwareExecution.Run(() => Environment.CurrentManagedThreadId, default));
            using (HardwareExecution.EnterEmergency()) Assert.True(HardwareExecution.IsEmergency);
            Assert.True(HardwareExecution.IsEmergency);
            await Assert.ThrowsAsync<IOException>(() => HardwareExecution.Run(() => throw new IOException("native"), default));
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HardwareExecution.Run(() => 1, cancelled.Token));
            await Assert.ThrowsAsync<IOException>(() => HardwareExecution.StartEmergency(() => throw new IOException("phase")));
        }
        Assert.False(HardwareExecution.IsEmergency);
        Assert.Equal(42, await HardwareExecution.Run(() => 42, default));
    }
}

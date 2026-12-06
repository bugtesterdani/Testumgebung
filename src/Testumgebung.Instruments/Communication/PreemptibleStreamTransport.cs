using Testumgebung.Contracts;

namespace Testumgebung.Instruments.Communication;

/// <summary>Retains interruption even when an underlying closed socket reports zero bytes instead of throwing.</summary>
internal sealed class PreemptibleStreamTransport(IStreamTransport inner) : IStreamTransport, IPreemptibleAdapter
{
    private volatile bool _interrupted;
    public string Description => inner.Description;
    public bool IsOpen => !_interrupted && inner.IsOpen;
    private void Check()
    {
        if (!_interrupted) return;
        inner.Close();
        throw new CommunicationException("Transport durch Notabschaltung unterbrochen.");
    }
    public async Task OpenAsync(CancellationToken token)
    { Check(); await inner.OpenAsync(token).ConfigureAwait(false); Check(); }
    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken token)
    { Check(); await inner.WriteAsync(data, token).ConfigureAwait(false); Check(); }
    public async Task<int> ReadAsync(Memory<byte> buffer, TimeSpan timeout, CancellationToken token)
    { Check(); var count = await inner.ReadAsync(buffer, timeout, token).ConfigureAwait(false); Check(); return count; }
    public void DiscardInput() { Check(); inner.DiscardInput(); }
    public void Preempt(string reason) { _interrupted = true; inner.Close(); }
    public void Close() => inner.Close();
    public void Dispose() => inner.Dispose();
}

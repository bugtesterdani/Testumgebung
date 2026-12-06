namespace Testumgebung.Contracts;

/// <summary>Optional emergency-only interruption of device I/O. Must not wait for the operation's session lock.</summary>
public interface IPreemptibleAdapter
{
    /// <summary>Interrupt the old session; subsequent emergency safe-state operations may reconnect.</summary>
    void Preempt(string reason);
}

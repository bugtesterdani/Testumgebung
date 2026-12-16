using Testumgebung.Domain.Definitions;

namespace Testumgebung.Presentation.ViewModels;

/// <summary>Display-only transport; the host never owns or controls the test run.</summary>
/// <remarks>Calls and notifications are serialized on the owning UI dispatcher.
/// Each open creates a new isolated resource snapshot. Closing releases the
/// renderer, including when initialization has not completed.</remarks>
public interface IOperatorViewHost : IDisposable
{
    bool IsRuntimeAvailable { get; }

    event EventHandler<OperatorViewMessageEventArgs>? MessageReceived;
    event EventHandler<OperatorViewFailureEventArgs>? Failed;

    Task OpenAsync(OperatorViewDefinition definition, CancellationToken cancellationToken = default);
    void SendJson(string json);
    void SetVisible(bool visible);
    void Close();
}

public sealed class OperatorViewMessageEventArgs(string json) : EventArgs
{
    public string Json { get; } = json;
}

public sealed class OperatorViewFailureEventArgs(string reason) : EventArgs
{
    public string Reason { get; } = reason;
}

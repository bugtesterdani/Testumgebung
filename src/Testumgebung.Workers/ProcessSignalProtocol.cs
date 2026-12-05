namespace Testumgebung.Workers;

internal sealed record ConsoleSignalRequest(int ProcessId, int GroupId, long StartedUtcTicks);
internal sealed record ConsoleSignalReply(int ProcessId, string Signal, bool Sent, string? Detail);

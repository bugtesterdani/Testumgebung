using System.Diagnostics;
using Testumgebung.Workers;

namespace Testumgebung.Engine.Tests;

public sealed class ProcessSignalSenderTests
{
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(5, 2)]
    public void Published_confirmations_survive_helper_timeout_or_later_failure(int mode, int confirmations)
    {
        var replies = Send(mode);
        Assert.Equal(confirmations, replies.Count(reply => reply.Sent));
        foreach (var pid in new[] { 710001, 710002 })
            Assert.Contains(replies, reply => reply.ProcessId == pid && !reply.Sent && reply.Detail!.Contains(mode == 5 ? "Exitcode 9" : "Zeitlimit"));
        var identity = replies.First(reply => reply.Sent).Detail!.Split(':');
        try
        {
            using var helper = Process.GetProcessById(int.Parse(identity[0]));
            Assert.True(helper.HasExited || helper.StartTime.ToUniversalTime().Ticks != long.Parse(identity[1]), "Signalhelfer läuft nach Ablauf des Zeitlimits weiter.");
        }
        catch (ArgumentException) { } // The helper has already disappeared from the process table.
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Missing_or_incomplete_publication_cannot_become_a_success(int mode)
    {
        var replies = Send(mode);
        Assert.Equal(2, replies.Count);
        Assert.All(replies, reply => { Assert.False(reply.Sent); Assert.Contains("Zeitlimit", reply.Detail!); });
    }

    private static IReadOnlyList<ConsoleSignalReply> Send(int mode)
    {
        var watch = Stopwatch.StartNew();
        var replies = ProcessSignalSender.Send(Path.Combine(AppContext.BaseDirectory, "fixtures", "process", "ProcessProbe.exe"),
            [new(710001, mode, 1), new(710002, mode, 1)], TimeSpan.FromSeconds(2));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
        return replies;
    }
}

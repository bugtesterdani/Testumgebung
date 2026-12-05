using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Testumgebung.Engine.Tests;

public sealed class ConsoleSignalAccountingTests
{
    [Theory]
    [InlineData("Ctrl+Break")]
    [InlineData("Ctrl+C")]
    public void Confirmed_shared_delivery_survives_the_targets_later_failed_pid_lookup(string signal)
    {
        var result = Complete(signal, confirmed: true, existing: "lookup-failed");
        Assert.Contains(result, reply => (string?)reply!["Signal"] == signal && (bool?)reply["Sent"] == true);
        Assert.Contains(result, reply => (string?)reply!["Signal"] == "Konsole" && (bool?)reply["Sent"] == false);
    }

    [Theory]
    [InlineData("Ctrl+Break", false)]
    [InlineData("Ctrl+C", false)]
    [InlineData("Ctrl+Break", null)]
    [InlineData("Ctrl+C", null)]
    public void Failed_or_missing_shared_delivery_is_not_reported_as_sent(string signal, bool? confirmed)
    {
        var result = Complete(signal, confirmed, "lookup-failed");
        Assert.DoesNotContain(result, reply => (bool?)reply!["Sent"] == true);
    }

    [Theory]
    [InlineData("Ctrl+Break")]
    [InlineData("Ctrl+C")]
    public void Existing_success_is_not_duplicated(string signal)
    {
        var result = Complete(signal, confirmed: true, existing: "sent");
        Assert.Single(result);
    }

    private static JsonArray Complete(string signal, bool? confirmed, string existing)
    {
        var assembly = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "workers", "csharp", "Testumgebung.Workers.CSharp.dll"));
        var requestType = assembly.GetType("Testumgebung.Workers.ConsoleSignalRequest")!;
        var replyType = assembly.GetType("Testumgebung.Workers.ConsoleSignalReply")!;
        var requests = JsonSerializer.Deserialize("[{\"ProcessId\":42,\"GroupId\":42,\"StartedUtcTicks\":1}]", requestType.MakeArrayType())!;
        var repliesType = typeof(List<>).MakeGenericType(replyType);
        var replies = (IList)Activator.CreateInstance(repliesType)!;
        replies.Add(Activator.CreateInstance(replyType, [42, existing == "sent" ? signal : "Konsole", existing == "sent", "Process is no longer running."])!);
        var groups = new Dictionary<int, bool>();
        var consoles = new Dictionary<int, bool>();
        if (confirmed is { } sent) (signal == "Ctrl+Break" ? groups : consoles)[42] = sent;
        var host = assembly.GetType("Testumgebung.Workers.CSharp.ConsoleSignalHost")!;
        host.GetMethod("CompleteSharedSignals", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [requests, groups, consoles, replies]);
        return JsonSerializer.SerializeToNode(replies, repliesType)!.AsArray();
    }
}

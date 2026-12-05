using System.Diagnostics;
using System.Text.Json;

namespace ProcessProbe;

internal static class SignalHelperProbe
{
    public static async Task<int> Run(string[] args)
    {
        var requests = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(args[1]))!;
        var mode = requests[0].GetProperty("GroupId").GetInt32();
        using var self = Process.GetCurrentProcess();
        var identity = self.Id + ":" + self.StartTime.ToUniversalTime().Ticks;
        var replies = requests.Take(mode == 2 ? 1 : requests.Length).Select(request => new
        {
            ProcessId = request.GetProperty("ProcessId").GetInt32(), Signal = "Ctrl+Break", Sent = true, Detail = identity
        }).ToArray();
        if (mode == 3) File.WriteAllText(args[2], "[");
        else if (mode != 4) File.WriteAllText(args[2], JsonSerializer.Serialize(replies));
        if (mode == 5) return 9;
        await Task.Delay(TimeSpan.FromMinutes(1)); // Results are ready, but exit/coverage finalization is stuck.
        return 0;
    }
}

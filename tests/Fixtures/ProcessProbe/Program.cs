using System.Diagnostics;
using System.Text.Json;

namespace ProcessProbe;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args[0] == "console-members") return await ConsoleMembershipProbe.RunAsync(uint.Parse(args[1]));
        if (args[0] == "interrupt") return InterruptProbe.Run(args.Skip(1).ToArray());
        if (args[0] == "--signal-processes") return await SignalHelperProbe.Run(args);
        if (args[0] == "blocked-worker")
        {
            Console.WriteLine("{\"t\":\"hello\",\"runtime\":\"blocked fixture\"}"); Console.Out.Flush();
            return InterruptProbe.Run(["ignore", args[1], args[2]]);
        }
        if (args[0] == "clone" && System.Environment.GetEnvironmentVariable("GIT_CONFIG_COUNT") == "4")
        {
            var header = System.Environment.GetEnvironmentVariable("GIT_CONFIG_VALUE_2")!;
            var encoded = header["Authorization: Basic ".Length..];
            var pair = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            var secret = pair[(pair.IndexOf(':') + 1)..];
            Console.Error.Write(secret == "auth-failure" ? "Authentication failed" : "fixture rejected " + secret + " " + encoded);
            return 1;
        }
        if (args[0] is "info" or "export" && args.Contains("--password-from-stdin"))
        {
            var config = Array.IndexOf(args, "--config-dir");
            if (config < 0 || !Directory.Exists(args[config + 1])) return 2;
            var password = await Console.In.ReadLineAsync();
            if (password != "svn-fixture-secret" || args.Any(a => a.Contains(password, StringComparison.Ordinal)))
            { Console.Error.Write("E170001: Authentication failed"); return 1; }
            if (args[0] == "info") Console.Write("<info><entry revision='42'><repository><uuid>fixture-uuid</uuid></repository></entry></info>");
            else { Directory.CreateDirectory(args[6]); await File.WriteAllTextAsync(Path.Combine(args[6], "project.json"), "fixture project"); }
            return 0;
        }
        if (args[0] is "-X" or "-u") { Console.Write(JsonSerializer.Serialize(args)); return 0; }
        if (args[0] == "flood") { Console.Write(new string('X', 1048577)); return 0; }
        if (args[0] == "dialog")
        {
            Console.Write("rea"); Console.Out.Flush();
            Console.Write("dy>"); Console.Out.Flush();
            var first = await Console.In.ReadLineAsync();
            Console.Error.Write("value=42;" + first + ";"); Console.Error.Flush();
            Console.Write("ready>"); Console.Out.Flush();
            var second = await Console.In.ReadLineAsync();
            Console.Write("done:" + second + ":" + await Console.In.ReadToEndAsync());
            return 0;
        }
        if (args[0] == "sleep") { await Task.Delay(int.Parse(args[1])); return 0; }
        if (args[0] == "streams")
        {
            await Task.WhenAll(Console.Out.WriteAsync(new string('O', 200000)), Console.Error.WriteAsync(new string('E', 200000)));
            return int.Parse(args[1]);
        }
        if (args[0] is "spawn" or "spawn-and-exit")
        {
            var start = new ProcessStartInfo(System.Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("sleep"); start.ArgumentList.Add("60000");
            using var child = Process.Start(start)!;
            File.WriteAllText(args[1], child.Id.ToString());
            if (args[0] == "spawn") await Task.Delay(60000);
            return 0;
        }
        if (args[0] == "pid") { File.WriteAllText(args[1], System.Environment.ProcessId.ToString()); await Task.Delay(60000); return 0; }
        if (args[0] == "throw") throw new InvalidOperationException("fixture invocation failed");
        Console.Write(JsonSerializer.Serialize(new { Arguments = args.Skip(2), WorkingDirectory = System.Environment.CurrentDirectory, Environment = System.Environment.GetEnvironmentVariable("PROBE_VALUE") }));
        Console.Error.Write("probe stderr");
        return int.Parse(args[1]);
    }
}
public static class Methods { public static Task<int> Main(string[] args) => Program.Main(args); }
public static class NoArguments { public static int Main() => 7; }
public static class VoidMain { public static void Main() => Console.Write("void"); }
public static class TaskMain { public static async Task Main() { await Task.Yield(); Console.Write("task"); } }
public static class InvalidMain { public static string Main() => "invalid"; }
public static class AmbiguousMain { public static int Main() => 0; public static int Main(string[] args) => 0; }

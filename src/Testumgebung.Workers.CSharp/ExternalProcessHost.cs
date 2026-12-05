/**
 * @file
 * @brief Startet externe Programme oder ruft einen .NET-Einstiegspunkt in einem eigenen Host auf.
 */

using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace Testumgebung.Workers.CSharp;

/// <summary>External program modes are separate from the code-worker JSON-lines protocol.</summary>
internal static class ExternalProcessHost
{
    private sealed record Command(string Executable, string[] Arguments, string WorkingDirectory,
        Dictionary<string, string> Environment, bool ShowWindow, bool CaptureOutput, string ErrorFile, string Encoding);

    public static async Task<int> ProxyAsync()
    {
        // The parent attaches the Windows job before sending this request. A target
        // therefore cannot create children in the interval before job assignment.
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        Console.InputEncoding = new System.Text.UTF8Encoding(false);
        using var inputStream = Console.OpenStandardInput();
        var request = JsonSerializer.Deserialize<Command>(await ReadStartupAsync(inputStream))
            ?? throw new InvalidDataException("Prozessauftrag fehlt.");
        try
        {
            var inputEncoding = System.Text.Encoding.GetEncoding(request.Encoding);
            var start = new ProcessStartInfo(request.Executable)
            {
                WorkingDirectory = request.WorkingDirectory, UseShellExecute = false,
                CreateNoWindow = !request.ShowWindow,
                RedirectStandardInput = true,
                StandardInputEncoding = inputEncoding.CodePage == 65001 ? new System.Text.UTF8Encoding(false) : inputEncoding,
                RedirectStandardOutput = request.CaptureOutput, RedirectStandardError = request.CaptureOutput
            };
            foreach (var argument in request.Arguments) start.ArgumentList.Add(argument);
            foreach (var item in request.Environment) start.Environment[item.Key] = item.Value;
            if (OperatingSystem.IsWindows())
            {
                WindowsProcessGroup.PrepareConsole(inputEncoding.CodePage, request.ShowWindow);
                using var target = WindowsProcessGroup.Start(start, Path.Combine(Path.GetDirectoryName(request.ErrorFile)!, "target.pid"));
                await target.WaitForExitAsync();
                return target.ExitCode;
            }
            return await PortableProxyAsync(start, inputStream, request.CaptureOutput);
        }
        catch (Exception ex) { return ReportError(request.ErrorFile, ex); }
    }

    private static async Task<int> PortableProxyAsync(ProcessStartInfo start, Stream inputStream, bool capture)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Prozessstart fehlgeschlagen.");
        using var inputCancellation = new CancellationTokenSource();
        var input = Task.Run(() => ForwardInputAsync(inputStream, process.StandardInput, inputCancellation.Token));
        var output = CopyOutputAsync(process, capture);
        await process.WaitForExitAsync();
        inputCancellation.Cancel();
        _ = input.ContinueWith(task => { _ = task.Exception; }, TaskScheduler.Default);
        await output;
        return process.ExitCode;
    }

    private static Task CopyOutputAsync(Process process, bool capture) => capture
        ? Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardOutput()),
            process.StandardError.BaseStream.CopyToAsync(Console.OpenStandardError())) : Task.CompletedTask;

    private static async Task<string> ReadStartupAsync(Stream source)
    {
        // Consume exactly the startup line. No buffered reader may prefetch
        // stdin commands arriving immediately after Start returns.
        using var bytes = new MemoryStream();
        var next = new byte[1];
        while (await source.ReadAsync(next) > 0)
        {
            if (next[0] == 10) return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
            if (bytes.Length >= 1048576) throw new InvalidDataException("Prozessauftrag zu groß.");
            bytes.WriteByte(next[0]);
        }
        throw new EndOfStreamException("Prozessauftrag fehlt.");
    }
    private static async Task ForwardInputAsync(Stream source, StreamWriter target, CancellationToken cancellationToken)
    {
        var bytes = new byte[4096];
        var chars = new char[4096];
        var decoder = System.Text.Encoding.UTF8.GetDecoder();
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(bytes, cancellationToken);
                var count = decoder.GetChars(bytes, 0, read, chars, 0, flush: read == 0);
                await target.WriteAsync(chars.AsMemory(0, count), cancellationToken);
                await target.FlushAsync(cancellationToken);
                if (read == 0) break;
            }
            target.Close(); // EOF must reach programs that read stdin to completion.
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    public static async Task<int> ManagedAsync(string[] args)
    {
        var file = Path.GetFullPath(args[1]);
        var typeName = args[2];
        var errorFile = args[3];
        try
        {
            if (OperatingSystem.IsWindows()) WindowsProcessGroup.EnableControlC();
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            Console.OutputEncoding = System.Text.Encoding.GetEncoding(args[4]);
            Console.InputEncoding = System.Text.Encoding.GetEncoding(args[4]);
            using var load = new ProgramLoadContext(file);
            var assembly = load.LoadFromAssemblyPath(file);
            var method = typeName.Length == 0 ? assembly.EntryPoint ?? throw new InvalidOperationException("DLL hat keinen Einstiegspunkt.")
                : SelectMain(assembly.GetType(typeName, throwOnError: true)!);
            var arguments = args.Skip(5).ToArray();
            var value = method.Invoke(null, method.GetParameters().Length == 0 ? null : [arguments]);
            if (value is Task<int> integerTask) return await integerTask;
            if (value is Task task) { await task; return 0; }
            return value is int code ? code : 0;
        }
        catch (Exception ex) { return ReportError(errorFile, ex); }
    }

    private static MethodInfo SelectMain(Type type)
    {
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(methodInfo => methodInfo.Name == "Main" && !methodInfo.ContainsGenericParameters
            && (methodInfo.GetParameters().Length == 0 || methodInfo.GetParameters() is [{ ParameterType: var parameter }] && parameter == typeof(string[]))
            && (methodInfo.ReturnType == typeof(void) || methodInfo.ReturnType == typeof(int) || methodInfo.ReturnType == typeof(Task) || methodInfo.ReturnType == typeof(Task<int>))).ToList();
        return methods.Count == 1 ? methods[0] : throw new InvalidOperationException("Genau eine public static Main() oder Main(string[]) mit void, int, Task oder Task<int> erforderlich.");
    }

    private static int ReportError(string file, Exception error)
    {
        var cause = error is TargetInvocationException { InnerException: not null } invocation ? invocation.InnerException : error;
        File.WriteAllText(file, cause!.Message);
        return 253;
    }

    private sealed class ProgramLoadContext(string file) : AssemblyLoadContext(isCollectible: true), IDisposable
    {
        private readonly AssemblyDependencyResolver _resolver = new(file);
        protected override Assembly? Load(AssemblyName name)
            => _resolver.ResolveAssemblyToPath(name) is { } path ? LoadFromAssemblyPath(path) : null;
        protected override IntPtr LoadUnmanagedDll(string name)
            => _resolver.ResolveUnmanagedDllToPath(name) is { } path ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
        public void Dispose() => Unload();
    }
}

using Testumgebung.Domain.Processes;
using Testumgebung.Workers;

namespace Testumgebung.Engine.Tests;

public sealed class ExternalPythonPathTests
{
    [Theory]
    [InlineData("python", true)]
    [InlineData("python.exe", true)]
    [InlineData("python", false)]
    [InlineData("python.exe", false)]
    public async Task External_python_resolves_names_from_the_targets_path(string interpreter, bool bound)
    {
        var directory = Path.Combine(Path.GetTempPath(), "external-python-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var workers = Path.Combine(AppContext.BaseDirectory, "workers");
        var python = CodeRuntimeOptions.ResolvePython(workers);
        var script = Path.Combine(directory, "script ü.py");
        File.WriteAllText(script, "import sys\nprint('path-interpreter-ok')\nprint(sys.argv[1])\n");
        try
        {
            using var session = new ProcessSession();
            var fallback = CodeRuntimeOptions.ResolvePython(Path.Combine(directory, "without-bundled-runtime"));
            Assert.Equal("python", fallback);
            var request = new ProcessLaunch(ExternalProcessKind.Python, script, ["Argument mit ü und Leerzeichen"], directory,
                new Dictionary<string, string> { ["PATH"] = '"' + Path.GetDirectoryName(python)! + '"' }, Bound: bound,
                PythonExecutable: interpreter == "python" ? null : interpreter);
            var started = session.Start(request, "owner", workers, fallback);
            var result = await session.WaitAsync(started.Handle, TimeSpan.FromSeconds(15), default);
            Assert.Null(result.HostError);
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("path-interpreter-ok", result.StandardOutput);
            Assert.Contains("Argument mit ü und Leerzeichen", result.StandardOutput);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Missing_interpreter_name_does_not_fall_back_to_another_python()
    {
        var directory = Path.Combine(Path.GetTempPath(), "missing-python-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var script = Path.Combine(directory, "script.py");
        var marker = Path.Combine(directory, "executed");
        File.WriteAllText(script, "open('executed', 'w').write('wrong interpreter')");
        try
        {
            using var session = new ProcessSession();
            var workers = Path.Combine(AppContext.BaseDirectory, "workers");
            var request = new ProcessLaunch(ExternalProcessKind.Python, script, [], directory,
                new Dictionary<string, string> { ["PATH"] = Path.GetDirectoryName(CodeRuntimeOptions.ResolvePython(workers))! },
                PythonExecutable: "missing-python-" + Guid.NewGuid().ToString("N"));
            var started = session.Start(request, "owner", workers, null);
            var result = await session.WaitAsync(started.Handle, TimeSpan.FromSeconds(15), default);
            Assert.NotNull(result.HostError);
            Assert.False(File.Exists(marker));
        }
        finally { Directory.Delete(directory, true); }
    }
}

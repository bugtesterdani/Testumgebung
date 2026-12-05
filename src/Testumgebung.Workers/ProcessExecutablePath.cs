namespace Testumgebung.Workers;

/// <summary>Resolve executable names before CreateProcess receives a non-null application name.</summary>
internal static class ProcessExecutablePath
{
    internal static string Resolve(string executable, string? searchPath)
    {
        if (Path.IsPathFullyQualified(executable)) return executable;
        if (File.Exists(executable)) return Path.GetFullPath(executable);
        foreach (var directory in (searchPath ?? "").Split(Path.PathSeparator))
        {
            var candidate = Path.Combine(directory.Trim('"'), Path.HasExtension(executable) ? executable : executable + ".exe");
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        return executable; // Preserve the actual startup error for a missing executable.
    }
}

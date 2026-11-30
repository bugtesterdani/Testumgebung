using System.Runtime.InteropServices;
using System.Text;

namespace Testumgebung.Workers;

internal static class PythonProcessPath
{
    private const int ErrorInsufficientBuffer = 122;
    private static readonly Lazy<string?> PackageFamily = new(GetPackageFamily);

    internal static string Resolve(string executable)
        => Resolve(executable, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), PackageFamily.Value);

    internal static string Resolve(string executable, string localAppData, string? packageFamily)
    {
        if (packageFamily is null || !Path.IsPathFullyQualified(executable))
            return executable;

        var relative = Path.GetRelativePath(localAppData, executable);
        var managedPrefix = Path.Combine("Testumgebung", "PythonEnvironments") + Path.DirectorySeparatorChar;
        if (!relative.StartsWith(managedPrefix, StringComparison.OrdinalIgnoreCase))
            return executable;

        // A child process can see the physical path even when it cannot see the package's merged AppData view.
        var physical = Path.Combine(localAppData, "Packages", packageFamily, "LocalCache", "Local", relative);
        return File.Exists(physical) ? physical : executable;
    }

    private static string? GetPackageFamily()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        uint length = 0;
        if (GetCurrentPackageFamilyName(ref length, null) != ErrorInsufficientBuffer)
            return null;

        var family = new StringBuilder((int)length);
        return GetCurrentPackageFamilyName(ref length, family) == 0 ? family.ToString() : null;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetCurrentPackageFamilyName(ref uint packageFamilyNameLength, StringBuilder? packageFamilyName);
}

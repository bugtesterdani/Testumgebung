using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Testumgebung.EntraBroker;

internal enum BrokerLaunchMode { Help, Setup, PackagedSetup, Standalone, Service, Invalid }

internal static class BrokerLaunch
{
    internal static BrokerLaunchMode Resolve(string[] args, bool packaged, bool windowsService)
        => args switch
        {
            ["--help"] => BrokerLaunchMode.Help,
            ["--standalone"] => BrokerLaunchMode.Standalone,
            ["--setup-msix"] => BrokerLaunchMode.PackagedSetup,
            ["--setup"] => packaged ? BrokerLaunchMode.PackagedSetup : BrokerLaunchMode.Setup,
            [] when packaged => BrokerLaunchMode.PackagedSetup,
            [] when windowsService => BrokerLaunchMode.Service,
            [] => BrokerLaunchMode.Setup,
            _ => BrokerLaunchMode.Invalid
        };

    // An execution alias has no fixed arguments. Use Windows package identity,
    // not the executable path, to select the safe MSIX setup mode automatically.
    internal static bool HasPackageIdentity()
    {
        const int errorInsufficientBuffer = 122;
        const int appModelErrorNoPackage = 15700;
        uint length = 0;
        var result = GetCurrentPackageFullName(ref length, IntPtr.Zero);
        return result switch
        {
            0 or errorInsufficientBuffer => true,
            appModelErrorNoPackage => false,
            _ => throw new Win32Exception(result, "Paketidentität des Entra-Brokers konnte nicht bestimmt werden.")
        };
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}

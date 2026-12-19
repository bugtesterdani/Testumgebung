using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Testumgebung.EntraBroker;

/// <summary>Fail closed before assigning any broker ACL to a standalone identity.</summary>
internal static class BrokerAccount
{
    private const int SidTypeUser = 1;
    private const int InsufficientBuffer = 122;
    private const uint IncludeIndirect = 1;
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    internal static SecurityIdentifier Resolve(string account)
    {
        var sid = (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
        using var current = WindowsIdentity.GetCurrent();
        if (sid == current.User || sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
            sid.IsWellKnown(WellKnownSidType.LocalServiceSid) || sid.IsWellKnown(WellKnownSidType.NetworkServiceSid))
            throw new InvalidOperationException("Ein separates Standardkonto ist erforderlich, nicht das administrierende oder ein Systemkonto.");

        var canonical = LookupUser(sid);
        if (sid.IsWellKnown(WellKnownSidType.AccountAdministratorSid) ||
            sid.IsWellKnown(WellKnownSidType.AccountGuestSid) || IsLocalAdministrator(canonical))
            throw new InvalidOperationException("Das Broker-Konto muss ein Standard-Benutzerkonto ohne Administratorrechte sein.");
        return sid;
    }

    /// <summary>SID translation alone also accepts aliases, groups and computers.</summary>
    internal static string LookupUser(SecurityIdentifier sid)
    {
        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        uint nameLength = 0, domainLength = 0;
        if (LookupAccountSid(null, bytes, null, ref nameLength, null, ref domainLength, out _) ||
            Marshal.GetLastWin32Error() != InsufficientBuffer)
            throw new InvalidOperationException("Der Typ des Broker-Kontos konnte nicht sicher ermittelt werden.");
        var name = new StringBuilder(checked((int)nameLength));
        var domain = new StringBuilder(checked((int)domainLength));
        if (!LookupAccountSid(null, bytes, name, ref nameLength, domain, ref domainLength, out var type))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Der Typ des Broker-Kontos konnte nicht sicher ermittelt werden.");
        if (type != SidTypeUser || name.Length == 0 || domain.Length == 0)
            throw new InvalidOperationException("Nur ein einzelnes Windows-Benutzerkonto ist zulässig, keine Gruppe, Domäne oder Computeridentität.");
        return domain.ToString() + "\\" + name;
    }

    private static bool IsLocalAdministrator(string canonicalAccount)
    {
        // Use the canonical localized group name from the well-known SID, not a hard-coded English name.
        var administratorGroup = ((NTAccount)Administrators.Translate(typeof(NTAccount))).Value;
        administratorGroup = administratorGroup[(administratorGroup.LastIndexOf('\\') + 1)..];
        var status = NetUserGetLocalGroups(null, canonicalAccount, 0, IncludeIndirect, out var buffer,
            uint.MaxValue, out var entries, out var total);
        try
        {
            if (status != 0 || entries != total)
                throw new InvalidOperationException("Die lokalen Gruppenmitgliedschaften des Broker-Kontos konnten nicht vollständig geprüft werden (Windows-Code " + status + ").");
            for (var index = 0; index < entries; index++)
            {
                var pointer = Marshal.ReadIntPtr(buffer, checked(index * IntPtr.Size));
                var group = Marshal.PtrToStringUni(pointer);
                if (group is null)
                    throw new InvalidOperationException("Die lokalen Gruppenmitgliedschaften des Broker-Kontos konnten nicht sicher geprüft werden.");
                if (string.Equals(group, administratorGroup, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        finally
        {
            if (buffer != IntPtr.Zero) NetApiBufferFree(buffer);
        }
    }

    [DllImport("advapi32.dll", EntryPoint = "LookupAccountSidW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupAccountSid(string? systemName, byte[] sid, StringBuilder? name,
        ref uint nameLength, StringBuilder? referencedDomainName, ref uint domainLength, out int use);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint NetUserGetLocalGroups(string? server, string user, uint level, uint flags,
        out IntPtr buffer, uint preferredMaximumLength, out uint entriesRead, out uint totalEntries);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern uint NetApiBufferFree(IntPtr buffer);
}

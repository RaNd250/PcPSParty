// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.AccessControl;
using System.Security.Principal;

namespace SquadDock.Windows.Desktop;

/// <summary>Conservative, non-mutating ACL decision for a future elevated updater.
/// Any unknown effective write authority on Program Files fails closed.</summary>
internal static class ProtectedBetaStageAcl
{
    internal const string StageSddl = "O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";
    internal const string FileSddl = "O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)";
    private const string Administrators = "S-1-5-32-544", SystemAccount = "S-1-5-18";
    private const string TrustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
    private const int FileAllAccess = 0x001f01ff;
    private const uint MutatingRights = 0x500d0156; // GenericWrite/All, write/delete/ACL ownership rights

    private static bool TrustedOwner(SecurityIdentifier? sid) => sid?.Value is Administrators or SystemAccount or TrustedInstaller;
    private static bool StageOwner(SecurityIdentifier? sid) => sid?.Value is Administrators or SystemAccount;

    internal static bool IsProtectedParent(RawSecurityDescriptor descriptor)
    {
        if (!TrustedOwner(descriptor.Owner) || descriptor.DiscretionaryAcl is not { } acl ||
            !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent)) return false;
        foreach (GenericAce ace in acl)
        {
            if (ace.AceFlags.HasFlag(AceFlags.InheritOnly)) continue;
            if (ace is not CommonAce common || common.IsCallback) return false;
            if (common.AceQualifier == AceQualifier.AccessDenied) continue;
            if (common.AceQualifier != AceQualifier.AccessAllowed ||
                ((unchecked((uint)common.AccessMask) & MutatingRights) != 0 && !TrustedOwner(common.SecurityIdentifier))) return false;
        }
        return true;
    }

    internal static bool IsExactStage(RawSecurityDescriptor descriptor) => IsExact(descriptor, AceFlags.ObjectInherit | AceFlags.ContainerInherit);
    internal static bool IsExactFile(RawSecurityDescriptor descriptor) => IsExact(descriptor, AceFlags.None);

    private static bool IsExact(RawSecurityDescriptor descriptor, AceFlags expectedFlags)
    {
        if (!StageOwner(descriptor.Owner) || !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected) ||
            !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent) || descriptor.DiscretionaryAcl is not { Count: 2 } acl) return false;
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (GenericAce ace in acl)
        {
            if (ace is not CommonAce { AceQualifier: AceQualifier.AccessAllowed, IsCallback: false } common ||
                common.AceFlags != expectedFlags || common.AccessMask != FileAllAccess ||
                !StageOwner(common.SecurityIdentifier) || !allowed.Add(common.SecurityIdentifier.Value)) return false;
        }
        return allowed.SetEquals([Administrators, SystemAccount]);
    }

    // Headless synthetic Windows self-test; never modifies ACLs or opens any path.
    internal static bool SelfTest() =>
        IsExactStage(new RawSecurityDescriptor(StageSddl)) &&
        IsExactFile(new RawSecurityDescriptor(FileSddl)) &&
        !IsExactFile(new RawSecurityDescriptor("O:BUG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)")) &&
        IsProtectedParent(new RawSecurityDescriptor("O:SYG:SYD:(A;;FA;;;SY)(A;;FA;;;BA)(A;;FRFX;;;BU)")) &&
        !IsProtectedParent(new RawSecurityDescriptor("O:SYG:SYD:(A;;FA;;;SY)(A;;FW;;;BU)")) &&
        !IsProtectedParent(new RawSecurityDescriptor("O:BUG:BUD:(A;;FR;;;BU)")) &&
        !IsExactStage(new RawSecurityDescriptor("O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FR;;;BU)")) &&
        !IsExactStage(new RawSecurityDescriptor("O:BAG:BAD:(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)"));
}

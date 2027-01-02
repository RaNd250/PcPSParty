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
    internal const string RegistrySddl = "O:BAG:BAD:P(A;;KA;;;SY)(A;;KA;;;BA)";
    private const string Administrators = "S-1-5-32-544", SystemAccount = "S-1-5-18", CreatorOwner = "S-1-3-0";
    private const string TrustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
    private const int FileAllAccess = 0x001f01ff, RegistryAllAccess = 0x000f003f, RegistryReadAccess = 0x00020019;
    private const uint MutatingRights = 0x500d0156; // GenericWrite/All, write/delete/ACL ownership rights

    private static bool TrustedOwner(SecurityIdentifier? sid) => sid?.Value is Administrators or SystemAccount or TrustedInstaller;
    private static bool StageOwner(SecurityIdentifier? sid) => sid?.Value is Administrators or SystemAccount;

    internal static bool IsProtectedParent(RawSecurityDescriptor descriptor) => IsProtectedParent(descriptor, MutatingRights);
    internal static bool IsProtectedRegistryParent(RawSecurityDescriptor descriptor) => IsProtectedParent(descriptor, 0x500d0026, registryParent:true);

    private static bool IsProtectedParent(RawSecurityDescriptor descriptor, uint mutatingRights, bool registryParent=false)
    {
        if (!TrustedOwner(descriptor.Owner) || descriptor.DiscretionaryAcl is not { } acl ||
            !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent)) return false;
        bool sawCreatorOwner=false;
        foreach (GenericAce ace in acl)
        {
            // HKLM SOFTWARE on native Windows has a standard CI/KA Creator
            // Owner placeholder. It is not a principal granted parent write;
            // inheritance substitutes the child's creator SID. The protected
            // anchor is independently verified as exact protected noninherited
            // BA/SYSTEM full + exact enrolled normal-user KEY_READ.
            // Microsoft [MS-DTYP] Well-Known SID Structures and Win32 well-known SIDs:
            // https://learn.microsoft.com/en-us/windows/win32/secauthz/well-known-sids
            // Match ONLY the observed standard registry-parent inheritance ACE,
            // not other SIDs, flags, masks, duplicate or callback/object ACEs.
            if (registryParent && ace is KnownAce known && known.SecurityIdentifier.Value == CreatorOwner)
            {
                if (sawCreatorOwner || ace is not CommonAce { AceQualifier: AceQualifier.AccessAllowed, IsCallback:false } creator ||
                    creator.AceFlags != AceFlags.ContainerInherit || creator.AccessMask != RegistryAllAccess)
                    return false;
                sawCreatorOwner=true;continue;
            }
            if (ace.AceFlags.HasFlag(AceFlags.InheritOnly)) continue;
            if (ace is not CommonAce common || common.IsCallback) return false;
            if (common.AceQualifier == AceQualifier.AccessDenied) continue;
            if (common.AceQualifier != AceQualifier.AccessAllowed ||
                ((unchecked((uint)common.AccessMask) & mutatingRights) != 0 && !TrustedOwner(common.SecurityIdentifier))) return false;
        }
        return true;
    }

    internal static bool IsExactStage(RawSecurityDescriptor descriptor) => IsExact(descriptor, AceFlags.ObjectInherit | AceFlags.ContainerInherit, FileAllAccess);
    internal static bool IsExactFile(RawSecurityDescriptor descriptor) => IsExact(descriptor, AceFlags.None, FileAllAccess);
    internal static bool IsExactRegistry(RawSecurityDescriptor descriptor) => IsExact(descriptor, AceFlags.None, RegistryAllAccess);

    // Key enrollment v2 grants the exact normal-user SID read-only KEY_READ.
    // Never interpret a broader ACE, inherited ACE, owner or group as consent.
    internal static string? AnchorReaderSid(RawSecurityDescriptor descriptor)
    {
        if (!StageOwner(descriptor.Owner) || !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected) ||
            !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent) || descriptor.DiscretionaryAcl is not { Count: 3 } acl) return null;
        var writers = new HashSet<string>(StringComparer.Ordinal); string? reader = null;
        foreach (GenericAce ace in acl)
        {
            if (ace is not CommonAce { AceQualifier: AceQualifier.AccessAllowed, IsCallback: false } common || common.AceFlags != AceFlags.None) return null;
            string sid = common.SecurityIdentifier.Value;
            if (StageOwner(common.SecurityIdentifier))
            {
                if (common.AccessMask != RegistryAllAccess || !writers.Add(sid)) return null;
            }
            else
            {
                if (reader is not null || common.AccessMask != RegistryReadAccess || !ProtectedBetaJournalAnchor.EligibleReaderSid(sid)) return null;
                reader = sid;
            }
        }
        return writers.SetEquals([Administrators, SystemAccount]) ? reader : null;
    }

    private static bool IsExact(RawSecurityDescriptor descriptor, AceFlags expectedFlags, int expectedAccess)
    {
        if (!StageOwner(descriptor.Owner) || !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected) ||
            !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent) || descriptor.DiscretionaryAcl is not { Count: 2 } acl) return false;
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (GenericAce ace in acl)
        {
            if (ace is not CommonAce { AceQualifier: AceQualifier.AccessAllowed, IsCallback: false } common ||
                common.AceFlags != expectedFlags || common.AccessMask != expectedAccess ||
                !StageOwner(common.SecurityIdentifier) || !allowed.Add(common.SecurityIdentifier.Value)) return false;
        }
        return allowed.SetEquals([Administrators, SystemAccount]);
    }

    // Headless synthetic Windows self-test; never modifies ACLs or opens any path.
    internal static bool SelfTest() =>
        IsExactStage(new RawSecurityDescriptor(StageSddl)) &&
        IsExactFile(new RawSecurityDescriptor(FileSddl)) &&
        IsExactRegistry(new RawSecurityDescriptor(RegistrySddl)) &&
        AnchorReaderSid(new RawSecurityDescriptor("O:BAG:BAD:P(A;;KA;;;SY)(A;;KA;;;BA)(A;;KR;;;S-1-5-21-1-2-3-1001)")) == "S-1-5-21-1-2-3-1001" &&
        AnchorReaderSid(new RawSecurityDescriptor("O:BAG:BAD:P(A;;KA;;;SY)(A;;KA;;;BA)(A;;KW;;;S-1-5-21-1-2-3-1001)")) is null &&
        AnchorReaderSid(new RawSecurityDescriptor("O:BAG:BAD:P(A;;KA;;;SY)(A;;KA;;;BA)(A;;KR;;;BU)")) is null &&
        AnchorReaderSid(new RawSecurityDescriptor("O:BAG:BAD:P(A;;KA;;;SY)(A;;KA;;;BA)(A;CI;KR;;;S-1-5-21-1-2-3-1001)")) is null &&
        AnchorReaderSid(new RawSecurityDescriptor("O:BAG:BAD:P(A;;KA;;;SY)(A;;KA;;;BA)(A;;KR;;;S-1-5-21-1-2-3-1001)(A;;KR;;;BU)")) is null &&
        !IsExactRegistry(new RawSecurityDescriptor("O:BAG:BAD:P(A;;KA;;;SY)(A;;KR;;;BU)")) &&
        !IsProtectedRegistryParent(new RawSecurityDescriptor("O:SYG:SYD:(A;;KA;;;SY)(A;;KW;;;BU)")) &&
        // Exact native SOFTWARE parent ACL observed on disposable Windows.
        IsProtectedRegistryParent(new RawSecurityDescriptor("O:BAD:PAI(A;CI;KR;;;BU)(A;CI;KA;;;BA)(A;CI;KA;;;SY)(A;CI;KA;;;CO)(A;CI;KR;;;AC)")) &&
        !IsProtectedRegistryParent(new RawSecurityDescriptor("O:BAD:P(A;CI;KA;;;BA)(A;CI;KW;;;CO)")) &&
        !IsProtectedRegistryParent(new RawSecurityDescriptor("O:BAD:P(A;CI;KA;;;BA)(A;;KA;;;CO)")) &&
        !IsProtectedRegistryParent(new RawSecurityDescriptor("O:BAD:P(A;CI;KA;;;BA)(A;CIIO;KA;;;CO)")) &&
        !IsProtectedRegistryParent(new RawSecurityDescriptor("O:BAD:P(A;CI;KA;;;BA)(A;OICI;KA;;;CO)")) &&
        !IsProtectedRegistryParent(new RawSecurityDescriptor("O:BAD:P(A;CI;KA;;;BA)(A;CIID;KA;;;CO)")) &&
        !IsProtectedRegistryParent(new RawSecurityDescriptor("O:BAD:P(A;CI;KA;;;BA)(A;CI;KA;;;CG)")) &&
        !IsProtectedRegistryParent(new RawSecurityDescriptor("O:BAD:P(A;CI;KA;;;BA)(A;CI;KA;;;BU)")) &&
        !IsProtectedRegistryParent(new RawSecurityDescriptor("O:BAD:P(A;CI;KA;;;BA)(A;CI;KA;;;CO)(A;CI;KA;;;CO)")) &&
        !IsProtectedRegistryParent(new RawSecurityDescriptor("O:BUD:P(A;CI;KA;;;BA)(A;CI;KA;;;CO)")) &&
        !IsProtectedParent(new RawSecurityDescriptor("O:BAD:P(A;CI;FA;;;BA)(A;CI;FA;;;CO)")) &&
        AnchorReaderSid(new RawSecurityDescriptor("O:BAD:P(A;;KA;;;SY)(A;;KA;;;BA)(A;CI;KA;;;CO)")) is null &&
        !IsExactFile(new RawSecurityDescriptor("O:BUG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)")) &&
        IsProtectedParent(new RawSecurityDescriptor("O:SYG:SYD:(A;;FA;;;SY)(A;;FA;;;BA)(A;;FRFX;;;BU)")) &&
        !IsProtectedParent(new RawSecurityDescriptor("O:SYG:SYD:(A;;FA;;;SY)(A;;FW;;;BU)")) &&
        !IsProtectedParent(new RawSecurityDescriptor("O:BUG:BUD:(A;;FR;;;BU)")) &&
        !IsExactStage(new RawSecurityDescriptor("O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FR;;;BU)")) &&
        !IsExactStage(new RawSecurityDescriptor("O:BAG:BAD:(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)"));
}

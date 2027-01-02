// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Updates;

public enum HelperLifecycleAction { OrdinaryAppInstallOrUpdate, ManualBootstrap, ManualRotate, ExplicitAppUninstall, RetireEnrollment }
public enum HelperLifecycleOutcome { NoHelperChange, InstallPlan, RotationPlan, UninstallPlan, RetirementReviewOnly, Refused }

/// <summary>Trusted future in-process gate results. These booleans are not
/// authorization by themselves, and must never be accepted from caller IPC.</summary>
public sealed record HelperLifecycleAuthority(Guid InstallId,string UserSid,bool VerifiedSameNormalOwner,
    bool ExplicitLifecycleApproval,bool ExplicitUacApproved,bool ElevatedTrustedBootstrap,bool AllClientsStopped,
    bool HelperNotRunning,bool NoHelperHandlesHeld,bool ExclusiveBootstrapMaintenanceOwned,
    bool IndependentRetirementApproval=false,bool VerifiedRetirementBackupAndLedger=false);

/// <summary>Independently observed fixed sibling helper root, exact inventory and
/// bytes, not a caller path or caller-supplied ignore list. If absent, require a
/// trusted probe to establish absence, not merely a missing/unreadable file.</summary>
public sealed record HelperOwnershipObservation(bool DirectoryPresent,bool FixedRootAndAclVerified,
    ReadOnlyMemory<byte> ExactInventoryBytes,IReadOnlyList<ManagedPayloadEntry> ObservedFiles,IReadOnlyList<string> ObservedDirectories);

/// <summary>Manual candidate identity from independently authenticated signed
/// current-app enrollment artifact + actual reviewed helper closure. The
/// artifact's signed helper digest/protocol must match the candidate bytes.</summary>
public sealed record HelperLifecycleCandidate(JournalArtifact SignedCurrentApp,string EnrolledKeySha256,
    bool IndependentlyVerifiedSignedCurrentAppAndHelper,bool InstalledAppClosureVerified,ReadOnlyMemory<byte> ExactHelperInventoryBytes);

/// <summary>Pure plan only. Paths are safe relative file/directory names under
/// the fixed verified sibling, never executable paths or deletion commands.
/// A future privileged bootstrap must re-probe exact handles/ownership, write a
/// durable recovery plan, verify each relative path again and stop on changes.
/// No recursive cleanup, no execution, no key or ordinary journal mutation.</summary>
public sealed record HelperLifecyclePlan(HelperLifecycleOutcome Outcome,string Explanation,
    IReadOnlyList<string> RemoveOwnedFiles,IReadOnlyList<string> RemoveEmptyOwnedDirectories,IReadOnlyList<string> InstallExactFiles,
    bool RemoveRootOnlyIfEmpty,bool RevokeProtectedConsentFirst,bool RetainUserData,bool RetainProtectedJournalAndAnchor,
    long MinimumRetainedSerialFloor,bool RequireIndependentManualReEnrollment,bool KeepPriorEnrollmentUntilVerifiedMigration)
{
    /// <summary>Rotation removal list is only an ownership inventory for the
    /// prior helper, not permission to delete before fresh staged closure and
    /// verified recoverable migration. A future adapter must preserve the prior
    /// helper bytes and enrollment until durable completion.</summary>
    public bool RemoveOwnedFilesOnlyAfterVerifiedMigration => Outcome==HelperLifecycleOutcome.RotationPlan && RemoveOwnedFiles.Count>0;
}

public static class HelperLifecyclePolicy
{
    private static readonly IReadOnlyList<string> Empty=Array.Empty<string>();
    private sealed record ExactClosure(IReadOnlyList<string> Files,IReadOnlyList<string> Directories);

    public static HelperLifecyclePlan Plan(HelperLifecycleAction action,BetaJournalState? enrolled,HelperLifecycleAuthority authority,
        HelperOwnershipObservation observed,HelperLifecycleCandidate? candidate=null)
    {
        long floor=enrolled?.SerialFloor??0;
        if(action==HelperLifecycleAction.OrdinaryAppInstallOrUpdate)
            return new(HelperLifecycleOutcome.NoHelperChange,"Ordinary app setup does not own or change the protected helper.",Empty,Empty,Empty,false,false,true,true,Math.Max(0,floor),false,false);
        try
        {
            if(enrolled is not null) BetaInstallJournal.Validate(enrolled);
            if(!Authorized(enrolled,authority)||!observed.FixedRootAndAclVerified)
                return Refuse(floor,"Verify the original owner, normal UAC authorization, exclusive bootstrap maintenance and all client/helper handles stopped; no cleanup was planned.");
            if(enrolled?.Transaction is not null)
                return Refuse(floor,"Resolve the protected pending transaction through exact recovery before helper maintenance or uninstall.");
            if(!observed.DirectoryPresent&&(observed.ExactInventoryBytes.Length!=0||observed.ObservedFiles.Count!=0||observed.ObservedDirectories.Count!=0))
                return Refuse(floor,"Helper absence is inconsistent with observed contents; verify the fixed protected root independently.");
            ExactClosure? owned=null;
            if(observed.DirectoryPresent)
            {
                if(enrolled is null) return Refuse(floor,"An existing helper root has no protected ownership enrollment; leave it untouched and identify it manually.");
                owned=VerifyOwned(enrolled,observed);
                if(owned is null) return Refuse(floor,"Existing helper contains missing, foreign, modified, aliased or unverified objects. No helper files will be removed; review ownership/closure manually.");
            }
            switch(action)
            {
                case HelperLifecycleAction.ManualBootstrap:
                case HelperLifecycleAction.ManualRotate:
                {
                    if(candidate is null||!candidate.IndependentlyVerifiedSignedCurrentAppAndHelper||!candidate.InstalledAppClosureVerified||!JournalArtifact.IsDigest(candidate.EnrolledKeySha256))
                        return Refuse(floor,"Independently authenticate the installed signed app, exact candidate helper bundle and enrolled key before manual bootstrap.");
                    var target=candidate.SignedCurrentApp;target.Validate();
                    var next=CandidateClosure(target,candidate.ExactHelperInventoryBytes);
                    if(enrolled is null)
                    {
                        if(action!=HelperLifecycleAction.ManualBootstrap||owned is not null)
                            return Refuse(floor,"Initial enrollment requires independently verified absent helper root and explicit bootstrap.");
                        return new(HelperLifecycleOutcome.InstallPlan,"Create-new protected helper closure through independently approved enrollment and verify it before any consent.",Empty,Empty,next.Files,false,false,true,true,target.Serial,true,false);
                    }
                    if(candidate.EnrolledKeySha256!=enrolled.PinnedKeySha256)
                        return Refuse(floor,"Release-key rotation requires a separate independently approved key migration; ordinary helper lifecycle cannot replace it.");
                    bool sameHelper=target.HelperProtocol==enrolled.HelperProtocol&&target.HelperClosureSha256==enrolled.HelperClosureSha256;
                    if(target.HelperProtocol<enrolled.HelperProtocol)
                        return Refuse(floor,"Helper protocol downgrade refused.");
                    if(sameHelper&&target==enrolled.Current)
                    {
                        if(action==HelperLifecycleAction.ManualRotate)
                            return Refuse(floor,"This is already the enrolled helper identity; no rotation is necessary.");
                        if(owned is not null)
                            return new(HelperLifecycleOutcome.NoHelperChange,"Exact enrolled helper already present; leave it and its protected journal alone.",Empty,Empty,Empty,false,false,true,true,floor,false,false);
                        return new(HelperLifecycleOutcome.InstallPlan,"Restore the exact enrolled helper only; keep the prior journal/high-water floor and re-verify before consent.",Empty,Empty,next.Files,false,true,true,true,floor,false,true);
                    }
                    // A distinct helper bundle or current-app identity can only
                    // be a separately authorized manual migration preserving the
                    // previous trusted state until the new closure is verified.
                    if(action!=HelperLifecycleAction.ManualRotate||target.Serial<=floor||GitHubUpdate.ParseVersion(target.Version)<GitHubUpdate.ParseVersion(enrolled.Current.Version))
                        return Refuse(floor,"A changed helper/enrollment needs explicit manual rotation, non-downgraded app version, and a new signed serial above the burned floor.");
                    if(sameHelper)
                        return new(HelperLifecycleOutcome.RotationPlan,"Re-enroll the independently verified manually installed app while retaining the exact enrolled helper; restore it only if absent, and preserve the high-water floor.",
                            Empty,Empty,owned is null?next.Files:Empty,false,true,true,true,Math.Max(floor,target.Serial),true,true);
                    return new(HelperLifecycleOutcome.RotationPlan,"Stage the independently verified new helper separately, revoke protected consent and retain prior enrollment/serial floor until explicit verified migration commits; no ordinary writer rotation.",
                        owned?.Files??Empty,owned?.Directories??Empty,next.Files,owned is not null,true,true,true,Math.Max(floor,target.Serial),true,true);
                }
                case HelperLifecycleAction.ExplicitAppUninstall:
                    if(candidate is not null) return Refuse(floor,"Uninstall cannot carry a replacement helper candidate.");
                    return new(HelperLifecycleOutcome.UninstallPlan,"Revoke protected consent, remove only exact verified owned helper files and empty listed directories/root-if-empty; retain user data and protected antirollback enrollment.",
                        owned?.Files??Empty,owned?.Directories??Empty,Empty,owned is not null,enrolled is not null,true,true,floor,false,false);
                case HelperLifecycleAction.RetireEnrollment:
                    if(candidate is not null||enrolled is null||observed.DirectoryPresent||enrolled.OptedIn||!authority.IndependentRetirementApproval||!authority.VerifiedRetirementBackupAndLedger)
                        return Refuse(floor,"Retirement is a separate owner-approved operation: remove the verified helper, revoke consent and independently verify the protected retirement backup/serial ledger first.");
                    return new(HelperLifecycleOutcome.RetirementReviewOnly,"Independent manual retirement may be reviewed against the protected backup/serial ledger. This plan never deletes the journal, anchor or user data and cannot authorize a fresh lower floor.",Empty,Empty,Empty,false,false,true,true,floor,true,true);
                default:return Refuse(floor,"Unknown helper lifecycle action.");
            }
        }
        catch(Exception ex) when(ex is InvalidDataException or System.Security.Cryptography.CryptographicException or ArgumentException or InvalidOperationException or NullReferenceException or OverflowException)
        { return Refuse(floor,"Invalid enrollment, inventory, closure or identity evidence. Leave helper and protected journal untouched; verify evidence independently."); }
    }

    private static bool Authorized(BetaJournalState? enrolled,HelperLifecycleAuthority authority) =>
        authority.InstallId!=Guid.Empty&&BetaInstallJournal.IsCanonicalNormalUserSid(authority.UserSid)&&authority.VerifiedSameNormalOwner&&
        authority.ExplicitLifecycleApproval&&authority.ExplicitUacApproved&&authority.ElevatedTrustedBootstrap&&authority.AllClientsStopped&&
        authority.HelperNotRunning&&authority.NoHelperHandlesHeld&&authority.ExclusiveBootstrapMaintenanceOwned&&
        (enrolled is null||(authority.InstallId==enrolled.InstallId&&authority.UserSid==enrolled.AuthorizedUserSid));

    private static HelperLifecyclePlan Refuse(long floor,string reason)=>new(HelperLifecycleOutcome.Refused,reason,Empty,Empty,Empty,false,false,true,true,Math.Max(0,floor),false,false);

    private static ExactClosure CandidateClosure(JournalArtifact target,ReadOnlyMemory<byte> exactInventory)
    {
        if(target.HelperProtocol!=BetaHelperIdentity.CurrentProtocol) throw new InvalidDataException("Unsupported helper protocol.");
        var entries=ManagedPayloadInventory.ParseVerified(exactInventory.Span,target.HelperClosureSha256,ManagedInventoryKind.Helper);
        var dirs=HelperPayloadProbePolicy.ExpectedDirectories(entries);
        // Include only the independently authenticated exact index plus its hashed
        // entries. Directory order permits deepest-first empty-only cleanup.
        var files=entries.Select(e=>e.RelativePath).Append(ManagedPayloadInventory.HelperFileName).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        var directories=dirs.OrderByDescending(x=>x.Count(c=>c=='/')).ThenBy(x=>x,StringComparer.Ordinal).ToArray();
        return new(files,directories);
    }

    private static ExactClosure? VerifyOwned(BetaJournalState enrolled,HelperOwnershipObservation observed)
    {
        if(observed.ObservedFiles.Count>ManagedPayloadInventory.MaxFiles+1||observed.ObservedDirectories.Count>InstalledPayloadProbePolicy.MaxDirectories) return null;
        var entries=ManagedPayloadInventory.ParseVerified(observed.ExactInventoryBytes.Span,enrolled.HelperClosureSha256,ManagedInventoryKind.Helper);
        var owned=CandidateClosure(enrolled.Current,observed.ExactInventoryBytes);
        if(!ManagedPayloadInventory.VerifyObserved(entries,observed.ObservedFiles,enrolled.HelperClosureSha256,kind:ManagedInventoryKind.Helper)) return null;
        // Stronger exact canonical casing/set checks than Windows lookup; no
        // aliases or extra empty/foreign directories may become deletion targets.
        var files=new HashSet<string>(observed.ObservedFiles.Select(x=>x.RelativePath),StringComparer.Ordinal);
        var dirs=new HashSet<string>(observed.ObservedDirectories,StringComparer.Ordinal);
        if(files.Count!=observed.ObservedFiles.Count||dirs.Count!=observed.ObservedDirectories.Count||!files.SetEquals(owned.Files)||!dirs.SetEquals(owned.Directories)) return null;
        return owned;
    }
}

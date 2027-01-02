// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace SquadDock.Core.Updates;

/// <summary>Exact immutable release/package and independently verified managed
/// payload-closure identity. Values are trusted only when constructed by a pinned
/// verifier and protected local installation probe, not by deserializing a request.</summary>
public sealed record JournalArtifact(string Version, string Tag, long ReleaseId, long Serial, string SourceCommit,
    long InstallerSize, string InstallerSha256, string ManifestSha256, string SignatureSha256, string PayloadClosureSha256, int HelperProtocol, string HelperClosureSha256)
{
    /// <summary>Expected target identity from the authenticated manifest, not an observed installed closure.</summary>
    public static JournalArtifact FromVerifiedManifest(SignedBetaManifest manifest, ReadOnlySpan<byte> originalManifest,
        ReadOnlySpan<byte> originalSignature)
        => FromVerified(manifest, originalManifest, originalSignature, manifest.PayloadClosureSha256);

    /// <summary>Bind the independently measured closure (or exact expected target digest) to the signed value.</summary>
    public static JournalArtifact FromVerified(SignedBetaManifest manifest, ReadOnlySpan<byte> originalManifest,
        ReadOnlySpan<byte> originalSignature, string independentlyVerifiedClosureSha256)
    {
        if (manifest.PayloadClosureSha256 != independentlyVerifiedClosureSha256)
            throw new CryptographicException("Payload closure differs from the signed manifest identity.");
        if (originalManifest.Length is < 1 or > SignedBetaUpdate.MaxManifestBytes || originalSignature.Length is < 1 or > SignedBetaUpdate.MaxSignatureBytes)
            throw new InvalidDataException("Invalid signed identity bytes.");
        var artifact = new JournalArtifact(manifest.Version.ToString(), manifest.Tag, manifest.ReleaseId, manifest.Serial,
            manifest.SourceCommit, manifest.Installer.Size, manifest.Sha256, Digest(originalManifest), Digest(originalSignature), independentlyVerifiedClosureSha256, manifest.HelperProtocol, manifest.HelperClosureSha256);
        artifact.Validate(); return artifact;
    }

    internal static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    internal static bool IsDigest(string? text) => text is not null && Regex.IsMatch(text, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    internal void Validate()
    {
        var version = GitHubUpdate.ParseVersion(Version);
        if (Tag is null || !Regex.IsMatch(Tag, @"\Av" + Regex.Escape(version.ToString()) + @"-beta\.[1-9][0-9]{0,5}\z", RegexOptions.CultureInvariant) ||
            ReleaseId <= 0 || Serial <= 0 || SourceCommit is null || !Regex.IsMatch(SourceCommit, @"\A[0-9a-f]{40}\z", RegexOptions.CultureInvariant) || SourceCommit.All(c => c == '0') ||
            InstallerSize <= 0 || InstallerSize > GitHubUpdate.MaxInstallerBytes || !IsDigest(InstallerSha256) || !IsDigest(ManifestSha256) ||
            !IsDigest(SignatureSha256) || !IsDigest(PayloadClosureSha256) || !new BetaHelperIdentity(HelperProtocol,HelperClosureSha256).IsValid) throw new InvalidDataException("Invalid exact journal artifact identity.");
    }
}

public enum BetaJournalPhase { Staged, Installing, VerifiedInstalled, RollbackRecovery, RecoveryVerified }
public enum JournalMaintenance { None, OwnedByTransaction, ForeignOrUnknown }
public enum JournalRestartDisposition { Idle, AwaitResumeOrAbandon, InspectInterruptedInstall, AwaitFinalizeInstalled, AwaitExplicitRecovery, AwaitFinalizeRecovery, Blocked }
public sealed record BetaJournalTransaction(Guid Id, JournalArtifact Previous, JournalArtifact Target, BetaJournalPhase Phase);

/// <summary>Protected machine state. Persist using an authenticated machine-local
/// store, never a caller-writable settings file. A burned serial is never lowered.</summary>
public sealed record BetaJournalState(long Revision, Guid InstallId, string AuthorizedUserSid, string PinnedKeySha256,
    bool OptedIn, long SerialFloor, JournalArtifact Current, JournalArtifact? HistoricalPrevious, BetaJournalTransaction? Transaction,
    int HelperProtocol, string HelperClosureSha256);

/// <summary>In-process results from the future trusted helper's live token/
/// authorization/maintenance gate. These records are decisions' inputs, not
/// proof by themselves; never accept them from caller-controlled IPC data.</summary>
public sealed record JournalAuthorization(long ExpectedRevision, Guid InstallId, string UserSid, string PinnedKeySha256,
    bool VerifiedSameNormalUser, bool ExplicitUacApproved, bool ElevatedTrustedHelper, bool AllClientsStopped, bool PartyInactive,
    JournalMaintenance Maintenance, Guid? MaintenanceTransactionId, BetaHelperIdentity IndependentlyVerifiedHelperIdentity);

/// <summary>Separate owner consent observation: changes only the protected
/// opt-in bit. It never grants installation, maintenance or exit authority.
/// Active voice/client sessions do not prevent consent revocation or a user
/// explicitly selecting a preference; actual installation has stricter gates.</summary>
public sealed record JournalConsentAuthorization(long ExpectedRevision,Guid InstallId,string UserSid,string PinnedKeySha256,
    BetaHelperIdentity IndependentlyVerifiedHelperIdentity,bool VerifiedSameNormalUser,bool ExplicitUacAndLocalConfirmation,
    bool ElevatedTrustedHelper,bool ConfirmedOptIn,bool NoMaintenance);

/// <summary>Trusted local probe, not updater metadata. Healthy means a complete
/// verified payload closure and deterministic offline health check of this exact install.</summary>
public sealed record JournalObservation(Guid InstallId, JournalArtifact? Artifact, bool EntireClosureVerified, bool Healthy);

/// <summary>Pure transaction decisions; no I/O, network, UAC, startup, process
/// invocation, or package launch permission. Persist each result durably before
/// any external work associated with that phase. A previous record can never
/// authorize recovery once the transaction has finalized.</summary>
public static class BetaInstallJournal
{
    public static BetaJournalState Initialize(Guid installId, string userSid, string pinnedKeySha256, JournalArtifact verifiedCurrent)
    {
        var state = new BetaJournalState(0, installId, userSid, pinnedKeySha256, false, verifiedCurrent.Serial, verifiedCurrent, null, null, verifiedCurrent.HelperProtocol, verifiedCurrent.HelperClosureSha256);
        Validate(state); return state;
    }

    internal static void Validate(BetaJournalState state)
    {
        if (state.Revision < 0 || state.InstallId == Guid.Empty || !IsCanonicalNormalUserSid(state.AuthorizedUserSid) || !JournalArtifact.IsDigest(state.PinnedKeySha256) ||
            state.Current is null || state.SerialFloor < state.Current.Serial || !new BetaHelperIdentity(state.HelperProtocol,state.HelperClosureSha256).IsValid || !SameHelper(state, state.Current)) throw new InvalidDataException("Invalid protected installation journal.");
        state.Current.Validate();
        if (state.HistoricalPrevious is { } history)
        {
            history.Validate();
            if (!SameHelper(state, history) || history.Serial >= state.Current.Serial || GitHubUpdate.ParseVersion(history.Version) >= GitHubUpdate.ParseVersion(state.Current.Version))
                throw new InvalidDataException("Invalid historical installation identity.");
        }
        if (state.Transaction is { } tx)
        {
            if (tx.Id == Guid.Empty || tx.Previous != state.Current || tx.Target is null || !SameHelper(state, tx.Target) || tx.Target.Serial != state.SerialFloor || tx.Target.Serial <= tx.Previous.Serial ||
                GitHubUpdate.ParseVersion(tx.Target.Version) <= GitHubUpdate.ParseVersion(tx.Previous.Version) || !Enum.IsDefined(tx.Phase))
                throw new InvalidDataException("Invalid protected transaction identity.");
            tx.Target.Validate();
        }
    }

    private static bool SameHelper(BetaJournalState state, JournalArtifact artifact) =>
        artifact.HelperProtocol == state.HelperProtocol && artifact.HelperClosureSha256 == state.HelperClosureSha256;

    // Canonical shape only; the OS token and same-user gate independently establish identity.
    public static bool IsCanonicalNormalUserSid(string? value)
    {
        if (value is null || value.Length > 184 || !Regex.IsMatch(value, @"\AS-1-(?:0|[1-9][0-9]{0,14})(?:-(?:0|[1-9][0-9]{0,9})){1,15}\z", RegexOptions.CultureInvariant)) return false;
        var parts = value.Split('-');
        return ulong.TryParse(parts[2], out var authority) && authority <= 0xffffffffffffUL && parts.Skip(3).All(v => uint.TryParse(v, out _)) &&
            value is not ("S-1-5-18" or "S-1-5-19" or "S-1-5-20" or "S-1-5-32-544");
    }

    private static void Authorize(BetaJournalState state, JournalAuthorization auth, bool requireOptIn, bool requireMaintenance)
    {
        Validate(state);
        if (state.Revision != auth.ExpectedRevision || state.InstallId != auth.InstallId || state.AuthorizedUserSid != auth.UserSid ||
            state.PinnedKeySha256 != auth.PinnedKeySha256 || auth.IndependentlyVerifiedHelperIdentity != new BetaHelperIdentity(state.HelperProtocol,state.HelperClosureSha256) || !auth.VerifiedSameNormalUser || !auth.ExplicitUacApproved || !auth.ElevatedTrustedHelper ||
            !auth.AllClientsStopped || !auth.PartyInactive || (requireOptIn && !state.OptedIn))
            throw new InvalidOperationException("Protected transaction authorization is unavailable or stale.");
        if (requireMaintenance ? auth.Maintenance != JournalMaintenance.OwnedByTransaction || state.Transaction is null || auth.MaintenanceTransactionId != state.Transaction.Id
            : auth.Maintenance != JournalMaintenance.None || auth.MaintenanceTransactionId is not null)
            throw new InvalidOperationException("Maintenance is active or not owned by this transaction.");
    }

    private static void RequireObservation(BetaJournalState state, JournalObservation observed, JournalArtifact expected)
    {
        if (observed.InstallId != state.InstallId || !observed.EntireClosureVerified || !observed.Healthy || observed.Artifact != expected)
            throw new InvalidOperationException("Installed payload closure and health are not independently verified.");
    }

    private static BetaJournalState Next(BetaJournalState state, BetaJournalState next)
    {
        var advanced = next with { Revision = checked(state.Revision + 1) };
        ValidateSuccessor(state, advanced); return advanced;
    }

    public static BetaJournalState SetOptIn(BetaJournalState state, JournalAuthorization auth, bool enabled)
    {
        Authorize(state, auth, false, false);
        if (state.Transaction is not null) throw new InvalidOperationException("Resolve pending transaction before changing enrollment.");
        return state.OptedIn == enabled ? state : Next(state, state with { OptedIn = enabled });
    }

    public static BetaJournalState SetOptInFromConfirmedOwner(BetaJournalState state,JournalConsentAuthorization auth,bool enabled)
    {
        Validate(state);
        if(state.Transaction is not null||state.Revision!=auth.ExpectedRevision||state.InstallId!=auth.InstallId||state.AuthorizedUserSid!=auth.UserSid||
            state.PinnedKeySha256!=auth.PinnedKeySha256||auth.IndependentlyVerifiedHelperIdentity!=new BetaHelperIdentity(state.HelperProtocol,state.HelperClosureSha256)||
            !auth.VerifiedSameNormalUser||!auth.ExplicitUacAndLocalConfirmation||!auth.ElevatedTrustedHelper||auth.ConfirmedOptIn!=enabled||!auth.NoMaintenance)
            throw new InvalidOperationException("Exact owner consent or idle protected journal unavailable.");
        return state.OptedIn==enabled?state:Next(state,state with {OptedIn=enabled});
    }

    public static BetaJournalState Stage(BetaJournalState state, JournalAuthorization auth, JournalObservation installed,
        JournalArtifact freshlyVerifiedTarget, Guid transactionId)
    {
        Authorize(state, auth, true, false); RequireObservation(state, installed, state.Current); freshlyVerifiedTarget.Validate();
        if (state.Transaction is not null || transactionId == Guid.Empty || !SameHelper(state, freshlyVerifiedTarget) || freshlyVerifiedTarget.Serial <= state.SerialFloor ||
            GitHubUpdate.ParseVersion(freshlyVerifiedTarget.Version) <= GitHubUpdate.ParseVersion(state.Current.Version))
            throw new InvalidOperationException("Beta update is replayed, not newer, or another transaction exists.");
        // Burn serial in the protected journal before any installation side effect.
        return Next(state, state with { SerialFloor = freshlyVerifiedTarget.Serial,
            Transaction = new(transactionId, state.Current, freshlyVerifiedTarget, BetaJournalPhase.Staged) });
    }

    private static BetaJournalTransaction Phase(BetaJournalState state, BetaJournalPhase expected) =>
        state.Transaction is { } tx && tx.Phase == expected ? tx : throw new InvalidOperationException("Unexpected update phase.");

    public static BetaJournalState AbandonStaged(BetaJournalState state, JournalAuthorization auth, JournalObservation installed)
    {
        Authorize(state, auth, false, false); _ = Phase(state, BetaJournalPhase.Staged); RequireObservation(state, installed, state.Current);
        return Next(state, state with { Transaction = null }); // serial floor remains burned
    }

    public static BetaJournalState BeginInstall(BetaJournalState state, JournalAuthorization auth, JournalObservation installed,
        JournalArtifact independentlyReverifiedTarget)
    {
        Authorize(state, auth, true, true); var tx = Phase(state, BetaJournalPhase.Staged); RequireObservation(state, installed, tx.Previous);
        if (independentlyReverifiedTarget != tx.Target) throw new InvalidOperationException("Target does not match pending authenticated package.");
        return Next(state, state with { Transaction = tx with { Phase = BetaJournalPhase.Installing } });
    }

    public static BetaJournalState MarkInstalledVerified(BetaJournalState state, JournalAuthorization auth, JournalObservation installed)
    {
        Authorize(state, auth, true, true); var tx = Phase(state, BetaJournalPhase.Installing); RequireObservation(state, installed, tx.Target);
        return Next(state, state with { Transaction = tx with { Phase = BetaJournalPhase.VerifiedInstalled } });
    }

    public static BetaJournalState FinalizeInstalled(BetaJournalState state, JournalAuthorization auth, JournalObservation installed)
    {
        Authorize(state, auth, true, true); var tx = Phase(state, BetaJournalPhase.VerifiedInstalled); RequireObservation(state, installed, tx.Target);
        return Next(state, state with { Current = tx.Target, HistoricalPrevious = tx.Previous, Transaction = null });
    }

    public static BetaJournalState BeginRecovery(BetaJournalState state, JournalAuthorization auth, Guid observedInstallId,
        JournalArtifact independentlyAuthenticatedRecordedRecoveryPackage)
    {
        // Recovery is never permission to install any older release; require exact
        // previous protected metadata and explicit fresh same-user/UAC gate.
        Authorize(state, auth, false, true);
        if (state.Transaction is not { Phase: BetaJournalPhase.Installing or BetaJournalPhase.VerifiedInstalled } tx ||
            observedInstallId != state.InstallId || independentlyAuthenticatedRecordedRecoveryPackage != tx.Previous)
            throw new InvalidOperationException("No matching interrupted transaction recovery package.");
        return Next(state, state with { Transaction = tx with { Phase = BetaJournalPhase.RollbackRecovery } });
    }

    public static BetaJournalState MarkRecoveryVerified(BetaJournalState state, JournalAuthorization auth, JournalObservation installed)
    {
        Authorize(state, auth, false, true); var tx = Phase(state, BetaJournalPhase.RollbackRecovery); RequireObservation(state, installed, tx.Previous);
        return Next(state, state with { Transaction = tx with { Phase = BetaJournalPhase.RecoveryVerified } });
    }

    public static BetaJournalState FinalizeRecovery(BetaJournalState state, JournalAuthorization auth, JournalObservation installed)
    {
        Authorize(state, auth, false, true); var tx = Phase(state, BetaJournalPhase.RecoveryVerified); RequireObservation(state, installed, tx.Previous);
        return Next(state, state with { Transaction = null }); // never lower the burned serial
    }

    /// <summary>Startup after a crash only reports what further explicit recovery
    /// decision is needed. It never resumes, launches or rolls back automatically.</summary>
    public static JournalRestartDisposition InspectRestart(BetaJournalState state, Guid observedInstallId)
    {
        Validate(state);
        if (state.InstallId != observedInstallId) return JournalRestartDisposition.Blocked;
        return state.Transaction?.Phase switch
        {
            null => JournalRestartDisposition.Idle,
            BetaJournalPhase.Staged => JournalRestartDisposition.AwaitResumeOrAbandon,
            BetaJournalPhase.Installing => JournalRestartDisposition.InspectInterruptedInstall,
            BetaJournalPhase.VerifiedInstalled => JournalRestartDisposition.AwaitFinalizeInstalled,
            BetaJournalPhase.RollbackRecovery => JournalRestartDisposition.AwaitExplicitRecovery,
            BetaJournalPhase.RecoveryVerified => JournalRestartDisposition.AwaitFinalizeRecovery,
            _ => JournalRestartDisposition.Blocked
        };
    }

    internal static void ValidateSuccessor(BetaJournalState old, BetaJournalState next)
    {
        Validate(old); Validate(next);
        if (next.Revision != checked(old.Revision + 1) || next.InstallId != old.InstallId || next.AuthorizedUserSid != old.AuthorizedUserSid ||
            next.PinnedKeySha256 != old.PinnedKeySha256 || next.HelperProtocol != old.HelperProtocol || next.HelperClosureSha256 != old.HelperClosureSha256 || next.SerialFloor < old.SerialFloor)
            throw new InvalidDataException("Invalid journal successor identity or serial.");
        // Independently check persisted state transitions, without accepting
        // purported authorization from stored/requested data.
        bool legal = (old.Transaction?.Phase, next.Transaction?.Phase) switch
        {
            (null, null) => next == (old with { Revision = next.Revision, OptedIn = !old.OptedIn }),
            (null, BetaJournalPhase.Staged) => old.OptedIn && next.SerialFloor > old.SerialFloor &&
                next == (old with { Revision = next.Revision, Transaction = next.Transaction, SerialFloor = next.SerialFloor }),
            (BetaJournalPhase.Staged, null) or (BetaJournalPhase.RecoveryVerified, null) => next == (old with { Revision = next.Revision, Transaction = null }),
            (BetaJournalPhase.VerifiedInstalled, null) => next == (old with { Revision = next.Revision, Transaction = null,
                Current = old.Transaction!.Target, HistoricalPrevious = old.Transaction.Previous }),
            (BetaJournalPhase.Staged, BetaJournalPhase.Installing) or (BetaJournalPhase.Installing, BetaJournalPhase.VerifiedInstalled) or
            (BetaJournalPhase.Installing, BetaJournalPhase.RollbackRecovery) or (BetaJournalPhase.VerifiedInstalled, BetaJournalPhase.RollbackRecovery) or
            (BetaJournalPhase.RollbackRecovery, BetaJournalPhase.RecoveryVerified) => next == (old with { Revision = next.Revision,
                Transaction = old.Transaction! with { Phase = next.Transaction!.Phase } }),
            _ => false
        };
        if (!legal) throw new InvalidDataException("Invalid protected journal transition.");
    }
}

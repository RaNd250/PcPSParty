// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Updates;

// Unknown is deliberately the default. A future orchestrator must obtain a
// current affirmative observation, not assume a missing signal means idle.
public enum BetaUpdateActivity { Unknown, Clear, Busy }
public enum BetaUpdateProgress
{
    Unknown, NoCheckYet, CheckingOrStaging, ManifestVerified,
    InstallerVerified, AwaitingUac, UnconfirmedOrFailed, Cancelled
}
public enum BetaUpdateRunDecision
{
    Unavailable, OptedOut, Cancelled, UnverifiedInstallContext,
    DeferredBusyOrUnknown, BlockedUnconfirmed,
    IdleCheckAllowed, IdleStagingAllowed, InProgress,
    VerifiedReadyAwaitingUser, AwaitingUac
}

/// <summary>Observations supplied by a future Windows orchestrator. A verified
/// install context means the registered, protected Program Files installation
/// running as its expected non-elevated user; not just a path string.</summary>
public sealed record BetaUpdateRunSnapshot
{
    public BetaUpdateBootstrapState Bootstrap { get; init; }
    public bool UserOptedIn { get; init; }
    public bool InstalledPathVerified { get; init; }
    public bool CurrentUserVerified { get; init; }
    public bool AccountAndBridgeKnown { get; init; }
    public BetaUpdateActivity VoiceParty { get; init; }
    public BetaUpdateActivity CaptureOrRecording { get; init; }
    public BetaUpdateActivity AppOperation { get; init; }
    public BetaUpdateActivity Maintenance { get; init; }
    public BetaUpdateActivity OtherClientSession { get; init; }
    public BetaUpdateProgress Progress { get; init; }
    public bool CancellationRequested { get; init; }
}

/// <summary>Pure fail-closed scheduling decision. Never launches, closes,
/// restarts or retries a process. Reassess before each stage, during staging,
/// before asking the user to install, and after normal UAC. A protected helper
/// must independently reverify all authorization and file-handle conditions.</summary>
public static class BetaUpdateRunPolicy
{
    public static BetaUpdateRunDecision Evaluate(BetaUpdateRunSnapshot state)
    {
        if (state.CancellationRequested || state.Progress == BetaUpdateProgress.Cancelled) return BetaUpdateRunDecision.Cancelled;
        if (state.Bootstrap != BetaUpdateBootstrapState.Ready) return BetaUpdateRunDecision.Unavailable;
        if (!state.UserOptedIn) return BetaUpdateRunDecision.OptedOut;
        if (!state.InstalledPathVerified || !state.CurrentUserVerified) return BetaUpdateRunDecision.UnverifiedInstallContext;
        if (state.Progress is BetaUpdateProgress.Unknown or BetaUpdateProgress.UnconfirmedOrFailed) return BetaUpdateRunDecision.BlockedUnconfirmed;
        if (!state.AccountAndBridgeKnown || state.VoiceParty != BetaUpdateActivity.Clear ||
            state.CaptureOrRecording != BetaUpdateActivity.Clear || state.AppOperation != BetaUpdateActivity.Clear ||
            state.Maintenance != BetaUpdateActivity.Clear || state.OtherClientSession != BetaUpdateActivity.Clear)
            return BetaUpdateRunDecision.DeferredBusyOrUnknown;
        return state.Progress switch
        {
            BetaUpdateProgress.NoCheckYet => BetaUpdateRunDecision.IdleCheckAllowed,
            BetaUpdateProgress.ManifestVerified => BetaUpdateRunDecision.IdleStagingAllowed,
            BetaUpdateProgress.CheckingOrStaging => BetaUpdateRunDecision.InProgress,
            BetaUpdateProgress.InstallerVerified => BetaUpdateRunDecision.VerifiedReadyAwaitingUser,
            BetaUpdateProgress.AwaitingUac => BetaUpdateRunDecision.AwaitingUac,
            _ => BetaUpdateRunDecision.BlockedUnconfirmed
        };
    }
}

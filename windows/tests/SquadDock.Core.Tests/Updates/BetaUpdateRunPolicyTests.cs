// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class BetaUpdateRunPolicyTests
{
    private static readonly BetaUpdateRunSnapshot Idle = new()
    {
        Bootstrap = BetaUpdateBootstrapState.Ready, UserOptedIn = true,
        InstalledPathVerified = true, CurrentUserVerified = true, AccountAndBridgeKnown = true,
        VoiceParty = BetaUpdateActivity.Clear, CaptureOrRecording = BetaUpdateActivity.Clear,
        AppOperation = BetaUpdateActivity.Clear, Maintenance = BetaUpdateActivity.Clear,
        OtherClientSession = BetaUpdateActivity.Clear, Progress = BetaUpdateProgress.NoCheckYet
    };

    [Fact]
    public void DefaultsAndMissingAuthorizationFailClosed()
    {
        Assert.Equal(BetaUpdateRunDecision.Unavailable, BetaUpdateRunPolicy.Evaluate(new()));
        Assert.Equal(BetaUpdateRunDecision.Unavailable, BetaUpdateRunPolicy.Evaluate(Idle with { Bootstrap = BetaUpdateBootstrapState.ProtectedHelperUnavailable }));
        Assert.Equal(BetaUpdateRunDecision.OptedOut, BetaUpdateRunPolicy.Evaluate(Idle with { UserOptedIn = false }));
        Assert.Equal(BetaUpdateRunDecision.UnverifiedInstallContext, BetaUpdateRunPolicy.Evaluate(Idle with { InstalledPathVerified = false }));
        Assert.Equal(BetaUpdateRunDecision.UnverifiedInstallContext, BetaUpdateRunPolicy.Evaluate(Idle with { CurrentUserVerified = false }));
        Assert.Equal(BetaUpdateRunDecision.BlockedUnconfirmed, BetaUpdateRunPolicy.Evaluate(Idle with { Progress = BetaUpdateProgress.Unknown }));
        Assert.Equal(BetaUpdateRunDecision.BlockedUnconfirmed, BetaUpdateRunPolicy.Evaluate(Idle with { Progress = BetaUpdateProgress.UnconfirmedOrFailed }));
    }

    [Fact]
    public void EveryActiveOrUnknownSignalDefersCheckStagingAndReadyInstall()
    {
        foreach (var progress in new[] { BetaUpdateProgress.NoCheckYet, BetaUpdateProgress.ManifestVerified,
            BetaUpdateProgress.CheckingOrStaging, BetaUpdateProgress.InstallerVerified, BetaUpdateProgress.AwaitingUac })
        {
            var state = Idle with { Progress = progress };
            Assert.Equal(BetaUpdateRunDecision.DeferredBusyOrUnknown, BetaUpdateRunPolicy.Evaluate(state with { AccountAndBridgeKnown = false }));
            foreach (var activity in new[] { BetaUpdateActivity.Unknown, BetaUpdateActivity.Busy })
            {
                foreach (var blocked in new[] { state with { VoiceParty = activity }, state with { CaptureOrRecording = activity },
                    state with { AppOperation = activity }, state with { Maintenance = activity }, state with { OtherClientSession = activity } })
                    Assert.Equal(BetaUpdateRunDecision.DeferredBusyOrUnknown, BetaUpdateRunPolicy.Evaluate(blocked));
            }
        }
    }

    [Fact]
    public void IdleStagesRemainDistinctFromUserInstallConfirmationAndCancellation()
    {
        Assert.Equal(BetaUpdateRunDecision.IdleCheckAllowed, BetaUpdateRunPolicy.Evaluate(Idle));
        Assert.Equal(BetaUpdateRunDecision.IdleStagingAllowed, BetaUpdateRunPolicy.Evaluate(Idle with { Progress = BetaUpdateProgress.ManifestVerified }));
        Assert.Equal(BetaUpdateRunDecision.InProgress, BetaUpdateRunPolicy.Evaluate(Idle with { Progress = BetaUpdateProgress.CheckingOrStaging }));
        Assert.Equal(BetaUpdateRunDecision.VerifiedReadyAwaitingUser, BetaUpdateRunPolicy.Evaluate(Idle with { Progress = BetaUpdateProgress.InstallerVerified }));
        Assert.Equal(BetaUpdateRunDecision.AwaitingUac, BetaUpdateRunPolicy.Evaluate(Idle with { Progress = BetaUpdateProgress.AwaitingUac }));
        Assert.Equal(BetaUpdateRunDecision.Cancelled, BetaUpdateRunPolicy.Evaluate(Idle with { Progress = BetaUpdateProgress.Cancelled }));
        Assert.Equal(BetaUpdateRunDecision.Cancelled, BetaUpdateRunPolicy.Evaluate(Idle with { CancellationRequested = true, Progress = BetaUpdateProgress.CheckingOrStaging }));
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Updates;

/// <summary>Pure UI observation projection. No platform calls, no authority
/// granted by UI. Freshness uses monotonic elapsed time supplied by the UI.</summary>
public sealed record BetaGuiActivity(
    bool WindowVisible,bool ClosingOrCancelled,bool OptedIn,bool AccountKnown,bool PartyKnown,
    bool StatusAgreement,bool ExplicitPartyIdle,bool PartyBusy,bool AudioKnown,bool AudioIdle,
    bool UserOperationBusy,bool DialogBusy,bool SessionUnchanged,TimeSpan SinceConfirmedPoll);

public static class BetaGuiActivityPolicy
{
    public static BetaUpdateRunSnapshot Project(BetaGuiActivity a,BetaUpdateBootstrapState bootstrap)
    {
        bool fresh=a.SinceConfirmedPoll>=TimeSpan.Zero && a.SinceConfirmedPoll<=TimeSpan.FromSeconds(5);
        bool known=a.WindowVisible && fresh && a.AccountKnown && a.PartyKnown && a.StatusAgreement && a.SessionUnchanged;
        return new()
        {
            Bootstrap=bootstrap,UserOptedIn=a.OptedIn,
            AccountAndBridgeKnown=known,
            VoiceParty=a.PartyBusy?BetaUpdateActivity.Busy:known&&a.ExplicitPartyIdle?BetaUpdateActivity.Clear:BetaUpdateActivity.Unknown,
            CaptureOrRecording=!a.AudioKnown?BetaUpdateActivity.Unknown:a.AudioIdle?BetaUpdateActivity.Clear:BetaUpdateActivity.Busy,
            AppOperation=a.UserOperationBusy||a.DialogBusy?BetaUpdateActivity.Busy:a.WindowVisible&&a.SessionUnchanged?BetaUpdateActivity.Clear:BetaUpdateActivity.Unknown,
            // OS adapter independently verifies actual maintenance/other clients.
            Maintenance=a.WindowVisible&&!a.ClosingOrCancelled?BetaUpdateActivity.Clear:BetaUpdateActivity.Unknown,
            Progress=BetaUpdateProgress.NoCheckYet,
            CancellationRequested=a.ClosingOrCancelled||!a.SessionUnchanged
        };
    }
    public static bool LocallyIdle(BetaUpdateRunSnapshot s)=>!s.CancellationRequested && s.UserOptedIn &&
        s.Bootstrap==BetaUpdateBootstrapState.Ready && s.AccountAndBridgeKnown &&
        s.VoiceParty==BetaUpdateActivity.Clear && s.CaptureOrRecording==BetaUpdateActivity.Clear &&
        s.AppOperation==BetaUpdateActivity.Clear && s.Maintenance==BetaUpdateActivity.Clear;
}

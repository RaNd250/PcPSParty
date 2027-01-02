// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class BetaUpdateCoordinatorTests
{
    private static readonly BetaUpdateRunSnapshot Ready = new()
    {
        Bootstrap = BetaUpdateBootstrapState.Ready, UserOptedIn = true, InstalledPathVerified = true,
        CurrentUserVerified = true, AccountAndBridgeKnown = true, VoiceParty = BetaUpdateActivity.Clear,
        CaptureOrRecording = BetaUpdateActivity.Clear, AppOperation = BetaUpdateActivity.Clear,
        Maintenance = BetaUpdateActivity.Clear, OtherClientSession = BetaUpdateActivity.Clear
    };
    private static readonly ProtectedBetaInstallState Protected = new("2027.1.12.0", 8, true, new(2, new string('e',64)));
    private const string Tag = "v2027.1.13.0-beta.7", Commit = "0123456789abcdef0123456789abcdef01234567";
    private static readonly UpdateAsset Asset = new("Squadock-2027.1.13.0-Windows-x64-UNSIGNED-BETA-Setup.exe",
        new Uri("https://github.com/RaNd250/squadock/releases/download/" + Tag + "/Squadock-2027.1.13.0-Windows-x64-UNSIGNED-BETA-Setup.exe"), 4);
    private static readonly StagedBetaRelease Candidate = new(new(Tag, 123, Commit, Asset),
        new(new Version(2027,1,13,0), 7, Tag, 123, 9, Commit, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), Asset, new string('a',64), new string('d',64), 2, new string('e',64)),
        new byte[] {1}, new byte[] {2}); // fake coordinator input only; real cryptography separately tested
    private sealed class Stage : IBetaUpdateCandidate
    {
        public Stream Content { get; } = new MemoryStream();
        public bool Disposed { get; private set; }
        public void Dispose() { Disposed = true; Content.Dispose(); }
    }
    private sealed class Lease : IBetaProtectedHandoffLease
    {
        public BetaHelperOutcome Outcome { get; set; } = BetaHelperOutcome.ProtectedReady;
        public bool Confirmed { get; private set; }
        public bool Committed { get; private set; }
        public int CommitCount { get; private set; }
        public bool Aborted { get; private set; }
        public bool Disposed { get; private set; }
        public bool ConfirmResult { get; set; } = true;
        public bool CommitResult { get; set; } = true;
        public Action? DuringCommit { get; set; }
        public Task<bool> ConfirmWaitForVoluntaryExitAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); Confirmed = ConfirmResult; return Task.FromResult(Confirmed); }
        public Task<bool> CommitExitIntentAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); CommitCount++; DuringCommit?.Invoke(); Committed = CommitResult; return Task.FromResult(Committed); }
        public Task AbortAsync(CancellationToken ct) { Aborted = true; return Task.CompletedTask; }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
    private sealed class Harness
    {
        public BetaUpdateRunSnapshot Snapshot = Ready;
        public int StageCount, DiscoveryCount, HandoffCount;
        public Stage? LastStage;
        public Lease Helper = new();
        public Func<Func<ProtectedBetaInstallState>,Stream,CancellationToken,Task<StagedBetaRelease?>>? Discovery;
        public Func<CancellationToken,Task<IBetaProtectedHandoffLease>>? Handoff;
        public BetaUpdateCoordinator Create() => new(() => Snapshot, () => Protected,
            () => { StageCount++; return LastStage = new Stage(); }, async (opted, state, stream, ct) =>
            {
                DiscoveryCount++; Assert.True(opted);
                if (Discovery is not null) return await Discovery(state,stream,ct);
                Assert.Equal(Protected,state()); await stream.WriteAsync(new byte[]{1,2,3,4},ct); stream.Position=0; Assert.Equal(Protected,state()); return Candidate;
            }, (release, stream, ct) =>
            {
                HandoffCount++; Assert.Equal(Candidate, release); Assert.Equal(4,stream.Length);
                return Handoff?.Invoke(ct) ?? Task.FromResult<IBetaProtectedHandoffLease>(Helper);
            });
    }
    [Theory]
    [InlineData("no-key",BetaCoordinatorResult.Unavailable)]
    [InlineData("opted-out",BetaCoordinatorResult.OptedOut)]
    [InlineData("active-voice",BetaCoordinatorResult.Deferred)]
    [InlineData("unknown-session",BetaCoordinatorResult.Deferred)]
    public async Task GateDoesNotCreateStorageOrRequestDiscovery(string gate, BetaCoordinatorResult result)
    {
        var h=new Harness(); h.Snapshot=gate switch
        {
            "no-key"=>Ready with { Bootstrap=BetaUpdateBootstrapState.MissingTrustedKey },
            "opted-out"=>Ready with { UserOptedIn=false },
            "active-voice"=>Ready with { VoiceParty=BetaUpdateActivity.Busy },
            _=>Ready with { OtherClientSession=BetaUpdateActivity.Unknown }
        };
        await using var coordinator=h.Create(); Assert.Equal(result,await coordinator.CheckAndStageWhenIdleAsync());
        Assert.Equal(0,h.StageCount); Assert.Equal(0,h.DiscoveryCount); Assert.Equal(0,h.HandoffCount);
    }
    [Fact]
    public async Task VerifiedCandidateNeedsUserFacingAuthorizationAndIndependentHelperAcknowledgement()
    {
        var h=new Harness(); await using var coordinator=h.Create();
        Assert.Equal(BetaCoordinatorResult.VerifiedCandidate,await coordinator.CheckAndStageWhenIdleAsync());
        Assert.Equal(BetaCoordinatorResult.AwaitingUserConsent,await coordinator.HandoffWhenIdleAsync(false)); Assert.Equal(0,h.HandoffCount);
        Assert.Equal(BetaCoordinatorResult.AwaitingExitIntent,await coordinator.HandoffWhenIdleAsync(true));
        Assert.True(h.Helper.Confirmed); Assert.False(h.Helper.Aborted); Assert.True(h.LastStage!.Disposed);
        Assert.Equal(BetaCoordinatorState.ProtectedReady,coordinator.State);
        Assert.False(h.Helper.Committed);
        Assert.Equal(BetaCoordinatorResult.AwaitingExitIntent,await coordinator.CompleteVoluntaryExitAsync(false));
        Assert.Equal(0,h.Helper.CommitCount);
        Assert.Equal(BetaCoordinatorResult.VoluntaryExitAllowed,await coordinator.CompleteVoluntaryExitAsync(true));
        Assert.True(h.Helper.Committed); Assert.Equal(1,h.Helper.CommitCount);
        Assert.Equal(BetaCoordinatorState.ExitIntentAccepted,coordinator.State);
        Assert.Equal(BetaCoordinatorResult.Failed,await coordinator.CompleteVoluntaryExitAsync(true));
        Assert.Equal(BetaCoordinatorResult.Failed,await coordinator.HandoffWhenIdleAsync(true)); Assert.Equal(1,h.HandoffCount);
    }
    [Fact]
    public async Task NoUpdateFoundDoesNotPollAgainInSameLifetime()
    {
        var h=new Harness {Discovery=(_,_,_)=>Task.FromResult<StagedBetaRelease?>(null)};
        await using var coordinator=h.Create();
        Assert.Equal(BetaCoordinatorResult.NoNewRelease,await coordinator.CheckAndStageWhenIdleAsync());
        Assert.Equal(BetaCoordinatorResult.NoNewRelease,await coordinator.CheckAndStageWhenIdleAsync());
        Assert.Equal(1,h.DiscoveryCount); Assert.True(h.LastStage!.Disposed);
    }
    [Fact]
    public async Task ActivityDuringDiscoveryCancelsAndDiscardsWithoutRetry()
    {
        var h=new Harness(); var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Discovery=async (_,_,ct)=>{entered.SetResult(); await Task.Delay(Timeout.Infinite,ct); return null;};
        await using var coordinator=h.Create(); var checking=coordinator.CheckAndStageWhenIdleAsync(); await entered.Task;
        Assert.Equal(BetaCoordinatorResult.Busy,await coordinator.CheckAndStageWhenIdleAsync());
        h.Snapshot=Ready with { VoiceParty=BetaUpdateActivity.Busy }; coordinator.ObserveActivityChanged();
        Assert.Equal(BetaCoordinatorResult.Cancelled,await checking); Assert.True(h.LastStage!.Disposed);
        h.Snapshot=Ready; Assert.Equal(BetaCoordinatorResult.Cancelled,await coordinator.CheckAndStageWhenIdleAsync()); Assert.Equal(1,h.DiscoveryCount);
    }
    [Fact]
    public async Task IdleIsRecheckedBeforeProtectedStateReadAndCandidateUse()
    {
        var h=new Harness(); h.Discovery=(state,_,_)=>{Assert.Equal(Protected,state()); h.Snapshot=Ready with { CaptureOrRecording=BetaUpdateActivity.Busy }; state(); return Task.FromResult<StagedBetaRelease?>(Candidate);};
        await using var coordinator=h.Create(); Assert.Equal(BetaCoordinatorResult.Cancelled,await coordinator.CheckAndStageWhenIdleAsync());
        Assert.True(h.LastStage!.Disposed); Assert.Equal(0,h.HandoffCount);
    }
    [Theory]
    [InlineData(BetaHelperOutcome.UacDenied,BetaCoordinatorResult.Cancelled)]
    [InlineData(BetaHelperOutcome.Rejected,BetaCoordinatorResult.Failed)]
    [InlineData(BetaHelperOutcome.Unconfirmed,BetaCoordinatorResult.Failed)]
    public async Task HelperFailureOrDenialDiscardsAndNeverRetries(BetaHelperOutcome outcome,BetaCoordinatorResult expected)
    {
        var h=new Harness(); h.Helper.Outcome=outcome; await using var coordinator=h.Create();
        await coordinator.CheckAndStageWhenIdleAsync(); Assert.Equal(expected,await coordinator.HandoffWhenIdleAsync(true));
        Assert.True(h.LastStage!.Disposed); Assert.True(h.Helper.Aborted); Assert.False(h.Helper.Confirmed);
        Assert.Equal(BetaCoordinatorResult.Failed,await coordinator.HandoffWhenIdleAsync(true)); Assert.Equal(1,h.HandoffCount);
    }
    [Fact]
    public async Task PartyStartsWhileUacOpenAbortsProtectedLeaseWithoutExitConfirmation()
    {
        var h=new Harness(); h.Handoff=_=>{h.Snapshot=Ready with { VoiceParty=BetaUpdateActivity.Busy }; return Task.FromResult<IBetaProtectedHandoffLease>(h.Helper);};
        await using var coordinator=h.Create(); await coordinator.CheckAndStageWhenIdleAsync();
        Assert.Equal(BetaCoordinatorResult.Cancelled,await coordinator.HandoffWhenIdleAsync(true)); Assert.True(h.Helper.Aborted); Assert.False(h.Helper.Confirmed);
    }
    [Fact]
    public async Task RevocationAfterConfirmationBeforeActualExitAbortsLease()
    {
        var h=new Harness(); await using var coordinator=h.Create(); await coordinator.CheckAndStageWhenIdleAsync();
        Assert.Equal(BetaCoordinatorResult.AwaitingExitIntent,await coordinator.HandoffWhenIdleAsync(true));
        h.Snapshot=Ready with { AppOperation=BetaUpdateActivity.Busy }; await coordinator.RevokeIfNoLongerIdleAsync();
        Assert.True(h.Helper.Aborted); Assert.Equal(BetaCoordinatorState.Cancelled,coordinator.State);
    }
    [Fact]
    public async Task DisposalBeforeExplicitFinalIntentAbortsInsteadOfCommitting()
    {
        var h=new Harness(); var coordinator=h.Create();
        await coordinator.CheckAndStageWhenIdleAsync(); await coordinator.HandoffWhenIdleAsync(true);
        await coordinator.DisposeAsync();
        Assert.True(h.Helper.Aborted); Assert.True(h.Helper.Disposed);
        Assert.Equal(0,h.Helper.CommitCount);
    }
    [Fact]
    public async Task FinalIntentDenialOrActivityRaceAbortsWithoutExitPermission()
    {
        foreach(bool race in new[]{false,true})
        {
            var h=new Harness(); await using var coordinator=h.Create();
            await coordinator.CheckAndStageWhenIdleAsync(); await coordinator.HandoffWhenIdleAsync(true);
            h.Helper.CommitResult=race;
            if(race) h.Helper.DuringCommit=()=>h.Snapshot=Ready with { VoiceParty=BetaUpdateActivity.Busy };
            Assert.Equal(BetaCoordinatorResult.Cancelled,await coordinator.CompleteVoluntaryExitAsync(true));
            Assert.True(h.Helper.Aborted); Assert.Equal(1,h.Helper.CommitCount);
            Assert.Equal(BetaCoordinatorResult.Failed,await coordinator.CompleteVoluntaryExitAsync(true));
        }
    }
    [Fact]
    public async Task RevocationAfterExplicitFinalAcceptanceStillAborts()
    {
        var h=new Harness(); await using var coordinator=h.Create();
        await coordinator.CheckAndStageWhenIdleAsync(); await coordinator.HandoffWhenIdleAsync(true);
        Assert.Equal(BetaCoordinatorResult.VoluntaryExitAllowed,await coordinator.CompleteVoluntaryExitAsync(true));
        h.Snapshot=Ready with { CaptureOrRecording=BetaUpdateActivity.Unknown };
        await coordinator.RevokeIfNoLongerIdleAsync(); Assert.True(h.Helper.Aborted);
        Assert.Equal(BetaCoordinatorState.Cancelled,coordinator.State);
    }
    [Fact]
    public async Task DisposeAfterExplicitFinalAcceptanceOnlyClosesIfStillIdle()
    {
        foreach(bool stillIdle in new[]{true,false})
        {
            var h=new Harness(); var coordinator=h.Create();
            await coordinator.CheckAndStageWhenIdleAsync(); await coordinator.HandoffWhenIdleAsync(true);
            Assert.Equal(BetaCoordinatorResult.VoluntaryExitAllowed,await coordinator.CompleteVoluntaryExitAsync(true));
            if(!stillIdle) h.Snapshot=Ready with { OtherClientSession=BetaUpdateActivity.Busy };
            await coordinator.DisposeAsync(); Assert.Equal(!stillIdle,h.Helper.Aborted); Assert.True(h.Helper.Disposed);
            Assert.Equal(1,h.Helper.CommitCount);
        }
    }

}

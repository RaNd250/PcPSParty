// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class BetaInstallJournalTests
{
    private static readonly Guid InstallId = Guid.NewGuid(), TxId = Guid.NewGuid();
    private const string UserSid = "S-1-5-21-1-2-3-1001";
    private static string Hex(char ch, int count = 64) => new(ch, count);
    private static JournalArtifact Artifact(int version, long serial, char hash) => new($"2027.1.{version}.0", $"v2027.1.{version}.0-beta.{serial}",
        serial, serial, Hex('a', 40), 100, Hex(hash), Hex('b'), Hex('c'), Hex('d'),2,Hex('e'));
    private static readonly JournalArtifact Prior = Artifact(11, 23, '1'), Target = Artifact(12, 24, '2');
    private static BetaJournalState Initial(string? key = null, JournalArtifact? prior = null) => BetaInstallJournal.Initialize(InstallId, UserSid, key ?? Hex('e'), prior ?? Prior);
    private static JournalAuthorization Auth(BetaJournalState state, bool owned = false) => new(state.Revision, InstallId, UserSid, state.PinnedKeySha256,
        true, true, true, true, true, owned ? JournalMaintenance.OwnedByTransaction : JournalMaintenance.None, owned ? state.Transaction!.Id : null, new BetaHelperIdentity(state.HelperProtocol,state.HelperClosureSha256));
    private static JournalObservation Observed(JournalArtifact artifact) => new(InstallId, artifact, true, true);
    private static BetaJournalState Enrolled(BetaJournalState? initial = null)
    {
        var state = initial ?? Initial(); return BetaInstallJournal.SetOptIn(state, Auth(state), true);
    }
    private static BetaJournalState Staged(BetaJournalState? enrolled = null, JournalArtifact? target = null)
    {
        var state = enrolled ?? Enrolled(); return BetaInstallJournal.Stage(state, Auth(state), Observed(state.Current), target ?? Target, TxId);
    }
    private static BetaJournalState Installing(BetaJournalState? staged = null)
    {
        var state = staged ?? Staged(); return BetaInstallJournal.BeginInstall(state, Auth(state, true), Observed(state.Current), state.Transaction!.Target);
    }

    [Fact]
    public void NormalInstallBurnsSerialBeforeWorkAndCommitsOnlyAfterFreshHealthyClosure()
    {
        var state = Initial(); Assert.False(state.OptedIn);
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.Stage(state, Auth(state), Observed(Prior), Target, TxId));
        state = Enrolled(state); state = Staged(state);
        Assert.Equal(Prior, state.Current); Assert.Equal(24, state.SerialFloor); Assert.Equal(BetaJournalPhase.Staged, state.Transaction!.Phase);
        var stale = Auth(state, true); state = Installing(state);
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.MarkInstalledVerified(state, stale, Observed(Target)));
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.MarkInstalledVerified(state, Auth(state, true), Observed(Target) with { Healthy = false }));
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.MarkInstalledVerified(state, Auth(state, true), Observed(Prior)));
        state = BetaInstallJournal.MarkInstalledVerified(state, Auth(state, true), Observed(Target));
        Assert.Equal(Prior, state.Current); // health phase not yet final
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.FinalizeInstalled(state, Auth(state, true), Observed(Target) with { EntireClosureVerified = false }));
        state = BetaInstallJournal.FinalizeInstalled(state, Auth(state, true), Observed(Target));
        Assert.Equal(Target, state.Current); Assert.Equal(Prior, state.HistoricalPrevious); Assert.Null(state.Transaction); Assert.Equal(24, state.SerialFloor);
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.Stage(state, Auth(state), Observed(Target), Prior, Guid.NewGuid()));
    }

    [Theory]
    [InlineData("wrong-user")]
    [InlineData("wrong-install")]
    [InlineData("wrong-key")]
    [InlineData("stale-revision")]
    [InlineData("unverified-token")]
    [InlineData("no-uac")]
    [InlineData("not-elevated")]
    [InlineData("client-active")]
    [InlineData("voice-active")]
    [InlineData("foreign-maintenance")]
    public void NeverStagesWithoutExactOwnerProofAndIdleGate(string condition)
    {
        var state = Enrolled(); var auth = Auth(state);
        auth = condition switch
        {
            "wrong-user" => auth with { UserSid = UserSid + "1" }, "wrong-install" => auth with { InstallId = Guid.NewGuid() },
            "wrong-key" => auth with { PinnedKeySha256 = Hex('f') }, "stale-revision" => auth with { ExpectedRevision = state.Revision - 1 },
            "unverified-token" => auth with { VerifiedSameNormalUser = false }, "no-uac" => auth with { ExplicitUacApproved = false },
            "not-elevated" => auth with { ElevatedTrustedHelper = false }, "client-active" => auth with { AllClientsStopped = false },
            "voice-active" => auth with { PartyInactive = false }, _ => auth with { Maintenance = JournalMaintenance.ForeignOrUnknown }
        };
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.Stage(state, auth, Observed(Prior), Target, TxId));
        Assert.Null(state.Transaction); Assert.Equal(23, state.SerialFloor);
    }

    [Fact]
    public void OrdinaryTransitionsCannotRotateHelperPinOrProtocol()
    {
        var state=Enrolled();
        Assert.Throws<InvalidOperationException>(()=>BetaInstallJournal.Stage(state,Auth(state) with { IndependentlyVerifiedHelperIdentity=new BetaHelperIdentity(2,Hex('f')) },Observed(Prior),Target,TxId));
        Assert.Throws<InvalidOperationException>(()=>BetaInstallJournal.Stage(state,Auth(state),Observed(Prior),Target with { HelperClosureSha256=Hex('f') },TxId));
        Assert.Throws<InvalidDataException>(()=>BetaInstallJournal.Stage(state,Auth(state),Observed(Prior),Target with { HelperProtocol=3 },TxId));
        var frame=BetaJournalCodec.EncodeInitial(Initial()); var head=BetaJournalCodec.ProposedFrameSha256(frame);
        var initial=Initial(); // same fixed install identity; normal writer cannot mutate enrolled helper
        Assert.Throws<InvalidDataException>(()=>BetaJournalCodec.EncodeSuccessor(new(initial,head),initial with { Revision=1,OptedIn=true,HelperClosureSha256=Hex('f'),Current=initial.Current with { HelperClosureSha256=Hex('f') } }));
        state=Installing(Staged(state));
        Assert.Throws<InvalidOperationException>(()=>BetaInstallJournal.BeginRecovery(state,Auth(state,true),InstallId,Prior with { HelperClosureSha256=Hex('f') }));
        Assert.Equal(2,state.HelperProtocol);Assert.Equal(Hex('e'),state.HelperClosureSha256);
    }

    [Fact]
    public void AbandonmentNeverReleasesBurnedSerialAndOnlyExactPendingTargetResumes()
    {
        var state = Staged();
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.BeginInstall(state, Auth(state), Observed(Prior), Target));
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.BeginInstall(state, Auth(state, true) with { MaintenanceTransactionId = Guid.NewGuid() }, Observed(Prior), Target));
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.BeginInstall(state, Auth(state, true), Observed(Prior), Target with { ManifestSha256 = Hex('a') }));
        state = BetaInstallJournal.AbandonStaged(state, Auth(state), Observed(Prior));
        Assert.Equal(24, state.SerialFloor); Assert.Null(state.Transaction);
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.Stage(state, Auth(state), Observed(Prior), Target, Guid.NewGuid()));
        Assert.Equal(25, BetaInstallJournal.Stage(state, Auth(state), Observed(Prior), Artifact(13, 25, '3'), Guid.NewGuid()).SerialFloor);
    }

    [Fact]
    public void InterruptedInstallOnlyPermitsExactRecordedRecoveryAndRetainsBurnedFloor()
    {
        var state = Installing();
        Assert.Equal(JournalRestartDisposition.InspectInterruptedInstall, BetaInstallJournal.InspectRestart(state, InstallId));
        Assert.Equal(JournalRestartDisposition.Blocked, BetaInstallJournal.InspectRestart(state, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.BeginRecovery(state, Auth(state, true), InstallId, Prior with { InstallerSha256 = Hex('9') }));
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.BeginRecovery(state, Auth(state, true) with { PartyInactive = false }, InstallId, Prior));
        state = BetaInstallJournal.BeginRecovery(state, Auth(state, true), InstallId, Prior);
        Assert.Equal(JournalRestartDisposition.AwaitExplicitRecovery, BetaInstallJournal.InspectRestart(state, InstallId));
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.MarkRecoveryVerified(state, Auth(state, true), Observed(Target)));
        state = BetaInstallJournal.MarkRecoveryVerified(state, Auth(state, true), Observed(Prior));
        Assert.Equal(JournalRestartDisposition.AwaitFinalizeRecovery, BetaInstallJournal.InspectRestart(state, InstallId));
        state = BetaInstallJournal.FinalizeRecovery(state, Auth(state, true), Observed(Prior));
        Assert.Equal(Prior, state.Current); Assert.Equal(24, state.SerialFloor); Assert.Null(state.Transaction);
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.Stage(state, Auth(state), Observed(Prior), Target, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.BeginRecovery(state, Auth(state), InstallId, Prior));
    }

    private sealed class FixtureJournal
    {
        private readonly List<ReadOnlyMemory<byte>> _frames = [];
        private long _anchor;
        private string _head;
        internal FixtureJournal(BetaJournalState initial)
        {
            byte[] frame = BetaJournalCodec.EncodeInitial(initial); _frames.Add(frame); _head = BetaJournalCodec.ProposedFrameSha256(frame);
        }
        internal BetaJournalReadResult Read() => BetaJournalCodec.ReadChain(_frames, _anchor, _head);
        internal void Append(BetaJournalState next, string? simulatedCrash = null)
        {
            if (simulatedCrash == "disk-full") throw new IOException("Fixture disk full before append.");
            byte[] frame = BetaJournalCodec.EncodeSuccessor(Read(), next);
            _frames.Add(simulatedCrash == "torn" ? frame[..(frame.Length / 2)] : frame);
            if (simulatedCrash is "before-anchor" or "torn") return;
            _anchor = next.Revision; _head = BetaJournalCodec.ProposedFrameSha256(frame);
        }
        internal void RemoveTail() => _frames.RemoveAt(_frames.Count - 1);
        internal void DuplicateTail() => _frames.Add(_frames[^1]);
    }

    [Fact]
    public void ProtectedChainRoundtripsAndRejectsRemovedOrDuplicatedTail()
    {
        var journal = new FixtureJournal(Initial());
        journal.Append(Enrolled(journal.Read().State)); journal.Append(Staged(journal.Read().State)); journal.Append(Installing(journal.Read().State));
        Assert.Equal(BetaJournalPhase.Installing, journal.Read().State.Transaction!.Phase);
        journal.DuplicateTail(); Assert.Throws<InvalidDataException>(() => journal.Read());
        journal.RemoveTail(); Assert.Equal(24, journal.Read().State.SerialFloor);
        journal.RemoveTail(); Assert.Throws<InvalidDataException>(() => journal.Read()); // cannot replay a lower prefix
    }

    [Theory]
    [InlineData("torn")]
    [InlineData("before-anchor")]
    public void CrashBeforeDurableMatchingAnchorFailsClosed(string condition)
    {
        var journal = new FixtureJournal(Initial()); journal.Append(Enrolled(journal.Read().State));
        var next = Staged(journal.Read().State);
        journal.Append(next, condition);
        Assert.Throws<InvalidDataException>(() => journal.Read()); // no fallback to prior serial
    }

    [Fact]
    public void DiskFullBeforeAppendDoesNotAuthorizeInstall()
    {
        var journal = new FixtureJournal(Initial()); journal.Append(Enrolled(journal.Read().State));
        Assert.Throws<IOException>(() => journal.Append(Staged(journal.Read().State), "disk-full"));
        Assert.Null(journal.Read().State.Transaction); Assert.Equal(23, journal.Read().State.SerialFloor);
        var state = journal.Read().State;
        Assert.Throws<InvalidOperationException>(() => BetaInstallJournal.BeginInstall(state, Auth(state), Observed(Prior), Target));
    }

    [Fact]
    public void WrongAnchorAndNoncanonicalCorruptedFrameRefuseWithoutRepair()
    {
        byte[] frame = BetaJournalCodec.EncodeInitial(Initial()); string digest = BetaJournalCodec.ProposedFrameSha256(frame);
        Assert.Throws<InvalidDataException>(() => BetaJournalCodec.ReadChain([frame], 0, Hex('0')));
        Assert.Throws<InvalidDataException>(() => BetaJournalCodec.ReadChain([new byte[] { 1, 2, 3 }], 0, digest));
        Assert.Throws<InvalidDataException>(() => BetaJournalCodec.ProposedFrameSha256(frame.Append((byte)' ').ToArray()));
        var state = Initial();
        Assert.Throws<InvalidDataException>(() => BetaJournalCodec.EncodeSuccessor(new(state, digest), state with { Revision = 1, SerialFloor = 20 }));
    }

    private sealed class CommitFixture : IProtectedBetaJournalStore
    {
        private readonly List<ReadOnlyMemory<byte>> _frames = [];
        private long _revision;
        private string _head;
        internal string? Fault;
        internal CommitFixture(BetaJournalState state)
        {
            byte[] frame = BetaJournalCodec.EncodeInitial(state); _frames.Add(frame); _head = BetaJournalCodec.ProposedFrameSha256(frame);
        }
        public ProtectedJournalSnapshot Read() => new(_frames.ToArray(), _revision, _head);
        public bool TryAppendAndAdvanceAnchor(long expectedRevision, string expectedHeadSha256, ReadOnlyMemory<byte> exactFrame,
            long newRevision, string newHeadSha256)
        {
            if (_revision != expectedRevision || _head != expectedHeadSha256 || Fault == "disk-full") return false;
            if (Fault == "false-success") return true;
            _frames.Add(Fault == "torn" ? exactFrame[..(exactFrame.Length / 2)] : exactFrame.ToArray());
            if (Fault == "before-anchor") return false;
            _revision = newRevision; _head = newHeadSha256; return true;
        }
    }

    [Theory]
    [InlineData("disk-full")]
    [InlineData("false-success")]
    [InlineData("torn")]
    [InlineData("before-anchor")]
    public void CommitGateNeverReturnsAuthorizationAfterFaultyPersistence(string condition)
    {
        var store = new CommitFixture(Initial());
        var current = BetaJournalCommit.Read(store);
        var enrolled = BetaJournalCommit.Commit(store, current, Enrolled(current.State));
        store.Fault = condition;
        if (condition is "false-success" or "torn") Assert.Throws<InvalidDataException>(() => BetaJournalCommit.Commit(store, enrolled, Staged(enrolled.State)));
        else Assert.Throws<IOException>(() => BetaJournalCommit.Commit(store, enrolled, Staged(enrolled.State)));
        // If the write may have begun, no older valid prefix can be used.
        if (condition is "torn" or "before-anchor") Assert.Throws<InvalidDataException>(() => BetaJournalCommit.Read(store));
        else Assert.Null(BetaJournalCommit.Read(store).State.Transaction);
    }

    [Fact]
    public void CommitGateRejectsStaleExpectedHeadAndReturnsExactConfirmedSuccessor()
    {
        var store = new CommitFixture(Initial()); var initial = BetaJournalCommit.Read(store);
        var enrolled = BetaJournalCommit.Commit(store, initial, Enrolled(initial.State));
        Assert.Throws<InvalidOperationException>(() => BetaJournalCommit.Commit(store, initial, Enrolled(initial.State)));
        var staged = Staged(enrolled.State); var committed = BetaJournalCommit.Commit(store, enrolled, staged);
        Assert.Equal(staged, committed.State); Assert.Equal(24, committed.State.SerialFloor);
    }

    private static byte[] Manifest(string version, long serial, byte[] installer, DateTimeOffset issued, DateTimeOffset expires)
    {
        string tag = $"v{version}-beta.{serial}", asset = $"Squadock-{version}-Windows-x64-UNSIGNED-BETA-Setup.exe";
        return JsonSerializer.SerializeToUtf8Bytes(new { schema = 2, repository = GitHubUpdate.Repository, channel = "beta", platform = "windows", architecture = "x64", version,
            tag, release_id = serial, serial, source_commit = Hex('a', 40), issued_utc = issued.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), expires_utc = expires.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            asset, url = $"https://github.com/{GitHubUpdate.Repository}/releases/download/{tag}/{asset}", size = installer.Length, sha256 = JournalArtifact.Digest(installer), payload_closure_sha256 = Hex('d'),helper_protocol=2,helper_bundle_sha256=Hex('e') });
    }
    private static BetaReleaseIdentity Expected(string version, long serial, byte[] installer)
    {
        string tag = $"v{version}-beta.{serial}", asset = $"Squadock-{version}-Windows-x64-UNSIGNED-BETA-Setup.exe";
        return new(tag, serial, Hex('a', 40), new(asset, new Uri($"https://github.com/{GitHubUpdate.Repository}/releases/download/{tag}/{asset}"), installer.Length));
    }

    [Fact]
    public void BurnedPendingSerialReverificationAcceptsOnlyExactPinnedFreshPackage()
    {
        using var key = RSA.Create(3072); byte[] spki = key.ExportSubjectPublicKeyInfo();
        byte[] installer = [3, 5]; DateTimeOffset now = DateTimeOffset.UtcNow;
        byte[] manifest = Manifest(Target.Version, Target.Serial, installer, now.AddMinutes(-2), now.AddHours(1));
        byte[] signature = key.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        var release = Expected(Target.Version, Target.Serial, installer);
        using var verifier = new SignedBetaUpdate(spki,new BetaHelperIdentity(2,Hex('e')));
        var verified = verifier.Verify(manifest, signature, release, Prior.Version, Prior.Serial);
        var target = JournalArtifact.FromVerified(verified, manifest, signature, Hex('d'));
        Assert.Equal(target, JournalArtifact.FromVerifiedManifest(verified, manifest, signature));
        Assert.Throws<CryptographicException>(() => JournalArtifact.FromVerified(verified, manifest, signature, Hex('f')));
        var state = Staged(Enrolled(Initial(JournalArtifact.Digest(spki))), target);
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, signature, release, Prior.Version, state.SerialFloor));
        Assert.Equal(target, BetaJournalPackageVerification.ReverifyPendingTarget(state, spki, manifest, signature, release, Hex('d')));
        Assert.Throws<CryptographicException>(() => BetaJournalPackageVerification.ReverifyPendingTarget(state, spki, manifest, signature, release, Hex('f')));
        using var wrong = RSA.Create(3072);
        Assert.Throws<CryptographicException>(() => BetaJournalPackageVerification.ReverifyPendingTarget(state, wrong.ExportSubjectPublicKeyInfo(), manifest, signature, release, Hex('d')));
    }

    [Fact]
    public async Task HistoricalRecoveryAuthenticatesOnlyRecordedOriginalBytesAndHashEvenAfterExpiry()
    {
        using var key = RSA.Create(3072); byte[] spki = key.ExportSubjectPublicKeyInfo(); byte[] installer = [7, 9];
        DateTimeOffset now = DateTimeOffset.UtcNow;
        byte[] manifest = Manifest(Prior.Version, Prior.Serial, installer, now.AddDays(-3), now.AddDays(-2));
        byte[] signature = key.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        // Simulates protected metadata recorded while the manifest was current;
        // no general verifier accepts this expired release today.
        var prior = Prior with { InstallerSize = installer.Length, InstallerSha256 = JournalArtifact.Digest(installer),
            ManifestSha256 = JournalArtifact.Digest(manifest), SignatureSha256 = JournalArtifact.Digest(signature) };
        var state = Installing(Staged(Enrolled(Initial(JournalArtifact.Digest(spki), prior))));
        using var verifier = new SignedBetaUpdate(spki,new BetaHelperIdentity(2,Hex('e')));
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, signature, Expected(prior.Version, prior.Serial, installer), "2027.1.10.0", 22));
        var idle=Enrolled(Initial(JournalArtifact.Digest(spki),prior));
        using var retained=new MemoryStream(installer);
        Assert.Equal(prior,await BetaJournalPackageVerification.VerifyRetainedPreviousAsync(idle,spki,manifest,signature,retained));
        retained.Position=0;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>BetaJournalPackageVerification.VerifyRecordedRecoveryAsync(idle,spki,manifest,signature,retained));
        retained.Position=0;
        await Assert.ThrowsAsync<CryptographicException>(()=>BetaJournalPackageVerification.VerifyRetainedPreviousAsync(idle,spki,manifest.Append((byte)0).ToArray(),signature,retained));
        using var recovery = new MemoryStream(installer);
        Assert.Equal(prior, await BetaJournalPackageVerification.VerifyRecordedRecoveryAsync(state, spki, manifest, signature, recovery));
        using var tampered = new MemoryStream([7, 8]);
        await Assert.ThrowsAsync<CryptographicException>(() => BetaJournalPackageVerification.VerifyRecordedRecoveryAsync(state, spki, manifest, signature, tampered));
        using var different = new MemoryStream(installer);
        byte[] resigned = key.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        await Assert.ThrowsAsync<CryptographicException>(() => BetaJournalPackageVerification.VerifyRecordedRecoveryAsync(state, spki, manifest, resigned, different));
    }
    [Fact]
    public void SeparateOwnerConsentChangesOnlyProtectedPreferenceWithoutInstallAuthority()
    {
        var state=Initial();
        var consent=new JournalConsentAuthorization(state.Revision,state.InstallId,state.AuthorizedUserSid,state.PinnedKeySha256,new(state.HelperProtocol,state.HelperClosureSha256),true,true,true,true,true);
        var enabled=BetaInstallJournal.SetOptInFromConfirmedOwner(state,consent,true);
        Assert.True(enabled.OptedIn);Assert.Equal(state.Revision+1,enabled.Revision);Assert.Equal(state.SerialFloor,enabled.SerialFloor);Assert.Equal(state.Current,enabled.Current);Assert.Null(enabled.Transaction);
        Assert.Throws<InvalidOperationException>(()=>BetaInstallJournal.SetOptInFromConfirmedOwner(state,consent with {ExplicitUacAndLocalConfirmation=false},true));
        Assert.Throws<InvalidOperationException>(()=>BetaInstallJournal.SetOptInFromConfirmedOwner(state,consent with {ConfirmedOptIn=false},true));
        Assert.Throws<InvalidOperationException>(()=>BetaInstallJournal.SetOptInFromConfirmedOwner(state,consent with {UserSid=state.AuthorizedUserSid+"1"},true));
        Assert.Throws<InvalidOperationException>(()=>BetaInstallJournal.SetOptInFromConfirmedOwner(state,consent with {NoMaintenance=false},true));
        var staged=Staged(enabled);Assert.Throws<InvalidOperationException>(()=>BetaInstallJournal.SetOptInFromConfirmedOwner(staged,consent with {ExpectedRevision=staged.Revision,ConfirmedOptIn=false},false));
        var disabled=BetaInstallJournal.SetOptInFromConfirmedOwner(enabled,consent with {ExpectedRevision=enabled.Revision,ConfirmedOptIn=false},false);
        Assert.False(disabled.OptedIn);Assert.Equal(state.Current,disabled.Current);Assert.Equal(state.SerialFloor,disabled.SerialFloor);Assert.Null(disabled.Transaction);
    }
}

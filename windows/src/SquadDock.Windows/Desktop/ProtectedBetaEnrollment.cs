// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Trusted manual bootstrap host input; never deserialize from IPC.
/// Compiled key/source/version, release verification, owner consent and the
/// already-captured normal owner token must come from the reviewed interactive
/// bootstrap host. The helper member provider returns bytes, never paths.</summary>
internal sealed record ManualBetaEnrollmentInputs(Guid InstallId,string OwnerSid,uint SessionId,
    string CompiledVersion,string CompiledSourceCommit,ReadOnlyMemory<byte> PinnedSpki,
    BetaHelperIdentity HelperIdentity,ReadOnlyMemory<byte> HelperInventory,BetaReleaseIdentity CurrentRelease,
    ReadOnlyMemory<byte> Manifest,ReadOnlyMemory<byte> Signature,Stream ExactInstaller);

/// <summary>Unwired concrete first-enrollment and explicit helper cleanup ports.
/// A protected interactive bootstrap entry point, compiled release key and
/// independently verified owner/UAC/immutable release are still prerequisites.
/// No ordinary app installer, dispatch, recovery, key rotation or auto-repair.</summary>
internal static class ProtectedBetaEnrollment
{
    /// <summary>First manually reviewed bootstrap installer phase: fixed
    /// helper bundle only. No journal/anchor/retained package/consent is created.
    /// The caller must be a separately verified manual bootstrap installer
    /// (not an ordinary app installer or an untrusted external elevated process).
    /// The second phase independently verifies the installed helper image and
    /// closure from its actual authenticated elevated process before enrolling.</summary>
    internal static async Task InstallReviewedHelperAsync(ManualBetaEnrollmentInputs inputs,
        Func<HelperLifecycleAuthority> observeOwner,Func<BetaBootstrapEnrollmentAuthorization> observeBootstrap,
        BetaPipeProcessProof.NormalHealthToken normalHealth,Func<string,Stream> openExactHelperMember,
        CancellationToken ct=default)
    {
        if(inputs.InstallId==Guid.Empty||!ProtectedBetaJournalAnchor.EligibleReaderSid(inputs.OwnerSid)||
            !inputs.HelperIdentity.IsValid||inputs.PinnedSpki.Length is <1 or >2048||
            inputs.Manifest.Length is <1 or >SignedBetaUpdate.MaxManifestBytes||
            inputs.Signature.Length is <1 or >SignedBetaUpdate.MaxSignatureBytes||
            inputs.HelperInventory.Length is <1 or >ManagedPayloadInventory.MaxBytes)
            throw new InvalidDataException("Invalid bounded bootstrap identity.");
        byte[] pin=inputs.PinnedSpki.ToArray(),manifest=inputs.Manifest.ToArray(),signature=inputs.Signature.ToArray(),inventory=inputs.HelperInventory.ToArray();
        string fingerprint=Convert.ToHexString(SHA256.HashData(pin)).ToLowerInvariant();
        using var verifier=new SignedBetaUpdate(pin,inputs.HelperIdentity);
        var members=ManagedPayloadInventory.ParseVerified(inventory,inputs.HelperIdentity.ClosureSha256,ManagedInventoryKind.Helper);
        await using var maintenance=ManualMaintenance.Acquire(inputs.InstallId,inputs.OwnerSid,inputs.SessionId,normalHealth,observeOwner);
        using var paths=NativePaths.Open();
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var software=machine.OpenSubKey("SOFTWARE",writable:false)??throw new IOException("Protected SOFTWARE unavailable.");
        BetaBootstrapEnrollmentAuthorization RequireBootstrap()
        {
            maintenance.RequireIdle(); paths.Verify();
            RequireAbsent(paths,software,allowExactHelper:false);
            // Positive native absence is owned by this adapter, not an
            // assertion the separately reviewed bootstrap host must supply.
            // That host still must prove its reviewed actual installer identity.
            var auth=observeBootstrap() with { ProtectedJournalAbsent=true };
            RequireBootstrapAuthority(auth,fingerprint,inputs.HelperIdentity);
            return auth;
        }
        var verified=await verifier.VerifyBootstrapAsync(manifest,signature,inputs.CurrentRelease,inputs.CompiledVersion,
            inputs.CompiledSourceCommit,RequireBootstrap,inputs.ExactInstaller,ct).ConfigureAwait(false);
        var baseline=JournalArtifact.FromVerifiedManifest(verified,manifest,signature);
        using var app=ProtectedInstalledClosure.Probe(inputs.InstallId,baseline,baseline.PayloadClosureSha256,ct);
        var candidate=new HelperLifecycleCandidate(baseline,fingerprint,true,true,inventory);
        var plan=HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualBootstrap,null,maintenance.Observe(),
            new HelperOwnershipObservation(false,true,ReadOnlyMemory<byte>.Empty,[],[]),candidate);
        if(plan.Outcome!=HelperLifecycleOutcome.InstallPlan) throw new UnauthorizedAccessException("Initial helper lifecycle refused.");
        VerifyReviewedBuildInfo(members,inputs.HelperIdentity,openExactHelperMember);
        _=RequireBootstrap();
        // Positive helper absence + exact signed members. Partial residue fails
        // closed; this phase cannot publish any enrollment or consent.
        using var helperTree=CreateHelper(paths,inputs.OwnerSid,inputs.HelperIdentity,members,inventory,openExactHelperMember,maintenance,ct);
        using var helperClosure=ProtectedHelperClosure.Probe(inputs.HelperIdentity.ClosureSha256,inputs.HelperIdentity.Protocol,ct);
        if(!helperClosure.Identity.ExecutionEnabledClaim)
            throw new InvalidOperationException("Reviewed helper declares execution disabled.");
        helperTree.Verify();maintenance.RequireIdle();
        RequireAbsent(paths,software,allowExactHelper:true);
    }

    internal static async Task<BetaJournalReadResult> CreateNewAsync(ManualBetaEnrollmentInputs inputs,
        Func<HelperLifecycleAuthority> observeOwner,Func<BetaBootstrapEnrollmentAuthorization> observeBootstrap,
        BetaPipeProcessProof.NormalHealthToken normalHealth,CancellationToken ct=default)
    {
        if(inputs.InstallId==Guid.Empty||!ProtectedBetaJournalAnchor.EligibleReaderSid(inputs.OwnerSid)||
            !inputs.HelperIdentity.IsValid||inputs.PinnedSpki.Length is <1 or >2048||
            inputs.Manifest.Length is <1 or >SignedBetaUpdate.MaxManifestBytes||
            inputs.Signature.Length is <1 or >SignedBetaUpdate.MaxSignatureBytes||
            inputs.HelperInventory.Length is <1 or >ManagedPayloadInventory.MaxBytes)
            throw new InvalidDataException("Invalid bounded bootstrap identity.");
        byte[] pin=inputs.PinnedSpki.ToArray(),manifest=inputs.Manifest.ToArray(),signature=inputs.Signature.ToArray(),inventory=inputs.HelperInventory.ToArray();
        string fingerprint=Convert.ToHexString(SHA256.HashData(pin)).ToLowerInvariant();
        using var verifier=new SignedBetaUpdate(pin,inputs.HelperIdentity);
        _=ManagedPayloadInventory.ParseVerified(inventory,inputs.HelperIdentity.ClosureSha256,ManagedInventoryKind.Helper);
        // The second phase runs only from the actual installed protected helper
        // process. No caller path/PID can grant the helper process exception.
        var elevatedHelper=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.ElevatedInteractiveAdministrator);
        ManualMaintenance maintenance;
        try{maintenance=ManualMaintenance.Acquire(inputs.InstallId,inputs.OwnerSid,inputs.SessionId,normalHealth,observeOwner,elevatedHelper);}
        catch{elevatedHelper.Dispose();throw;}
        try
        {
            using var paths=NativePaths.Open();
            using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            using var software=machine.OpenSubKey("SOFTWARE",writable:true)??throw new IOException("Protected SOFTWARE unavailable.");
            void RequireAbsent()
            {
                maintenance.RequireIdle();paths.Verify();ProtectedBetaEnrollment.RequireAbsent(paths,software,allowExactHelper:true);
            }
            RequireAbsent();
            string helperRoot=Path.Combine(paths.ProgramFiles,HelperPayloadProbePolicy.DirectoryName);
            using var helperTree=HelperTree.OpenExisting(paths,helperRoot,inputs.OwnerSid,inputs.HelperIdentity.ClosureSha256,ct);
            using var helperClosure=ProtectedHelperClosure.Probe(inputs.HelperIdentity.ClosureSha256,inputs.HelperIdentity.Protocol,ct);
            if(!helperClosure.Identity.ExecutionEnabledClaim||!inventory.AsSpan().SequenceEqual(helperTree.Observation.ExactInventoryBytes.Span))
                throw new UnauthorizedAccessException("Exact reviewed installed helper capability/closure unavailable.");
            BetaBootstrapEnrollmentAuthorization RequireBootstrap()
            {
                // RequireAbsent includes renewed actual fixed elevated helper
                // process proof under the owned marker. Held exact closure
                // denies write/delete and rechecks names, ids and ACLs.
                RequireAbsent();helperTree.Verify();
                if(helperClosure.ClosureSha256!=inputs.HelperIdentity.ClosureSha256||
                    !helperClosure.Identity.ExecutionEnabledClaim)
                    throw new UnauthorizedAccessException("Exact held helper closure changed.");
                var auth=observeBootstrap() with { ProtectedJournalAbsent=true, VerifiedProtectedBootstrapIdentity=true };
                RequireBootstrapAuthority(auth,fingerprint,inputs.HelperIdentity);return auth;
            }
            _=RequireBootstrap();
            var verified=await verifier.VerifyBootstrapAsync(manifest,signature,inputs.CurrentRelease,inputs.CompiledVersion,
                inputs.CompiledSourceCommit,RequireBootstrap,inputs.ExactInstaller,ct).ConfigureAwait(false);
            var baseline=JournalArtifact.FromVerifiedManifest(verified,manifest,signature);
            var initial=BetaInstallJournal.Initialize(inputs.InstallId,inputs.OwnerSid,fingerprint,baseline);
            byte[] frame=BetaJournalCodec.EncodeInitial(initial);string headHash=BetaJournalCodec.ProposedFrameSha256(frame);
            var initialHead=BetaJournalCodec.ReadChain([frame],0,headHash);
            using var closure=ProtectedInstalledClosure.Probe(inputs.InstallId,baseline,baseline.PayloadClosureSha256,ct);
            // Real normal-owner health runner receives a read-only in-process
            // exact initial record BEFORE persistent enrollment exists. This
            // store cannot commit, and the same actual marker/owner holds throughout.
            var transient=new InitialEvidenceStore(frame,headHash);
            var healthy=await normalHealth.ProbeAsync(transient,initialHead,baseline,maintenance,
                (head,child,token)=>
                {
                    token.ThrowIfCancellationRequested();
                    if(head!=initialHead)return Task.FromResult(false);
                    if(child is null){_=RequireBootstrap();return Task.FromResult(true);}
                    // The exact suspended normal health child is the only
                    // exception; do not require a fully clear process snapshot.
                    return Task.FromResult(maintenance.VerifyForExactHealthProcess(normalHealth,child));
                },ct).ConfigureAwait(false);
            if(healthy.InstallId!=inputs.InstallId||healthy.Artifact!=baseline||!healthy.EntireClosureVerified||!healthy.Healthy)
                throw new UnauthorizedAccessException("Independent normal-user installed closure/health not established.");
            _=RequireBootstrap(); using var recheck=ProtectedInstalledClosure.Probe(inputs.InstallId,baseline,baseline.PayloadClosureSha256,ct);
            // Already-installed exact helper is independently verified,
            // not inferred from a folder, a marker or a caller path. No helper
            // copy/replacement occurs in this second phase.
            helperTree.Verify();
            maintenance.RequireIdle();paths.Verify();
            using var finalInstalled=ProtectedInstalledClosure.Probe(inputs.InstallId,baseline,baseline.PayloadClosureSha256,ct);
            // Retain the proven baseline before publishing the durable anchor.
            // A failed copy can leave protected residue but cannot expose a
            // seemingly enrolled anchor with missing recovery material.
            inputs.ExactInstaller.Position=0;
            await using(var firstRetained=await ProtectedRetainedBetaPackage.CreateNewAsync(transient,initialHead,
                maintenance.Authorization(initial),healthy,pin,manifest,signature,inputs.ExactInstaller,null,ct).ConfigureAwait(false))
            {
                if(firstRetained.Artifact!=baseline||!await firstRetained.VerifyEvidenceAsync(initialHead,ct).ConfigureAwait(false)||
                    await firstRetained.VerifyFreshAsync(initialHead,ct).ConfigureAwait(false))
                    throw new CryptographicException("Retained baseline must be exact, non-executable prior evidence.");
            }
            maintenance.RequireIdle();helperTree.Verify();
            string journalDir=Path.Combine(paths.ProgramFiles,"Squadock-Beta-Journal");
            ProtectedBetaStage.CreateProtectedDirectory(journalDir);
            using var journalDirectory=ProtectedBetaStage.OpenPinnedDirectory(journalDir);
            var journalId=ProtectedBetaStage.ReadIdentity(journalDirectory);
            void VerifyJournalDirectory()
            {
                maintenance.RequireIdle();paths.Verify();ProtectedBetaStage.VerifyDirectoryIdentity(journalDirectory,journalDir,journalId);
                if(!ProtectedBetaStageAcl.IsExactStage(ProtectedBetaStage.ReadAcl(journalDirectory)))throw new UnauthorizedAccessException("New journal ACL differs.");
            }
            VerifyJournalDirectory();WriteJournalFile(Path.Combine(journalDir,"writer.v1.lock"),[]);
            VerifyJournalDirectory();WriteJournalFile(Path.Combine(journalDir,"frame-000000.json"),frame);
            VerifyJournalDirectory();
            using var anchor=Native.CreateRegistryNew(software.Handle,"SquadockBetaUpdateJournal",
                "O:BAG:BAD:P(A;;KA;;;SY)(A;;KA;;;BA)(A;;KR;;;"+inputs.OwnerSid+")");
            if(ProtectedBetaJournalStore.VerifyRegistry(software,anchor)!=inputs.OwnerSid)
                throw new UnauthorizedAccessException("New anchor owner reader ACL differs.");
            byte[] anchorBytes=ProtectedBetaJournalAnchor.From(initialHead).Encode();
            anchor.SetValue(ProtectedBetaJournalStore.AnchorValue,anchorBytes,RegistryValueKind.Binary);Native.Flush(anchor.Handle);
            if(!anchorBytes.AsSpan().SequenceEqual(ProtectedBetaJournalStore.ReadAnchorBytes(anchor.Handle)))
                throw new IOException("New durable anchor readback differs.");
            using var journal=ProtectedBetaJournalStore.OpenExisting();
            if(BetaJournalCommit.Read(journal)!=initialHead)throw new IOException("Initial protected journal mismatch.");
            maintenance.RequireIdle();
            await using var retained=await ProtectedRetainedBetaPackage.OpenPreviousEvidenceAsync(journal,initialHead,pin,ct).ConfigureAwait(false);
            if(retained.Artifact!=baseline||!await retained.VerifyEvidenceAsync(initialHead,ct).ConfigureAwait(false)||
                await retained.VerifyFreshAsync(initialHead,ct).ConfigureAwait(false))
                throw new CryptographicException("Durable enrollment retained evidence differs.");
            helperTree.Verify();maintenance.RequireIdle();
            using var finalHelper=ProtectedHelperClosure.Probe(inputs.HelperIdentity.ClosureSha256,inputs.HelperIdentity.Protocol,ct);
            using var finalApp=ProtectedInstalledClosure.Probe(inputs.InstallId,baseline,baseline.PayloadClosureSha256,ct);
            if(BetaJournalCommit.Read(journal)!=initialHead||initialHead.State.OptedIn)
                throw new InvalidOperationException("Bootstrap must retain exact initial opt-out state.");
            return initialHead;
        }
        finally
        {
            // A possibly running health job owns the maintenance lease and
            // captured normal token. Never release its marker on uncertainty.
            if(!BetaPipeProcessProof.NormalHealthToken.HasUnconfirmedHealth)await maintenance.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Explicit same-owner manual uninstall of the fixed helper only.
    /// No app/user files, retained packages, journal or anchor are deleted. Only
    /// exact verified closure, idle state and durable opt-out permit removal.
    /// Unknown/missing/modified content or held handles block any further deletion.</summary>
    internal static async Task<BetaJournalReadResult> RemoveOwnedHelperAsync(Guid installId,string ownerSid,uint session,
        BetaPipeProcessProof.NormalHealthToken normalHealth,Func<HelperLifecycleAuthority> observeOwner,CancellationToken ct=default)
    {
        await using var maintenance=ManualMaintenance.Acquire(installId,ownerSid,session,normalHealth,observeOwner);
        using var paths=NativePaths.Open();
        using var journal=ProtectedBetaJournalStore.OpenExisting();
        var head=BetaJournalCommit.Read(journal);
        if(head.State.InstallId!=installId||head.State.AuthorizedUserSid!=ownerSid||head.State.Transaction is not null)
            throw new UnauthorizedAccessException("Exact idle protected enrolled owner required.");
        string root=Path.Combine(paths.ProgramFiles,HelperPayloadProbePolicy.DirectoryName);
        bool present=Directory.EnumerateFileSystemEntries(paths.ProgramFiles).Any(p=>Path.GetFileName(p).Equals(HelperPayloadProbePolicy.DirectoryName,StringComparison.OrdinalIgnoreCase));
        HelperTree? tree=null;
        try
        {
            if(present)
            {
                using var independent=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol,ct);
                tree=HelperTree.OpenExisting(paths,root,ownerSid,head.State.HelperClosureSha256,ct);
            }
            var observed=tree?.Observation??new HelperOwnershipObservation(false,true,ReadOnlyMemory<byte>.Empty,[],[]);
            var plan=HelperLifecyclePolicy.Plan(HelperLifecycleAction.ExplicitAppUninstall,head.State,maintenance.Observe(),observed);
            if(plan.Outcome!=HelperLifecycleOutcome.UninstallPlan||!plan.RetainProtectedJournalAndAnchor||!plan.RetainUserData)
                throw new UnauthorizedAccessException("Exact helper uninstall policy refused.");
            maintenance.RequireIdle();paths.Verify();tree?.Verify();
            if(head.State.OptedIn)
                head=BetaJournalCommit.Commit(journal,head,BetaInstallJournal.SetOptIn(head.State,maintenance.Authorization(head.State),false));
            if(head.State.OptedIn||head.State.Transaction is not null)throw new InvalidOperationException("Durable consent revoke failed.");
            void Boundary()
            {
                ct.ThrowIfCancellationRequested();maintenance.RequireIdle();paths.Verify();
                if(BetaJournalCommit.Read(journal)!=head)throw new UnauthorizedAccessException("Protected uninstall authorization changed.");
            }
            Boundary();tree?.RemoveExact(plan,Boundary);
            Boundary();return head; // preserve burned floor permanently
        }
        finally{tree?.Dispose();}
    }

    private static void RequireAbsent(NativePaths paths,RegistryKey software,bool allowExactHelper)
    {
        paths.Verify();
        ProtectedBetaJournalStore.VerifyRegistryPath(software.Handle,@"\REGISTRY\MACHINE\SOFTWARE");
        if(!ProtectedBetaStageAcl.IsProtectedRegistryParent(ProtectedBetaJournalStore.ReadRegistryAcl(software.Handle)))
            throw new UnauthorizedAccessException("Untrusted SOFTWARE parent.");
        if(software.GetSubKeyNames().Any(x=>x.Equals("SquadockBetaUpdateJournal",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Existing protected anchor: no overwrite or repair.");
        bool helperSeen=false;
        foreach(string path in Directory.EnumerateFileSystemEntries(paths.ProgramFiles))
        {
            string name=Path.GetFileName(path);
            if(!name.StartsWith("Squadock-Beta-",StringComparison.OrdinalIgnoreCase))continue;
            if(allowExactHelper&&!helperSeen&&name==HelperPayloadProbePolicy.DirectoryName){helperSeen=true;continue;}
            throw new InvalidOperationException("Existing protected state or residue: manual inspection required.");
        }
        if(helperSeen!=allowExactHelper)throw new InvalidOperationException("Exact helper must be absent in first phase and present in second.");
    }
    private static void RequireBootstrapAuthority(BetaBootstrapEnrollmentAuthorization auth,string fingerprint,BetaHelperIdentity helper)
    {
        if(!auth.ExplicitManualEnrollmentApproved||!auth.ProtectedJournalAbsent||!auth.VerifiedProtectedBootstrapIdentity||
            !auth.ImmutableGitHubReleaseVerified||auth.IndependentlyVerifiedPinSha256!=fingerprint||auth.IndependentlyVerifiedHelperIdentity!=helper)
            throw new UnauthorizedAccessException("Exact independently verified manual bootstrap authority unavailable.");
    }
    private static void VerifyReviewedBuildInfo(IReadOnlyList<ManagedPayloadEntry> members,BetaHelperIdentity helper,Func<string,Stream> open)
    {
        var entry=members.Single(x=>x.RelativePath==HelperPayloadProbePolicy.BuildInfo);
        using var input=open(entry.RelativePath);
        if(input is null||!input.CanRead||!input.CanSeek||input.Position!=0||input.Length is <1 or >InstalledPayloadProbePolicy.MaxBuildInfoBytes)
            throw new InvalidDataException("Reviewed helper build identity unavailable.");
        byte[] info=new byte[(int)input.Length];input.ReadExactly(info);
        if(input.ReadByte()!=-1||!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(entry.Sha256),SHA256.HashData(info))||
            !HelperPayloadProbePolicy.VerifyBuildInfo(info,helper.Protocol).ExecutionEnabledClaim)
            throw new CryptographicException("Reviewed helper does not declare protected execution; no helper copy.");
    }

    private static HelperTree CreateHelper(NativePaths paths,string sid,BetaHelperIdentity helper,
        IReadOnlyList<ManagedPayloadEntry> members,byte[] inventory,Func<string,Stream> openMember,ManualMaintenance maintenance,CancellationToken ct)
    {
        string root=Path.Combine(paths.ProgramFiles,HelperPayloadProbePolicy.DirectoryName);
        maintenance.RequireIdle();paths.Verify();Native.CreateDirectoryNew(root,HelperAcl.Sddl(sid,true));
        using(var handle=ProtectedBetaStage.OpenPinnedDirectory(root))
            if(!HelperAcl.Exact(ProtectedBetaStage.ReadAcl(handle),sid,true))throw new UnauthorizedAccessException("Exact helper root ACL differs.");
        var dirs=HelperPayloadProbePolicy.ExpectedDirectories(members).OrderBy(x=>x.Count(c=>c=='/')).ThenBy(x=>x,StringComparer.Ordinal).ToArray();
        var pinned=new List<(string Path,SafeFileHandle Handle,ProtectedBetaStage.NativeFileId Id)>();
        void Pin(string path)
        {
            var h=ProtectedBetaStage.OpenPinnedDirectory(path);
            try{if(!HelperAcl.Exact(ProtectedBetaStage.ReadAcl(h),sid,true))throw new UnauthorizedAccessException("Exact helper directory ACL differs.");pinned.Add((path,h,ProtectedBetaStage.ReadIdentity(h)));}
            catch{h.Dispose();throw;}
        }
        void Boundary()
        {
            ct.ThrowIfCancellationRequested();maintenance.RequireIdle();paths.Verify();
            foreach(var d in pinned){ProtectedBetaStage.VerifyDirectoryIdentity(d.Handle,d.Path,d.Id);if(!HelperAcl.Exact(ProtectedBetaStage.ReadAcl(d.Handle),sid,true))throw new UnauthorizedAccessException("Helper directory ACL changed.");}
        }
        try
        {
            Pin(root);
            foreach(string relative in dirs){Boundary();string path=ExactMemberPath(root,relative);Native.CreateDirectoryNew(path,HelperAcl.Sddl(sid,true));Pin(path);}
            long total=0;
            foreach(var member in members)
            {
                Boundary();using var source=openMember(member.RelativePath)??throw new IOException("Missing reviewed helper member.");
                if(!source.CanSeek||source.Length<0||source.Length>InstalledPayloadProbePolicy.MaxTotalBytes-total)
                    throw new InvalidDataException("Reviewed helper exceeds total byte bounds.");
                total=checked(total+CreateHelperFile(ExactMemberPath(root,member.RelativePath),sid,source,member.Sha256,ct));
                if(total>InstalledPayloadProbePolicy.MaxTotalBytes)throw new InvalidDataException("Reviewed helper exceeds total byte bounds.");
            }
            Boundary();using(var source=new MemoryStream(inventory,false))
                _=CreateHelperFile(Path.Combine(root,ManagedPayloadInventory.HelperFileName),sid,source,helper.ClosureSha256,ct);
            Boundary();return HelperTree.OpenExisting(paths,root,sid,helper.ClosureSha256,ct);
        }
        finally{foreach(var d in pinned.AsEnumerable().Reverse())d.Handle.Dispose();}
    }

    private static long CreateHelperFile(string path,string sid,Stream source,string digest,CancellationToken ct)
    {
        if(!source.CanRead||!source.CanSeek||source.Position!=0||source.Length<0||source.Length>InstalledPayloadProbePolicy.MaxFileBytes)
            throw new InvalidDataException("Invalid reviewed helper member bounds.");
        long size=source.Length;
        using var handle=Native.CreateFileNew(path,HelperAcl.Sddl(sid,false));
        var identity=ProtectedBetaStage.ReadIdentity(handle);VerifyHelperFile(handle,path,identity,sid);
        using var file=new FileStream(handle,FileAccess.ReadWrite,65536,isAsync:false);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buffer=new byte[65536];long left=size;
        while(left>0){ct.ThrowIfCancellationRequested();int read=source.Read(buffer,0,(int)Math.Min(left,buffer.Length));if(read<=0)throw new IOException("Reviewed helper member truncated.");file.Write(buffer,0,read);hash.AppendData(buffer.AsSpan(0,read));left-=read;}
        if(source.ReadByte()!=-1||!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest),hash.GetHashAndReset()))
            throw new CryptographicException("Reviewed helper member digest differs.");
        file.Flush(flushToDisk:true);file.Position=0;
        if(file.Length!=size||!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest),SHA256.HashData(file)))
            throw new CryptographicException("Durable helper member readback differs.");
        VerifyHelperFile(handle,path,identity,sid);return size;
    }

    private static string ExactMemberPath(string root,string relative)
    {
        if(!ManagedPayloadInventory.SafeRelativePath(relative))throw new InvalidDataException("Invalid canonical helper member.");
        string path=Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar));
        if(!Path.GetFullPath(path).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Helper member escaped root.");
        return path;
    }
    private static void VerifyHelperFile(SafeFileHandle h,string path,ProtectedBetaStage.NativeFileId id,string sid)
    {
        ProtectedBetaStage.VerifyInstalledReadFile(h,path);
        if(!ProtectedBetaStage.ReadIdentity(h).Equals(id)||!HelperAcl.Exact(ProtectedBetaStage.ReadAcl(h),sid,false))
            throw new UnauthorizedAccessException("Exact protected helper file identity/ACL differs.");
    }
    private static void WriteJournalFile(string path,byte[] contents)
    {
        using var handle=ProtectedBetaStage.CreateProtectedFile(path);var id=ProtectedBetaStage.ReadIdentity(handle);
        ProtectedBetaStage.VerifyExactFile(handle,path,id);
        using var file=new FileStream(handle,FileAccess.ReadWrite,65536,isAsync:true);
        file.Write(contents);file.Flush(flushToDisk:true);file.Position=0;
        byte[] read=new byte[contents.Length];file.ReadExactly(read);
        if(file.Length!=contents.Length||!contents.AsSpan().SequenceEqual(read))throw new IOException("Initial journal file readback differs.");
        ProtectedBetaStage.VerifyExactFile(handle,path,id);
    }

    private sealed class InitialEvidenceStore(byte[] frame,string digest):IProtectedBetaJournalStore
    {
        public ProtectedJournalSnapshot Read()=>new([frame],0,digest);
        public bool TryAppendAndAdvanceAnchor(long revision,string previous,ReadOnlyMemory<byte> bytes,long next,string hash)=>false;
    }

    private sealed class ManualMaintenance:IBetaExecutionMaintenanceLease,IBetaExactHealthMaintenance
    {
        private readonly BetaTransactionMaintenance _marker;
        private readonly string _sid;private readonly uint _session;
        private readonly BetaPipeProcessProof.NormalHealthToken _normal;
        private readonly Func<HelperLifecycleAuthority> _observe;
        private readonly BetaPipeProcessProof? _elevatedHelper;
        private bool _disposed;
        public Guid TransactionId{get;}
        public bool AtomicInstallerHandoffVerified=>false; // bootstrap health/uninstall only, no install execution
        private ManualMaintenance(Guid id,string sid,uint session,BetaPipeProcessProof.NormalHealthToken normal,Func<HelperLifecycleAuthority> observe,BetaTransactionMaintenance marker,BetaPipeProcessProof? elevatedHelper)
        {TransactionId=id;_sid=sid;_session=session;_normal=normal;_observe=observe;_marker=marker;_elevatedHelper=elevatedHelper;}
        internal static ManualMaintenance Acquire(Guid id,string sid,uint session,BetaPipeProcessProof.NormalHealthToken normal,Func<HelperLifecycleAuthority> observe,BetaPipeProcessProof? elevatedHelper=null)
        {
            if(id==Guid.Empty||session==0||BetaPipeProcessProof.NormalHealthToken.HasUnconfirmedHealth||
                WindowsBetaInstallerExecutor.HasUnconfirmedExecution||!ProtectedBetaJournalAnchor.EligibleReaderSid(sid)||!NativeOwner(sid,session,normal))throw new UnauthorizedAccessException("Interactive same-owner manual UAC capability required.");
            var marker=BetaTransactionMaintenance.Acquire();
            try{var result=new ManualMaintenance(id,sid,session,normal,observe,marker,elevatedHelper);result.RequireIdle();return result;}
            catch{marker.Dispose();throw;}
        }
        private static bool NativeOwner(string sid,uint session,BetaPipeProcessProof.NormalHealthToken normal)
        {
            using var identity=WindowsIdentity.GetCurrent();using var process=Process.GetCurrentProcess();
            return OperatingSystem.IsWindows()&&Environment.Is64BitOperatingSystem&&Environment.Is64BitProcess&&Environment.UserInteractive&&
                ProtectedBetaStage.IsElevatedAdminOrSystem()&&!identity.IsSystem&&identity.User?.Value==sid&&
                process.SessionId==(int)session&&normal.MatchesProtectedOwner(sid,session);
        }
        private HelperLifecycleAuthority RequireAuthority()
        {
            var auth=_observe();
            if(_elevatedHelper is not null &&
                (_elevatedHelper.Expectation.Role!=BetaPipePeerRole.ElevatedInteractiveAdministrator||
                 _elevatedHelper.Expectation.AuthorizedNormalSid!=_sid||_elevatedHelper.Expectation.SessionId!=_session||
                 !_elevatedHelper.Verify(()=>checked((uint)Environment.ProcessId))))
                throw new UnauthorizedAccessException("Exact installed elevated helper proof changed.");
            if(_disposed||!NativeOwner(_sid,_session,_normal)||!_marker.VerifyOwned()||auth.InstallId!=TransactionId||auth.UserSid!=_sid||
                !auth.VerifiedSameNormalOwner||!auth.ExplicitLifecycleApproval||!auth.ExplicitUacApproved||!auth.ElevatedTrustedBootstrap||
                (_elevatedHelper is null&&(!auth.HelperNotRunning||!auth.NoHelperHandlesHeld)))
                throw new UnauthorizedAccessException("Live independently authenticated manual owner approval changed.");
            // Marker and process-exclusion facts belong to this adapter, not
            // the interactive host callback. Do not accept or require its
            // assertions for facts only our acquired handle can establish.
            if(BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker)||
                BetaTransactionMaintenance.Active(@"Global\SquadDock.Windows.Maintenance")||
                BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Maintenance")||
                BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Running"))
                throw new UnauthorizedAccessException("App/installer still active.");
            if(!_marker.VerifyOwned())throw new UnauthorizedAccessException("Owned bootstrap marker changed.");
            return auth with { ExclusiveBootstrapMaintenanceOwned=true, AllClientsStopped=false };
        }
        internal HelperLifecycleAuthority Observe()
        {
            var a=RequireAuthority();
            if(!BetaAllSessionClientGuard.IsClear(_elevatedHelper is null?null:checked((uint)Environment.ProcessId))||!_marker.VerifyOwned())
                throw new UnauthorizedAccessException("App/helper session remains active or marker changed.");
            return a with { AllClientsStopped=true };
        }
        internal void RequireIdle()=>_=Observe();
        internal JournalAuthorization Authorization(BetaJournalState state)
        {
            var a=Observe();
            if(state.InstallId!=a.InstallId||state.AuthorizedUserSid!=a.UserSid)throw new UnauthorizedAccessException("Manual authority enrollment differs.");
            return new(state.Revision,state.InstallId,state.AuthorizedUserSid,state.PinnedKeySha256,true,true,true,true,true,JournalMaintenance.None,null,new(state.HelperProtocol,state.HelperClosureSha256));
        }
        public Task<bool> VerifyOwnedAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();RequireIdle();return Task.FromResult(true);}
        public bool VerifyForExactHealthProcess(BetaPipeProcessProof.NormalHealthToken owner,SafeProcessHandle child)
        {
            try
            {
                _=RequireAuthority();
                // Only the actual verified suspended normal health child and
                // exact held current helper are exceptions to all-session
                // exclusion. This does not publish an idle lifecycle observation.
                return _elevatedHelper is not null&&ReferenceEquals(owner,_normal)&&
                    BetaAllSessionClientGuard.IsClearWithExactHealth(checked((uint)Environment.ProcessId),owner,child)&&_marker.VerifyOwned();
            }
            catch(Exception){return false;}
        }
        public ValueTask DisposeAsync(){if(!_disposed){_disposed=true;_marker.Dispose();_elevatedHelper?.Dispose();}return ValueTask.CompletedTask;}
    }

    private sealed class NativePaths:IDisposable
    {
        internal string ProgramFiles {get;}
        private readonly List<(string Path,SafeFileHandle Handle,ProtectedBetaStage.NativeFileId Id)> _held;
        private NativePaths(string path,List<(string,SafeFileHandle,ProtectedBetaStage.NativeFileId)> held){ProgramFiles=path;_held=held;}
        internal static NativePaths Open()
        {
            string root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);
            if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root)||root.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException("Native Program Files unavailable.");
            root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));string drive=Path.GetPathRoot(root)??"";
            if(drive.Length==0||string.Equals(root,drive,StringComparison.OrdinalIgnoreCase)||new DriveInfo(drive).DriveType!=DriveType.Fixed)throw new IOException("Fixed native Program Files required.");
            var held=new List<(string,SafeFileHandle,ProtectedBetaStage.NativeFileId)>();
            try
            {
                var parents=new Stack<string>();for(DirectoryInfo? d=new(root);d is not null;d=d.Parent)parents.Push(d.FullName);
                foreach(var path in parents){var h=ProtectedBetaStage.OpenPinnedDirectory(path);try{held.Add((path,h,ProtectedBetaStage.ReadIdentity(h)));}catch{h.Dispose();throw;}}
                var result=new NativePaths(root,held);result.Verify();return result;
            }catch{foreach(var h in held.AsEnumerable().Reverse())h.Item2.Dispose();throw;}
        }
        internal void Verify(){foreach(var d in _held)ProtectedBetaStage.VerifyDirectoryIdentity(d.Handle,d.Path,d.Id);if(!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(_held[^1].Handle)))throw new UnauthorizedAccessException("Untrusted Program Files parent.");}
        public void Dispose(){foreach(var h in _held.AsEnumerable().Reverse())h.Handle.Dispose();}
    }

    internal static bool HelperAclSelfTest()
    {
        const string sid="S-1-5-21-1-2-3-1001";
        return HelperAcl.Exact(new RawSecurityDescriptor(HelperAcl.Sddl(sid,true)),sid,true)&&
            HelperAcl.Exact(new RawSecurityDescriptor(HelperAcl.Sddl(sid,false)),sid,false)&&
            !HelperAcl.Exact(new RawSecurityDescriptor("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FW;;;"+sid+")"),sid,false)&&
            !HelperAcl.Exact(new RawSecurityDescriptor("O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FRFX;;;BU)"),sid,true)&&
            !HelperAcl.Exact(new RawSecurityDescriptor(HelperAcl.Sddl(sid,true)),sid,false)&&
            !HelperAcl.Exact(new RawSecurityDescriptor("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FRFX;;;"+sid+")(A;;FR;;;BU)"),sid,false);
    }

    private static class HelperAcl
    {
        private const int Full=0x1f01ff,ReadExecute=0x1200a9;
        internal static string Sddl(string sid,bool directory){string flags=directory?"OICI":"";return "O:BAG:BAD:P(A;"+flags+";FA;;;SY)(A;"+flags+";FA;;;BA)(A;"+flags+";FRFX;;;"+sid+")";}
        internal static bool Exact(RawSecurityDescriptor descriptor,string sid,bool directory)
        {
            if(!ProtectedBetaJournalAnchor.EligibleReaderSid(sid)||descriptor.Owner?.Value!="S-1-5-32-544"||
                !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent)||!descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected)||
                descriptor.DiscretionaryAcl is not {Count:3} acl)return false;
            var expected=new Dictionary<string,int>(StringComparer.Ordinal){{"S-1-5-18",Full},{"S-1-5-32-544",Full},{sid,ReadExecute}};
            AceFlags flags=directory?AceFlags.ObjectInherit|AceFlags.ContainerInherit:AceFlags.None;
            foreach(GenericAce ace in acl)
                if(ace is not CommonAce {AceQualifier:AceQualifier.AccessAllowed,IsCallback:false} c||c.AceFlags!=flags||!expected.Remove(c.SecurityIdentifier.Value,out int mask)||c.AccessMask!=mask)return false;
            return expected.Count==0;
        }
    }

    private sealed class HelperTree:IDisposable
    {
        private sealed record Dir(string Relative,string Path,SafeFileHandle Handle,ProtectedBetaStage.NativeFileId Id);
        private sealed record Member(string Relative,string Path,FileStream Stream,ProtectedBetaStage.NativeFileId Id,string Digest);
        private readonly NativePaths _paths;private readonly string _sid,_root;
        private readonly List<Dir> _dirs=new();private readonly List<Member> _files=new();
        private bool _disposed;
        internal HelperOwnershipObservation Observation{get;private set;}=new(false,false,ReadOnlyMemory<byte>.Empty,[],[]);
        private HelperTree(NativePaths paths,string root,string sid){_paths=paths;_root=root;_sid=sid;}
        internal static HelperTree OpenExisting(NativePaths paths,string root,string sid,string digest,CancellationToken ct)
        {
            var tree=new HelperTree(paths,root,sid);
            try
            {
                tree.AddDir("",root);
                string index=Path.Combine(root,ManagedPayloadInventory.HelperFileName);
                using var indexHandle=ProtectedBetaStage.OpenInstalledReadFile(index);
                var indexId=ProtectedBetaStage.ReadIdentity(indexHandle);
                VerifyHelperFile(indexHandle,index,indexId,sid);
                using var input=new FileStream(indexHandle,FileAccess.Read,65536,false);
                byte[] inventory=ProtectedInstalledClosure.ReadBounded(input,ManagedPayloadInventory.MaxBytes);
                var entries=ManagedPayloadInventory.ParseVerified(inventory,digest,ManagedInventoryKind.Helper);
                var dirs=HelperPayloadProbePolicy.ExpectedDirectories(entries);
                foreach(string relative in dirs.OrderBy(x=>x.Count(c=>c=='/')).ThenBy(x=>x,StringComparer.Ordinal))
                    tree.AddDir(relative,ExactMemberPath(root,relative));
                var wanted=entries.Append(new(ManagedPayloadInventory.HelperFileName,digest)).ToArray();
                long total=0;
                foreach(var member in wanted)
                {
                    ct.ThrowIfCancellationRequested();string path=ExactMemberPath(root,member.RelativePath);
                    var handle=ProtectedBetaStage.OpenInstalledReadFile(path);
                    try
                    {
                        var id=ProtectedBetaStage.ReadIdentity(handle);VerifyHelperFile(handle,path,id,sid);
                        var file=new FileStream(handle,FileAccess.Read,65536,false);
                        try
                        {
                            if(file.Length<0||file.Length>InstalledPayloadProbePolicy.MaxFileBytes||file.Length>InstalledPayloadProbePolicy.MaxTotalBytes-total)throw new InvalidDataException("Helper owned closure exceeds bounds.");
                            total+=file.Length;string measured=ProtectedInstalledClosure.HashFile(file,ct);
                            if(measured!=member.Sha256)throw new CryptographicException("Owned helper digest differs.");
                            tree._files.Add(new(member.RelativePath,path,file,id,measured));
                        }catch{file.Dispose();throw;}
                    }catch{handle.Dispose();throw;}
                }
                tree.Observation=new(true,true,inventory,tree._files.Select(x=>new ManagedPayloadEntry(x.Relative,x.Digest)).ToArray(),tree._dirs.Where(x=>x.Relative!="").Select(x=>x.Relative).ToArray());
                tree.Verify();return tree;
            }catch{tree.Dispose();throw;}
        }
        private void AddDir(string relative,string path)
        {
            var h=ProtectedBetaStage.OpenPinnedDirectory(path);
            try{if(!HelperAcl.Exact(ProtectedBetaStage.ReadAcl(h),_sid,true))throw new UnauthorizedAccessException("Owned helper directory ACL differs.");_dirs.Add(new(relative,path,h,ProtectedBetaStage.ReadIdentity(h)));}
            catch{h.Dispose();throw;}
        }
        internal void Verify()
        {
            if(_disposed)throw new ObjectDisposedException(nameof(HelperTree));
            _paths.Verify();
            foreach(var d in _dirs)
            {
                ProtectedBetaStage.VerifyDirectoryIdentity(d.Handle,d.Path,d.Id);
                if(!HelperAcl.Exact(ProtectedBetaStage.ReadAcl(d.Handle),_sid,true))throw new UnauthorizedAccessException("Owned helper directory ACL changed.");
                var wanted=_dirs.Where(x=>x.Relative!=""&&string.Equals(Path.GetDirectoryName(x.Path),d.Path,StringComparison.Ordinal)).Select(x=>Path.GetFileName(x.Path))
                    .Concat(_files.Where(x=>string.Equals(Path.GetDirectoryName(x.Path),d.Path,StringComparison.Ordinal)).Select(x=>Path.GetFileName(x.Path)));
                var actual=new HashSet<string>(StringComparer.Ordinal);
                foreach(string path in Directory.EnumerateFileSystemEntries(d.Path))
                    if(actual.Count>=ManagedPayloadInventory.MaxFiles+InstalledPayloadProbePolicy.MaxDirectories+1||!actual.Add(Path.GetFileName(path)))throw new InvalidDataException("Unknown helper content.");
                if(!actual.SetEquals(wanted))throw new InvalidDataException("Unknown or missing helper content.");
            }
            foreach(var f in _files)VerifyHelperFile(f.Stream.SafeFileHandle,f.Path,f.Id,_sid);
        }
        internal void RemoveExact(HelperLifecyclePlan plan,Action boundary)
        {
            Verify();boundary();
            if(!plan.RemoveOwnedFiles.ToHashSet(StringComparer.Ordinal).SetEquals(_files.Select(f=>f.Relative))||
                !plan.RemoveEmptyOwnedDirectories.ToHashSet(StringComparer.Ordinal).SetEquals(_dirs.Where(d=>d.Relative!="").Select(d=>d.Relative))||
                !plan.RemoveRootOnlyIfEmpty)throw new UnauthorizedAccessException("Exact owned cleanup plan differs.");
            // Keep all directory identities pinned. Close only our exact held
            // read handles, then pre-acquire and verify the ENTIRE set of
            // exclusive DELETE file handles before marking ANY file. Foreign
            // open reader/loader/unknown handle blocks without partial helper
            // file deletion (durable opt-out is intentionally retained).
            foreach(var file in _files)
            { boundary();VerifyHelperFile(file.Stream.SafeFileHandle,file.Path,file.Id,_sid);file.Stream.Dispose(); }
            var deletions=new List<(Member Member,FileStream Stream)>();
            try
            {
                foreach(var file in _files)
                {
                    boundary();var h=Native.OpenDelete(file.Path,false);
                    try
                    {
                        VerifyHelperFile(h,file.Path,file.Id,_sid);
                        var read=new FileStream(h,FileAccess.Read,65536,false);
                        try
                        {
                            if(ProtectedInstalledClosure.HashFile(read,CancellationToken.None)!=file.Digest)
                                throw new CryptographicException("Owned helper cleanup bytes changed.");
                            VerifyHelperFile(h,file.Path,file.Id,_sid);deletions.Add((file,read));
                        }
                        catch{read.Dispose();throw;}
                    }
                    catch{h.Dispose();throw;}
                }
                // Names/children stayed exactly as initially authenticated
                // while all original directory identities remain held, and
                // all exact file objects now deny any new sharing.
                foreach(var d in _dirs)
                {
                    boundary();ProtectedBetaStage.VerifyDirectoryIdentity(d.Handle,d.Path,d.Id);
                    if(!HelperAcl.Exact(ProtectedBetaStage.ReadAcl(d.Handle),_sid,true))
                        throw new UnauthorizedAccessException("Owned helper cleanup directory ACL changed.");
                    var wanted=_dirs.Where(x=>x.Relative!=""&&string.Equals(Path.GetDirectoryName(x.Path),d.Path,StringComparison.Ordinal)).Select(x=>Path.GetFileName(x.Path))
                        .Concat(_files.Where(x=>string.Equals(Path.GetDirectoryName(x.Path),d.Path,StringComparison.Ordinal)).Select(x=>Path.GetFileName(x.Path)));
                    var actual=new HashSet<string>(StringComparer.Ordinal);
                    foreach(var path in Directory.EnumerateFileSystemEntries(d.Path))
                        if(actual.Count>=ManagedPayloadInventory.MaxFiles+InstalledPayloadProbePolicy.MaxDirectories+1||!actual.Add(Path.GetFileName(path)))throw new InvalidDataException("Owned helper cleanup contents changed.");
                    if(!actual.SetEquals(wanted))throw new InvalidDataException("Owned helper cleanup contents changed.");
                }
                boundary();
                foreach(var (file,read) in deletions)
                    VerifyHelperFile(read.SafeFileHandle,file.Path,file.Id,_sid);
                // All file handles were acquired and checked before first
                // mutation. Failure during OS marking is not auto-rolled back;
                // preserve remaining exact/unrecognized protected residue.
                foreach(var (file,read) in deletions)
                { boundary();VerifyHelperFile(read.SafeFileHandle,file.Path,file.Id,_sid);Native.MarkDelete(read.SafeFileHandle); }
            }
            finally{foreach(var (_,read) in deletions)read.Dispose();}
            foreach(var d in _dirs.OrderByDescending(x=>x.Path.Length))
            {
                boundary();ProtectedBetaStage.VerifyDirectoryIdentity(d.Handle,d.Path,d.Id);
                if(!HelperAcl.Exact(ProtectedBetaStage.ReadAcl(d.Handle),_sid,true)||Directory.EnumerateFileSystemEntries(d.Path).Any())throw new IOException("Owned helper directory is not exact empty.");
                d.Handle.Dispose();
                using var h=Native.OpenDelete(d.Path,true);
                ProtectedBetaStage.VerifyDirectoryIdentity(h,d.Path,d.Id);
                if(!HelperAcl.Exact(ProtectedBetaStage.ReadAcl(h),_sid,true))throw new UnauthorizedAccessException("Owned helper directory ACL changed.");
                boundary();Native.MarkDelete(h); // kernel refuses nonempty directory; never recursive
            }
        }
        public void Dispose(){if(_disposed)return;_disposed=true;foreach(var f in _files)f.Stream.Dispose();foreach(var d in _dirs.AsEnumerable().Reverse())d.Handle.Dispose();}
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)] private struct SA{internal int Length;internal IntPtr Descriptor;internal int Inherit;}
        [StructLayout(LayoutKind.Sequential)] private struct Disposition{internal byte DeleteFile;}
        private static IntPtr Descriptor(string sddl){if(!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl,1,out var result,out _))throw new Win32Exception(Marshal.GetLastWin32Error());return result;}
        internal static void CreateDirectoryNew(string path,string sddl)
        {IntPtr sd=Descriptor(sddl);try{var sa=new SA{Length=Marshal.SizeOf<SA>(),Descriptor=sd};if(!CreateDirectoryW(path,ref sa))throw new Win32Exception(Marshal.GetLastWin32Error(),"Protected helper directory create-new refused.");}finally{_=LocalFree(sd);}}
        internal static SafeFileHandle CreateFileNew(string path,string sddl)
        {IntPtr sd=Descriptor(sddl);try{var sa=new SA{Length=Marshal.SizeOf<SA>(),Descriptor=sd};var h=CreateFileSecure(path,0xC0020000,0,ref sa,1,0x80200000,IntPtr.Zero);if(h.IsInvalid){int e=Marshal.GetLastWin32Error();h.Dispose();throw new Win32Exception(e,"Protected helper file create-new refused.");}return h;}finally{_=LocalFree(sd);}}
        internal static SafeFileHandle OpenDelete(string path,bool directory)
        {var h=CreateFileW(path,directory?0x00030080u:0x80030000u,0,IntPtr.Zero,3,directory?0x02200000u:0x00200000u,IntPtr.Zero);if(h.IsInvalid){int e=Marshal.GetLastWin32Error();h.Dispose();throw new Win32Exception(e,"Exact owned deletion handle unavailable.");}return h;}
        internal static void MarkDelete(SafeFileHandle handle){var disposition=new Disposition{DeleteFile=1};if(!SetFileInformationByHandle(handle,4,ref disposition,(uint)Marshal.SizeOf<Disposition>()))throw new Win32Exception(Marshal.GetLastWin32Error(),"Exact owned deletion refused.");}
        internal static RegistryKey CreateRegistryNew(SafeRegistryHandle parent,string name,string sddl)
        {
            IntPtr desc=Descriptor(sddl);
            try{var sa=new SA{Length=Marshal.SizeOf<SA>(),Descriptor=desc};int rc=RegCreateKeyExW(parent,name,0,null,0,0xf013f,ref sa,out SafeRegistryHandle key,out uint disposition);
                if(rc!=0||disposition!=1){key?.Dispose();throw new Win32Exception(rc,"Protected anchor create-new refused.");}return RegistryKey.FromHandle(key,RegistryView.Registry64);}
            finally{_=LocalFree(desc);}
        }
        internal static void Flush(SafeRegistryHandle key){int rc=RegFlushKey(key);if(rc!=0)throw new Win32Exception(rc,"New protected anchor flush failed.");}
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text,uint revision,out IntPtr desc,out uint size);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] private static extern bool CreateDirectoryW(string path,ref SA sa);
        [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] private static extern SafeFileHandle CreateFileSecure(string path,uint access,uint share,ref SA security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool SetFileInformationByHandle(SafeFileHandle file,int info,ref Disposition data,uint size);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int RegCreateKeyExW(SafeRegistryHandle key,string name,uint reserved,string? cls,uint options,uint access,ref SA sa,out SafeRegistryHandle result,out uint disposition);
        [DllImport("advapi32.dll")] private static extern int RegFlushKey(SafeRegistryHandle key);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);
    }
}

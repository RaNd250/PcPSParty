// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Concrete fixed machine-local recovery evidence and read lease. No
/// caller path, no cleanup/rotation of older records, no bootstrap or launch
/// from this class. Only an independently authorized owner/registry journal may
/// create a new exact immutable retained package. Partial records fail closed.</summary>
internal sealed class ProtectedRetainedBetaPackage : IWindowsBetaExecutionFileLease
{
    internal const string RootName="Squadock-Beta-Retained";
    private const string ManifestName="manifest.json", SignatureName="manifest.sig";
    private enum Evidence { Previous, PendingTarget, Recovery }
    private sealed record HeldDirectory(string Path,SafeFileHandle Handle,ProtectedBetaStage.NativeFileId Identity,bool ExactAcl);
    private sealed record HeldFile(string Path,FileStream Stream,ProtectedBetaStage.NativeFileId Identity);
    private readonly IProtectedBetaJournalStore _journal;
    private readonly byte[] _pin;
    private readonly List<HeldDirectory> _dirs;
    private readonly HeldFile _manifest,_signature,_installer;
    private readonly Evidence _evidence;
    private readonly BetaReleaseIdentity? _release;
    private readonly SemaphoreSlim _gate=new(1,1);
    private bool _invalid,_disposed;
    public JournalArtifact Artifact { get; }
    public Guid TransactionId { get; }
    public BetaProtectedExecutionPurpose Purpose=>BetaProtectedExecutionPurpose.Recovery;
    public string ProtectedInstallerPath=>_installer.Path;

    private ProtectedRetainedBetaPackage(IProtectedBetaJournalStore journal,byte[] pin,List<HeldDirectory> dirs,
        HeldFile manifest,HeldFile signature,HeldFile installer,JournalArtifact artifact,Evidence evidence,Guid transaction,BetaReleaseIdentity? release)
    { _journal=journal;_pin=pin;_dirs=dirs;_manifest=manifest;_signature=signature;_installer=installer;Artifact=artifact;_evidence=evidence;TransactionId=transaction;_release=release; }

    private static string InstallerName(JournalArtifact artifact)=>$"Squadock-{artifact.Version}-Windows-x64-UNSIGNED-BETA-Setup.exe";
    private static string NativeProgramFiles()
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitOperatingSystem||!Environment.Is64BitProcess||!ProtectedBetaStage.IsElevatedAdminOrSystem())throw new UnauthorizedAccessException("Elevated native helper required.");
        string path=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException("Native local Program Files unavailable.");
        path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));string root=Path.GetPathRoot(path)??throw new IOException("Missing Program Files root.");
        if(string.Equals(root,path,StringComparison.OrdinalIgnoreCase)||new DriveInfo(root).DriveType!=DriveType.Fixed)throw new IOException("Fixed local Program Files required.");return path;
    }
    private static HeldDirectory OpenDirectory(string path,bool exactAcl)
    { var handle=ProtectedBetaStage.OpenPinnedDirectory(path);try{var d=new HeldDirectory(path,handle,ProtectedBetaStage.ReadIdentity(handle),exactAcl);VerifyDirectory(d);return d;}catch{handle.Dispose();throw;} }
    private static void VerifyDirectory(HeldDirectory d)
    {
        ProtectedBetaStage.VerifyDirectoryIdentity(d.Handle,d.Path,d.Identity);
        if(d.ExactAcl&&!ProtectedBetaStageAcl.IsExactStage(ProtectedBetaStage.ReadAcl(d.Handle)))throw new UnauthorizedAccessException("Retained directory ACL changed.");
    }
    private static List<HeldDirectory> OpenParent(Guid installId,bool createInitialRoot)
    {
        if(installId==Guid.Empty)throw new InvalidDataException("Invalid retained installation identity.");
        string program=NativeProgramFiles();var held=new List<HeldDirectory>();
        try{
            var stack=new Stack<string>();for(DirectoryInfo? d=new(program);d is not null;d=d.Parent)stack.Push(d.FullName);
            foreach(string path in stack)held.Add(OpenDirectory(path,false));
            if(!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(held[^1].Handle)))throw new UnauthorizedAccessException("Program Files has untrusted writer.");
            string root=Path.Combine(program,RootName);
            if(createInitialRoot)ProtectedBetaStage.CreateProtectedDirectory(root); // native create-new, refuses any pre-existing root
            held.Add(OpenDirectory(root,true));string install=Path.Combine(root,installId.ToString("N"));
            if(createInitialRoot)ProtectedBetaStage.CreateProtectedDirectory(install);
            held.Add(OpenDirectory(install,true));return held;
        }catch{DisposeDirectories(held);throw;}
    }
    private static void DisposeDirectories(IEnumerable<HeldDirectory> dirs){foreach(var d in dirs.Reverse())d.Handle.Dispose();}
    private static string SerialDirectory(List<HeldDirectory> dirs,JournalArtifact artifact)=>Path.Combine(dirs[^1].Path,artifact.Serial.ToString("D20",CultureInfo.InvariantCulture));
    private static void VerifyDirectories(List<HeldDirectory> dirs)
    { foreach(var d in dirs)VerifyDirectory(d);var program=dirs.FirstOrDefault(d=>Path.GetFileName(d.Path).Equals(Path.GetFileName(NativeProgramFiles()),StringComparison.OrdinalIgnoreCase)&&string.Equals(d.Path,NativeProgramFiles(),StringComparison.OrdinalIgnoreCase))??throw new IOException("Program Files proof missing.");if(!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(program.Handle)))throw new UnauthorizedAccessException("Program Files ACL changed."); }
    private static HeldFile OpenFile(string path)
    { var h=ProtectedBetaStage.OpenInstalledReadFile(path);try{var id=ProtectedBetaStage.ReadIdentity(h);ProtectedBetaStage.VerifyExactFile(h,path,id);return new(path,new FileStream(h,FileAccess.Read,65536,isAsync:false),id);}catch{h.Dispose();throw;} }
    private static void VerifyFile(HeldFile file)=>ProtectedBetaStage.VerifyExactFile(file.Stream.SafeFileHandle,file.Path,file.Identity);
    private static void VerifyExactNames(string directory,JournalArtifact artifact)
    {
        var expected=new HashSet<string>([ManifestName,SignatureName,InstallerName(artifact)],StringComparer.Ordinal);
        var actual=new HashSet<string>(Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName)!,StringComparer.Ordinal);
        if(!actual.SetEquals(expected))throw new InvalidDataException("Retained package has missing, extra or noncanonical entries.");
    }
    private static JournalArtifact Expected(BetaJournalReadResult head,Evidence evidence)=>evidence switch
    {
        Evidence.Previous=>head.State.Transaction?.Previous??head.State.Current,
        Evidence.PendingTarget when head.State.Transaction is {Phase:BetaJournalPhase.Staged or BetaJournalPhase.Installing or BetaJournalPhase.VerifiedInstalled} tx=>tx.Target,
        Evidence.Recovery when head.State.Transaction is {Phase:BetaJournalPhase.RollbackRecovery} tx=>tx.Previous,
        _=>throw new InvalidOperationException("No exact retained artifact authorized for this journal phase.")
    };
    private static void RequireHead(IProtectedBetaJournalStore journal,BetaJournalReadResult head)
    { if(BetaJournalCommit.Read(journal)!=head)throw new InvalidDataException("Durable protected journal changed."); }
    internal static Task<ProtectedRetainedBetaPackage> OpenPreviousEvidenceAsync(IProtectedBetaJournalStore journal,BetaJournalReadResult head,ReadOnlyMemory<byte> pin,CancellationToken ct=default)=>OpenAsync(journal,head,pin,Evidence.Previous,null,ct);
    internal static Task<ProtectedRetainedBetaPackage> OpenRecoveryExecutionAsync(IProtectedBetaJournalStore journal,BetaJournalReadResult head,ReadOnlyMemory<byte> pin,CancellationToken ct=default)=>OpenAsync(journal,head,pin,Evidence.Recovery,null,ct);
    internal static Task<ProtectedRetainedBetaPackage> OpenPendingEvidenceAsync(IProtectedBetaJournalStore journal,BetaJournalReadResult head,ReadOnlyMemory<byte> pin,BetaReleaseIdentity release,CancellationToken ct=default)=>OpenAsync(journal,head,pin,Evidence.PendingTarget,release,ct);
    private static async Task<ProtectedRetainedBetaPackage> OpenAsync(IProtectedBetaJournalStore journal,BetaJournalReadResult head,ReadOnlyMemory<byte> pin,Evidence evidence,BetaReleaseIdentity? release,CancellationToken ct)
    {
        RequireHead(journal,head);if(pin.Length is <1 or >2048)throw new InvalidDataException("Missing release key.");
        var artifact=Expected(head,evidence);byte[] key=pin.ToArray();var dirs=OpenParent(head.State.InstallId,false);HeldFile? m=null,s=null,i=null;
        try{
            dirs.Add(OpenDirectory(SerialDirectory(dirs,artifact),true));VerifyExactNames(dirs[^1].Path,artifact);
            m=OpenFile(Path.Combine(dirs[^1].Path,ManifestName));s=OpenFile(Path.Combine(dirs[^1].Path,SignatureName));i=OpenFile(Path.Combine(dirs[^1].Path,InstallerName(artifact)));
            var result=new ProtectedRetainedBetaPackage(journal,key,dirs,m,s,i,artifact,evidence,evidence==Evidence.Recovery?head.State.Transaction!.Id:Guid.Empty,release);
            if(!await result.VerifyEvidenceAsync(head,ct).ConfigureAwait(false))throw new CryptographicException("Exact retained package verification failed.");
            return result;
        }catch{i?.Stream.Dispose();s?.Stream.Dispose();m?.Stream.Dispose();DisposeDirectories(dirs);throw;}
    }
    private static async Task<byte[]> ReadMetadataAsync(HeldFile file,int maximum,CancellationToken ct)
    { VerifyFile(file);if(file.Stream.Length is <1||file.Stream.Length>maximum)throw new InvalidDataException("Retained metadata bounds invalid.");byte[] data=new byte[(int)file.Stream.Length];file.Stream.Position=0;await file.Stream.ReadExactlyAsync(data,ct).ConfigureAwait(false);if(file.Stream.Position!=file.Stream.Length)throw new IOException("Retained metadata changed.");file.Stream.Position=0;VerifyFile(file);return data; }
    internal async Task<bool> VerifyEvidenceAsync(BetaJournalReadResult head,CancellationToken ct=default)
    {
        try{await _gate.WaitAsync(ct).ConfigureAwait(false);}catch(OperationCanceledException){return false;}
        try{
            if(_invalid||_disposed)return false;
            try{
                RequireHead(_journal,head);if(Expected(head,_evidence)!=Artifact||(_evidence==Evidence.Recovery&&head.State.Transaction?.Id!=TransactionId))throw new CryptographicException("Retained journal identity changed.");
                VerifyDirectories(_dirs);VerifyExactNames(_dirs[^1].Path,Artifact);VerifyFile(_installer);
                byte[] manifest=await ReadMetadataAsync(_manifest,SignedBetaUpdate.MaxManifestBytes,ct).ConfigureAwait(false),sig=await ReadMetadataAsync(_signature,SignedBetaUpdate.MaxSignatureBytes,ct).ConfigureAwait(false);
                _installer.Stream.Position=0;
                JournalArtifact proven=_evidence switch{
                    Evidence.Previous=>await BetaJournalPackageVerification.VerifyRetainedPreviousAsync(head.State,_pin,manifest,sig,_installer.Stream,ct).ConfigureAwait(false),
                    Evidence.PendingTarget=>await BetaJournalPackageVerification.VerifyRetainedTargetAsync(head.State,_pin,manifest,sig,_release??throw new InvalidDataException("Missing expected release."),_installer.Stream,ct).ConfigureAwait(false),
                    Evidence.Recovery=>await BetaJournalPackageVerification.VerifyRecordedRecoveryAsync(head.State,_pin,manifest,sig,_installer.Stream,ct).ConfigureAwait(false),
                    _=>throw new InvalidOperationException()};
                _installer.Stream.Position=0;VerifyFile(_manifest);VerifyFile(_signature);VerifyFile(_installer);VerifyDirectories(_dirs);VerifyExactNames(_dirs[^1].Path,Artifact);RequireHead(_journal,head);
                if(proven!=Artifact)throw new CryptographicException("Retained artifact mismatch.");ct.ThrowIfCancellationRequested();return true;
            }catch(Exception){_invalid=true;return false;}
        }finally{_gate.Release();}
    }
    // Only the independently recorded RollbackRecovery transaction can use this
    // exact held historical file as execution evidence. Availability proof has
    // Guid.Empty and can never masquerade as an execution lease.
    public Task<bool> VerifyFreshAsync(BetaJournalReadResult exactJournal,CancellationToken ct)=>_evidence==Evidence.Recovery&&TransactionId!=Guid.Empty?VerifyEvidenceAsync(exactJournal,ct):Task.FromResult(false);
    public async ValueTask DisposeAsync()
    { await _gate.WaitAsync().ConfigureAwait(false);try{if(_disposed)return;_disposed=true;_installer.Stream.Dispose();_signature.Stream.Dispose();_manifest.Stream.Dispose();DisposeDirectories(_dirs);}finally{_gate.Release();} }

    private static void RequireOwner(BetaJournalReadResult head,JournalAuthorization auth,bool bootstrap,JournalObservation? installed)
    {
        var state=head.State;
        if(auth.ExpectedRevision!=state.Revision||auth.InstallId!=state.InstallId||auth.UserSid!=state.AuthorizedUserSid||auth.PinnedKeySha256!=state.PinnedKeySha256||!auth.VerifiedSameNormalUser||!auth.ExplicitUacApproved||!auth.ElevatedTrustedHelper||!auth.AllClientsStopped||!auth.PartyInactive||auth.IndependentlyVerifiedHelperIdentity!=new BetaHelperIdentity(state.HelperProtocol,state.HelperClosureSha256))throw new UnauthorizedAccessException("Exact fresh retained owner authorization required.");
        if(bootstrap){if(state.Revision!=0||state.OptedIn||state.Transaction is not null||auth.Maintenance!=JournalMaintenance.None||installed is null||installed.InstallId!=state.InstallId||installed.Artifact!=state.Current||!installed.EntireClosureVerified||!installed.Healthy)throw new UnauthorizedAccessException("First manually verified bootstrap only.");}
        else if(state.Transaction is not {Phase:BetaJournalPhase.Staged or BetaJournalPhase.Installing} tx||auth.Maintenance!=JournalMaintenance.OwnedByTransaction||auth.MaintenanceTransactionId!=tx.Id||!state.OptedIn)throw new UnauthorizedAccessException("Exact protected pending maintenance required.");
    }
    // Called only during explicit manual bootstrap (new root) or an exact staged
    // transaction before any install. No replace, no repair, no deletion of a
    // partial record. The source stream is already open and cryptographically
    // reauthenticated before and after each durable write.
    internal static async Task<ProtectedRetainedBetaPackage> CreateNewAsync(IProtectedBetaJournalStore journal,BetaJournalReadResult head,
        JournalAuthorization auth,JournalObservation? bootstrapInstalled,ReadOnlyMemory<byte> pin,ReadOnlyMemory<byte> originalManifest,
        ReadOnlyMemory<byte> originalSignature,Stream source,BetaReleaseIdentity? pendingRelease,CancellationToken ct=default)
    {
        bool bootstrap=pendingRelease is null;var evidence=bootstrap?Evidence.Previous:Evidence.PendingTarget;
        RequireHead(journal,head);RequireOwner(head,auth,bootstrap,bootstrapInstalled);var artifact=Expected(head,evidence);
        if(!source.CanRead||!source.CanSeek||source.Position!=0||source.Length!=artifact.InstallerSize||pin.Length is <1 or >2048||originalManifest.Length is <1 or >SignedBetaUpdate.MaxManifestBytes||originalSignature.Length is <1 or >SignedBetaUpdate.MaxSignatureBytes)throw new InvalidDataException("Invalid retained source bounds.");
        byte[] key=pin.ToArray(),manifest=originalManifest.ToArray(),sig=originalSignature.ToArray();
        JournalArtifact verified=bootstrap?await BetaJournalPackageVerification.VerifyRetainedPreviousAsync(head.State,key,manifest,sig,source,ct).ConfigureAwait(false):await BetaJournalPackageVerification.VerifyRetainedTargetAsync(head.State,key,manifest,sig,pendingRelease!,source,ct).ConfigureAwait(false);
        if(verified!=artifact)throw new CryptographicException("Retained source identity differs.");source.Position=0;RequireHead(journal,head);RequireOwner(head,auth,bootstrap,bootstrapInstalled);ct.ThrowIfCancellationRequested();
        var dirs=OpenParent(head.State.InstallId,bootstrap);
        try{
            string directory=SerialDirectory(dirs,artifact);ProtectedBetaStage.CreateProtectedDirectory(directory);dirs.Add(OpenDirectory(directory,true));VerifyDirectories(dirs);
            await WriteNewAsync(Path.Combine(directory,ManifestName),new MemoryStream(manifest,false),manifest.Length,Convert.ToHexString(SHA256.HashData(manifest)).ToLowerInvariant(),ct).ConfigureAwait(false);
            RequireHead(journal,head);await WriteNewAsync(Path.Combine(directory,SignatureName),new MemoryStream(sig,false),sig.Length,Convert.ToHexString(SHA256.HashData(sig)).ToLowerInvariant(),ct).ConfigureAwait(false);
            RequireHead(journal,head);await WriteNewAsync(Path.Combine(directory,InstallerName(artifact)),source,artifact.InstallerSize,artifact.InstallerSha256,ct).ConfigureAwait(false);
            VerifyDirectories(dirs);VerifyExactNames(directory,artifact);RequireHead(journal,head);
        }finally{DisposeDirectories(dirs);}
        return await OpenAsync(journal,head,key,evidence,pendingRelease,ct).ConfigureAwait(false);
    }
    private static async Task WriteNewAsync(string path,Stream source,long size,string digest,CancellationToken ct)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);lifetime.CancelAfter(TimeSpan.FromMinutes(10));var token=lifetime.Token;
        using var handle=ProtectedBetaStage.CreateProtectedFile(path);var id=ProtectedBetaStage.ReadIdentity(handle);ProtectedBetaStage.VerifyExactFile(handle,path,id);
        using var output=new FileStream(handle,FileAccess.ReadWrite,65536,isAsync:true);using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buffer=new byte[65536];long left=size;
        while(left>0){int read=await source.ReadAsync(buffer.AsMemory(0,(int)Math.Min(left,buffer.Length)),token).ConfigureAwait(false);if(read<=0)throw new IOException("Truncated retained source.");hash.AppendData(buffer.AsSpan(0,read));await output.WriteAsync(buffer.AsMemory(0,read),token).ConfigureAwait(false);left-=read;}
        if(await source.ReadAsync(buffer.AsMemory(0,1),token).ConfigureAwait(false)!=0||!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest),hash.GetHashAndReset()))throw new CryptographicException("Retained source changed during copy.");
        output.Flush(flushToDisk:true);output.Position=0;byte[] readback=await SHA256.HashDataAsync(output,token).ConfigureAwait(false);
        if(output.Length!=size||!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest),readback))throw new CryptographicException("Durable retained file readback mismatch.");ProtectedBetaStage.VerifyExactFile(handle,path,id);token.ThrowIfCancellationRequested();
    }
}

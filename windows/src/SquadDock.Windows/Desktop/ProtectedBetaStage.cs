// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>UNWIRED non-executing foundation. No caller path is opened by this
/// privileged adapter. The protected bootstrap supplies the pinned key, live
/// state and maintenance/replay ownership. A staged path is not a launch permit.</summary>
internal sealed class ProtectedBetaStage : IDisposable
{
    private enum StageState { Writable, Sealing, Sealed, Invalid, Disposed }
    private sealed record DirectoryProof(string Path, SafeFileHandle Handle, NativeFileId Identity);
    private readonly List<DirectoryProof> _ancestors;
    private readonly DirectoryProof _candidate;
    private readonly NativeFileId _fileIdentity;
    private readonly JournalArtifact _originalArtifact;
    private readonly SemaphoreSlim _gate = new(1,1);
    private FileStream? _installer;
    private StageState _state = StageState.Writable;
    internal string InstallerPath { get; }
    internal SignedBetaManifest Manifest { get; }

    private ProtectedBetaStage(List<DirectoryProof> ancestors, DirectoryProof candidate, NativeFileId fileIdentity,
        FileStream installer, string installerPath, SignedBetaManifest manifest, JournalArtifact artifact)
    {
        _ancestors=ancestors; _candidate=candidate; _fileIdentity=fileIdentity; _installer=installer;
        InstallerPath=installerPath; Manifest=manifest; _originalArtifact=artifact;
    }

    internal static async Task<ProtectedBetaStage> CreateAsync(SignedBetaUpdate verifier,
        ReadOnlyMemory<byte> signedBytes, ReadOnlyMemory<byte> signature, BetaReleaseIdentity expected,
        Func<ProtectedBetaInstallState> readProtectedState, Stream callerInput, CancellationToken ct = default)
    {
        if (!Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess || !IsElevatedAdminOrSystem())
            throw new UnauthorizedAccessException("Protected staging requires an elevated native Windows helper.");
        if (!callerInput.CanRead || !BoundedSignedBytes(signedBytes,signature)) throw new InvalidDataException("Invalid signed beta input bounds.");
        byte[] manifestSnapshot=signedBytes.ToArray(), signatureSnapshot=signature.ToArray();
        var verified=ProtectedBetaStaging.VerifyCurrent(verifier,manifestSnapshot,signatureSnapshot,expected,readProtectedState);
        ct.ThrowIfCancellationRequested();
        string programFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);
        if(string.IsNullOrWhiteSpace(programFiles)||!Path.IsPathFullyQualified(programFiles)||programFiles.StartsWith(@"\\",StringComparison.Ordinal))
            throw new IOException("Native local Program Files could not be verified.");
        programFiles=Path.TrimEndingDirectorySeparator(Path.GetFullPath(programFiles));
        string root=Path.GetPathRoot(programFiles)??throw new IOException("Native local Program Files could not be verified.");
        if(string.Equals(root,programFiles,StringComparison.OrdinalIgnoreCase)||new DriveInfo(root).DriveType!=DriveType.Fixed) throw new IOException("Protected staging requires fixed local Program Files.");
        var ancestors=new List<DirectoryProof>(); DirectoryProof? candidate=null;
        FileStream? output=null; string? installerPath=null; NativeFileId? fileIdentity=null;
        try
        {
            var parents=new Stack<string>(); for(DirectoryInfo? d=new(programFiles);d is not null;d=d.Parent) parents.Push(d.FullName);
            foreach(string parent in parents) ancestors.Add(CaptureDirectory(parent));
            VerifyAncestors(ancestors);
            string candidatePath=Path.Combine(programFiles,"Squadock-Beta-Stage-"+Guid.NewGuid().ToString("N"));
            CreateProtectedDirectory(candidatePath);
            // Failure to obtain a proven identity leaves protected residue; never
            // path-delete a directory that we cannot conclusively identify.
            candidate=CaptureDirectory(candidatePath); VerifyCandidate(candidate);
            string name=verified.Installer.Name;
            if(Path.GetFileName(name)!=name||name.Contains(':')||name.Contains('\\')||name.Contains('/')) throw new InvalidDataException("Unsafe signed installer filename.");
            installerPath=Path.Combine(candidatePath,name);
            // Only stage writer gets DELETE access, to delete the original partial
            // file by its held handle on failure. Journal files remain unchanged.
            var fileHandle=CreateProtectedFileCore(installerPath,allowDelete:true);
            try
            {
                VerifyProtectedFile(fileHandle,installerPath); fileIdentity=ReadIdentity(fileHandle);
                output=new FileStream(fileHandle,FileAccess.ReadWrite,65536,isAsync:true);
            }
            catch
            {
                if(fileIdentity is { } id) TryDeleteHeldFile(fileHandle,installerPath,id);
                fileHandle.Dispose();throw;
            }
            var copied=await ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier,manifestSnapshot,signatureSnapshot,expected,readProtectedState,callerInput,output,ct).ConfigureAwait(false);
            output.Flush(flushToDisk:true);
            await VerifyHashAsync(output,copied.Installer.Size,copied.Sha256,ct).ConfigureAwait(false);
            VerifyAncestors(ancestors);VerifyCandidate(candidate);VerifyExactFile(output.SafeFileHandle,installerPath,fileIdentity.Value);
            var final=ProtectedBetaStaging.VerifyCurrent(verifier,manifestSnapshot,signatureSnapshot,expected,readProtectedState);
            if(final!=copied||final!=verified) throw new CryptographicException("Protected manifest changed during verification.");
            var artifact=JournalArtifact.FromVerifiedManifest(final,manifestSnapshot,signatureSnapshot);
            ct.ThrowIfCancellationRequested();output.Position=0;
            return new(ancestors,candidate,fileIdentity.Value,output,installerPath,final,artifact);
        }
        catch
        {
            try
            {
                if(output is not null)
                {
                    try { if(fileIdentity is { } id && installerPath is not null) TryDeleteHeldFile(output.SafeFileHandle,installerPath,id); }
                    catch(Exception) { /* leave uncertain protected residue */ }
                    finally { try { output.Dispose(); } catch(Exception) { } }
                }
                if(candidate is not null) TryDeleteEmptyOwnedDirectory(candidate);
            }
            finally { foreach(var ancestor in ancestors.AsEnumerable().Reverse()) ancestor.Handle.Dispose(); }
            throw;
        }
    }

    private static bool BoundedSignedBytes(ReadOnlyMemory<byte> manifest,ReadOnlyMemory<byte> signature) =>
        manifest.Length is >=1 and <=SignedBetaUpdate.MaxManifestBytes && signature.Length is >=1 and <=SignedBetaUpdate.MaxSignatureBytes;

    private static async Task VerifyHashAsync(FileStream file,long size,string sha256,CancellationToken ct)
    {
        if(file.Length!=size) throw new CryptographicException("Protected installer size mismatch.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromMinutes(10));
        file.Position=0;
        try
        {
            byte[] hash=await SHA256.HashDataAsync(file,timeout.Token).ConfigureAwait(false);
            if(file.Length!=size||!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(sha256),hash)) throw new CryptographicException("Protected installer hash mismatch.");
            timeout.Token.ThrowIfCancellationRequested();
        }
        finally { file.Position=0; }
    }

    /// <summary>Serialize all checks against the same writer. Failure invalidates
    /// the stage; no retries on uncertain ownership or mutable stream state.</summary>
    internal async Task<bool> ReverifyBeforeJournalStageAsync(SignedBetaUpdate verifier,ReadOnlyMemory<byte> signedBytes,
        ReadOnlyMemory<byte> signature,BetaReleaseIdentity expected,Func<ProtectedBetaInstallState> readProtectedState,CancellationToken ct=default)
    {
        try { await _gate.WaitAsync(ct).ConfigureAwait(false); } catch(OperationCanceledException) { return false; }
        try
        {
            if(_state!=StageState.Writable) return false;
            try
            {
                if(!IsElevatedAdminOrSystem()||!BoundedSignedBytes(signedBytes,signature)) throw new InvalidDataException("Protected verification input unavailable.");
                byte[] manifestSnapshot=signedBytes.ToArray(), signatureSnapshot=signature.ToArray();
                var current=ProtectedBetaStaging.VerifyCurrent(verifier,manifestSnapshot,signatureSnapshot,expected,readProtectedState);
                if(current!=Manifest||JournalArtifact.FromVerifiedManifest(current,manifestSnapshot,signatureSnapshot)!=_originalArtifact) throw new CryptographicException("Original stage identity differs.");
                var file=RequireFile(); VerifyHeldStage(file);
                await VerifyHashAsync(file,_originalArtifact.InstallerSize,_originalArtifact.InstallerSha256,ct).ConfigureAwait(false);
                VerifyHeldStage(file);
                if(ProtectedBetaStaging.VerifyCurrent(verifier,manifestSnapshot,signatureSnapshot,expected,readProtectedState)!=current) throw new CryptographicException("Protected authorization changed.");
                ct.ThrowIfCancellationRequested();return true;
            }
            catch(Exception) { _state=StageState.Invalid;return false; }
        }
        finally { _gate.Release(); }
    }

    /// <summary>Create exact retained recovery evidence from this original
    /// held stage before sealing. Neither source path nor stream is supplied
    /// by the caller. Any failure invalidates this stage; protected partial
    /// retained records are left for explicit operator investigation.</summary>
    internal async Task<ProtectedRetainedBetaPackage> RetainPendingAsync(
        ProtectedBetaJournalStore journal,BetaJournalReadResult exactHead,JournalAuthorization authorization,
        ReadOnlyMemory<byte> pinnedSpki,ReadOnlyMemory<byte> signedBytes,ReadOnlyMemory<byte> signature,
        BetaReleaseIdentity expected,CancellationToken ct=default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        ProtectedRetainedBetaPackage? retained=null;
        try
        {
            if(_state!=StageState.Writable)throw new InvalidOperationException("Protected stage is not writable.");
            try
            {
                if(!IsElevatedAdminOrSystem()||!BoundedSignedBytes(signedBytes,signature)||pinnedSpki.Length is <1 or >2048)
                    throw new UnauthorizedAccessException("Protected retained input unavailable.");
                byte[] pin=pinnedSpki.ToArray(),manifest=signedBytes.ToArray(),sig=signature.ToArray();
                var writer=RequireFile();
                void VerifyHeadAndStage()
                {
                    if(BetaJournalCommit.Read(journal)!=exactHead||!exactHead.State.OptedIn||
                        exactHead.State.Transaction is not {Phase:BetaJournalPhase.Staged or BetaJournalPhase.Installing} tx||
                        tx.Target!=_originalArtifact)
                        throw new CryptographicException("Exact pending stage authorization changed.");
                    var verified=BetaJournalPackageVerification.ReverifyPendingTarget(exactHead.State,pin,manifest,sig,expected,Manifest.PayloadClosureSha256);
                    SealedStageIdentityPolicy.RequireExact(_originalArtifact,tx.Target,verified);
                    VerifyHeldStage(writer);
                    ct.ThrowIfCancellationRequested();
                }
                VerifyHeadAndStage();
                writer.Flush(flushToDisk:true);
                await VerifyHashAsync(writer,_originalArtifact.InstallerSize,_originalArtifact.InstallerSha256,ct).ConfigureAwait(false);
                VerifyHeadAndStage();
                try
                {
                    writer.Position=0;
                    retained=await ProtectedRetainedBetaPackage.CreateNewAsync(journal,exactHead,authorization,null,
                        pin,manifest,sig,writer,expected,ct).ConfigureAwait(false);
                }
                finally{writer.Position=0;}
                VerifyHeadAndStage();
                await VerifyHashAsync(writer,_originalArtifact.InstallerSize,_originalArtifact.InstallerSha256,ct).ConfigureAwait(false);
                VerifyHeadAndStage();
                if(retained.Artifact!=_originalArtifact||
                    !await retained.VerifyEvidenceAsync(exactHead,ct).ConfigureAwait(false))
                    throw new CryptographicException("Retained stage evidence differs.");
                VerifyHeadAndStage();
                return retained;
            }
            catch
            {
                _state=StageState.Invalid;
                if(retained is not null)await retained.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally{_gate.Release();}
    }

    /// <summary>UNWIRED future read lease. Exact originally staged artifact and
    /// durably committed Installing head must match. Invalidate on any failure;
    /// no release-handle-then-path-launch fallback is provided.</summary>
    internal async Task<PreparedExecutionLease> SealForFutureExecutionAsync(ProtectedBetaJournalStore journal,
        ReadOnlyMemory<byte> pinnedSpki,ReadOnlyMemory<byte> signedBytes,ReadOnlyMemory<byte> signature,
        BetaReleaseIdentity expected,CancellationToken ct=default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(_state!=StageState.Writable) throw new InvalidOperationException("Protected installer cannot be sealed.");
            try
            {
                if(!IsElevatedAdminOrSystem()||!BoundedSignedBytes(signedBytes,signature)||pinnedSpki.Length is <1 or >2048) throw new InvalidDataException("Protected signing input unavailable.");
                var before=BetaJournalCommit.Read(journal);
                if(before.State.Transaction is not {Phase:BetaJournalPhase.Installing} tx||tx.Target!=_originalArtifact)
                    throw new InvalidOperationException("Exact original stage must match durably committed Installing phase.");
                byte[] manifestSnapshot=signedBytes.ToArray(),signatureSnapshot=signature.ToArray(),pin=pinnedSpki.ToArray();
                var artifact=BetaJournalPackageVerification.ReverifyPendingTarget(before.State,pin,manifestSnapshot,signatureSnapshot,expected,Manifest.PayloadClosureSha256);
                SealedStageIdentityPolicy.RequireExact(_originalArtifact,tx.Target,artifact);
                var writer=RequireFile();VerifyHeldStage(writer);writer.Flush(flushToDisk:true);
                // The exclusive writer cannot coexist with the Windows loader.
                // Private admin/System candidate dir + ancestors stay pinned;
                // the full 128-bit file identity is compared on reopen.
                _state=StageState.Sealing;writer.Dispose();_installer=null;
                var read=CreateFileW(InstallerPath,0x80020000,1,IntPtr.Zero,3,0x40200000,IntPtr.Zero);
                if(read.IsInvalid){int error=Marshal.GetLastWin32Error();read.Dispose();throw new Win32Exception(error,"Could not seal protected installer read handle.");}
                try{VerifyExactFile(read,InstallerPath,_fileIdentity);_installer=new FileStream(read,FileAccess.Read,65536,isAsync:true);}
                catch{read.Dispose();throw;}
                _state=StageState.Sealed;
                var lease=new PreparedExecutionLease(this,journal,before,pin,manifestSnapshot,signatureSnapshot,expected,artifact);
                await VerifyFreshUnderGateAsync(journal,before,pin,manifestSnapshot,signatureSnapshot,expected,artifact,ct).ConfigureAwait(false);return lease;
            }
            catch{_state=StageState.Invalid;throw;}
        }
        finally{_gate.Release();}
    }

    internal sealed class PreparedExecutionLease
    {
        private readonly ProtectedBetaStage _stage;
        private readonly ProtectedBetaJournalStore _journal;
        private readonly BetaJournalReadResult _expectedJournal;
        private readonly byte[] _pin,_manifest,_signature;
        private readonly BetaReleaseIdentity _expected;
        internal JournalArtifact Artifact{get;}
        internal string InstallerPath=>_stage.InstallerPath; // not an execution permit
        internal PreparedExecutionLease(ProtectedBetaStage stage,ProtectedBetaJournalStore journal,BetaJournalReadResult expectedJournal,
            byte[] pin,byte[] manifest,byte[] signature,BetaReleaseIdentity expected,JournalArtifact artifact)
        {_stage=stage;_journal=journal;_expectedJournal=expectedJournal;_pin=pin;_manifest=manifest;_signature=signature;_expected=expected;Artifact=artifact;}
        internal async Task VerifyFreshAsync(CancellationToken ct=default)
        {
            await _stage._gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                try{await _stage.VerifyFreshUnderGateAsync(_journal,_expectedJournal,_pin,_manifest,_signature,_expected,Artifact,ct).ConfigureAwait(false);}
                catch{if(_stage._state!=StageState.Disposed)_stage._state=StageState.Invalid;throw;}
            }
            finally{_stage._gate.Release();}
        }
    }

    // Private to the stage; both caller paths hold _gate. No caller can bypass
    // the serialized state transition by invoking an unguarded lease method.
    private async Task VerifyFreshUnderGateAsync(ProtectedBetaJournalStore journal,BetaJournalReadResult expectedJournal,
        byte[] pin,byte[] manifest,byte[] signature,BetaReleaseIdentity expected,JournalArtifact artifact,CancellationToken ct)
    {
        if(_state!=StageState.Sealed||!IsElevatedAdminOrSystem())throw new UnauthorizedAccessException("Protected read lease unavailable.");
        var file=RequireFile();if(!file.CanRead||file.CanWrite||artifact!=_originalArtifact)throw new UnauthorizedAccessException("Protected read lease identity unavailable.");
        void VerifyJournal()
        {
            var current=BetaJournalCommit.Read(journal);
            if(current!=expectedJournal||current.State.Transaction?.Phase!=BetaJournalPhase.Installing)
                throw new CryptographicException("Pending protected installer authorization changed.");
            SealedStageIdentityPolicy.RequireExact(_originalArtifact,current.State.Transaction.Target,
                BetaJournalPackageVerification.ReverifyPendingTarget(current.State,pin,manifest,signature,expected,artifact.PayloadClosureSha256));
        }
        VerifyHeldStage(file);VerifyJournal();
        await VerifyHashAsync(file,artifact.InstallerSize,artifact.InstallerSha256,ct).ConfigureAwait(false);
        VerifyHeldStage(file);VerifyJournal();ct.ThrowIfCancellationRequested();
    }

    private FileStream RequireFile()=>_installer??throw new IOException("Protected installer handle unavailable.");
    private void VerifyHeldStage(FileStream file)
    { VerifyAncestors(_ancestors);VerifyCandidate(_candidate);VerifyExactFile(file.SafeFileHandle,InstallerPath,_fileIdentity); }

    private static DirectoryProof CaptureDirectory(string path)
    {
        var handle=OpenPinnedDirectory(path);try{return new(path,handle,ReadIdentity(handle));}catch{handle.Dispose();throw;}
    }
    private static void VerifyAncestors(List<DirectoryProof> ancestors)
    {
        if(ancestors.Count==0)throw new IOException("Protected ancestor proof missing.");
        foreach(var ancestor in ancestors)VerifyDirectoryIdentity(ancestor.Handle,ancestor.Path,ancestor.Identity);
        if(!ProtectedBetaStageAcl.IsProtectedParent(ReadAcl(ancestors[^1].Handle)))throw new UnauthorizedAccessException("Program Files has untrusted effective write authority.");
    }
    private static void VerifyCandidate(DirectoryProof candidate)
    {
        VerifyDirectoryIdentity(candidate.Handle,candidate.Path,candidate.Identity);
        if(!ProtectedBetaStageAcl.IsExactStage(ReadAcl(candidate.Handle)))throw new UnauthorizedAccessException("Candidate directory ACL changed.");
    }
    internal static void VerifyDirectoryIdentity(SafeFileHandle handle,string path,NativeFileId identity)
    {
        if(handle.IsClosed||handle.IsInvalid||GetFileType(handle)!=1||!GetFileInformationByHandle(handle,out var info)||(info.Attributes&0x450)!=0x10||!ReadIdentity(handle).Equals(identity))
            throw new UnauthorizedAccessException("Protected directory identity changed.");
        VerifyFinalPath(handle,path,directory:true);
    }
    internal static void VerifyExactFile(SafeFileHandle handle,string path,NativeFileId identity)
    {
        VerifyProtectedFile(handle,path);if(!ReadIdentity(handle).Equals(identity))throw new UnauthorizedAccessException("Protected installer identity changed.");
    }
    internal static NativeFileId ReadIdentity(SafeFileHandle handle)
    {
        if(!GetFileInformationByHandleEx(handle,18 /* FileIdInfo */,out NativeFileId id,(uint)Marshal.SizeOf<NativeFileId>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(),"Full protected file identifier unavailable.");
        return id;
    }
    private static void VerifyFinalPath(SafeFileHandle handle,string path,bool directory)
    {
        var final=new StringBuilder(32768);uint length=GetFinalPathNameByHandleW(handle,final,(uint)final.Capacity,0);
        if(length==0||length>=final.Capacity)throw new IOException("Protected final path unavailable.");
        string resolved=final.ToString();if(!resolved.StartsWith(@"\\?\",StringComparison.Ordinal)||resolved.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))throw new IOException("Unexpected protected final path.");
        string actual=resolved[4..],expected=Path.GetFullPath(path);
        if(directory){actual=Path.TrimEndingDirectorySeparator(actual);expected=Path.TrimEndingDirectorySeparator(expected);}
        if(!string.Equals(actual,expected,StringComparison.OrdinalIgnoreCase))throw new IOException("Protected final path changed.");
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            if(_state==StageState.Disposed)return;
            _state=StageState.Disposed;
            bool closed=false;
            try{_installer?.Dispose();closed=true;}catch(Exception){/* uncertain close: do not clean file */}finally{_installer=null;}
            // Never delete by unverified path. Reopen exact create-new identity
            // with DELETE and no sharing, validate protected identity AND digest,
            // then mark that handle for deletion. Unknown/busy residue is retained.
            try{if(closed)TryDeleteExactOwnedFile();TryDeleteEmptyOwnedDirectory(_candidate);}
            finally{foreach(var ancestor in _ancestors.AsEnumerable().Reverse())ancestor.Handle.Dispose();}
        }
        finally{_gate.Release();}
    }
    private void TryDeleteExactOwnedFile()
    {
        try
        {
            VerifyAncestors(_ancestors);VerifyCandidate(_candidate);
            using var handle=CreateFileW(InstallerPath,0x80030000,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
            if(handle.IsInvalid)return;VerifyExactFile(handle,InstallerPath,_fileIdentity);
            using var file=new FileStream(handle,FileAccess.Read,65536,isAsync:false);
            if(file.Length!=_originalArtifact.InstallerSize||!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(_originalArtifact.InstallerSha256),SHA256.HashData(file)))return;
            VerifyExactFile(file.SafeFileHandle,InstallerPath,_fileIdentity);TryMarkDelete(file.SafeFileHandle);
        }
        catch(Exception){/* uncertain or busy protected residue is intentionally retained */}
    }
    private static void TryDeleteHeldFile(SafeFileHandle handle,string path,NativeFileId identity)
    { try{VerifyExactFile(handle,path,identity);TryMarkDelete(handle);}catch(Exception){/* leave unknown residue */} }
    private static void TryDeleteEmptyOwnedDirectory(DirectoryProof candidate)
    {
        bool verified=false;
        try{VerifyCandidate(candidate);verified=true;}catch(Exception){ }
        finally{candidate.Handle.Dispose();}
        if(!verified)return;
        try
        {
            using var handle=CreateFileW(candidate.Path,0x00030080,0,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
            if(handle.IsInvalid)return;VerifyDirectoryIdentity(handle,candidate.Path,candidate.Identity);
            if(!ProtectedBetaStageAcl.IsExactStage(ReadAcl(handle)))return;
            // This handle denies rename/delete. SetFileInformationByHandle also
            // refuses nonempty directories; never recurse or delete contents.
            if(Directory.EnumerateFileSystemEntries(candidate.Path).Any())return;TryMarkDelete(handle);
        }
        catch(Exception){/* leave protected residue */}
    }
    private static void TryMarkDelete(SafeFileHandle handle)
    {
        var disposition=new FileDisposition{DeleteFile=1};
        _=SetFileInformationByHandle(handle,4 /* FileDispositionInfo */,ref disposition,(uint)Marshal.SizeOf<FileDisposition>());
    }

    internal static bool IsElevatedAdminOrSystem()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) == true) return true;
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) &&
                GetTokenInformation(identity.AccessToken, 20, out int elevated, sizeof(int), out int returned) &&
                returned == sizeof(int) && elevated != 0;
        }
        catch (Exception) { return false; }
    }

    internal static SafeFileHandle OpenPinnedDirectory(string path)
    {
        const uint readControlAndAttributes = 0x00020080, shareReadWrite = 3, openExisting = 3;
        const uint backupSemanticsAndOpenReparsePoint = 0x02200000;
        var handle = CreateFileW(path, readControlAndAttributes, shareReadWrite, IntPtr.Zero, openExisting,
            backupSemanticsAndOpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) { int error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(error, "Could not pin staging ancestor."); }
        try
        {
            if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (GetFileType(handle)!=1 || (info.Attributes & 0x450) != 0x10) throw new IOException("Staging directory is not ordinary or is a reparse point.");
            var final = new StringBuilder(32768);
            uint length = GetFinalPathNameByHandleW(handle, final, (uint)final.Capacity, 0);
            if (length == 0 || length >= final.Capacity) throw new IOException("Could not verify staging directory path.");
            string resolved = final.ToString();
            if (!resolved.StartsWith(@"\\?\", StringComparison.Ordinal) || resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.TrimEndingDirectorySeparator(resolved[4..]), Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Staging directory resolved to an unexpected path.");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    // Existing protected journal objects are opened without following a reparse
    // point or sharing writes/deletes. The file's exact protected owner/DACL and
    // single-link ordinary identity are checked on that same exclusive handle.
    internal static SafeFileHandle OpenExclusiveProtectedFile(string path)
    {
        var handle = CreateFileW(path, 0x80020000, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid) { int error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(error, "Could not open exclusive protected file."); }
        try
        {
            VerifyProtectedFile(handle, path);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    internal static void VerifyProtectedFile(SafeFileHandle handle, string path)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (GetFileType(handle)!=1 || (info.Attributes & 0x450) != 0 || info.Links != 1 || !ProtectedBetaStageAcl.IsExactFile(ReadAcl(handle)))
            throw new UnauthorizedAccessException("Protected file is not ordinary, single-link and admin/System-owned.");
        var final = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(handle, final, (uint)final.Capacity, 0);
        if (length == 0 || length >= final.Capacity || !final.ToString().StartsWith(@"\\?\", StringComparison.Ordinal) ||
            !string.Equals(final.ToString()[4..], Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Protected file resolved to an unexpected path.");
    }

    // Installed managed files use their normal trusted Program Files ACL, not
    // the staging-only ACL. Exclude write/delete sharing while retaining reads
    // for the version resource probe; no inherited handles or caller paths.
    internal static SafeFileHandle OpenInstalledReadFile(string path)
    {
        var handle = CreateFileW(path, 0x80020000, 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid) { int error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(error, "Could not open protected installed file."); }
        try { VerifyInstalledReadFile(handle, path); return handle; }
        catch { handle.Dispose(); throw; }
    }

    internal static void VerifyInstalledReadFile(SafeFileHandle handle, string path)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (GetFileType(handle) != 1 || (info.Attributes & 0x450) != 0 || info.Links != 1 || !ProtectedBetaStageAcl.IsProtectedParent(ReadAcl(handle)))
            throw new UnauthorizedAccessException("Installed file is not ordinary, single-link and protected.");
        var final = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(handle, final, (uint)final.Capacity, 0);
        if (length == 0 || length >= final.Capacity || !final.ToString().StartsWith(@"\\?\", StringComparison.Ordinal) ||
            !string.Equals(final.ToString()[4..], Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Installed file resolved to an unexpected path.");
    }

    internal static RawSecurityDescriptor ReadAcl(SafeFileHandle directory)
    {
        uint result = GetSecurityInfo(directory, 1, 5, out _, out _, out _, out _, out IntPtr descriptor);
        if (result != 0 || descriptor == IntPtr.Zero) throw new Win32Exception((int)result, "Could not verify staging directory security.");
        try
        {
            uint size = GetSecurityDescriptorLength(descriptor);
            if (size is < 20 or > 65536) throw new InvalidDataException("Invalid staging directory security descriptor.");
            byte[] binary = new byte[size]; Marshal.Copy(descriptor, binary, 0, (int)size);
            return new RawSecurityDescriptor(binary, 0);
        }
        finally { _ = LocalFree(descriptor); }
    }

    internal static void CreateProtectedDirectory(string path)
    {
        // Apply the protected ACL atomically at creation, not after a writable
        // directory already exists. ERROR_ALREADY_EXISTS is a hard failure.
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(ProtectedBetaStageAcl.StageSddl, 1, out IntPtr descriptor, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not prepare protected staging ACL.");
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), SecurityDescriptor = descriptor, InheritHandle = false };
            if (!CreateDirectoryW(path, ref attributes)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create exclusive protected staging directory.");
        }
        finally { _ = LocalFree(descriptor); }
    }

    internal static SafeFileHandle CreateProtectedFile(string path)=>CreateProtectedFileCore(path,allowDelete:false);

    private static SafeFileHandle CreateProtectedFileCore(string path,bool allowDelete)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(ProtectedBetaStageAcl.FileSddl, 1, out IntPtr descriptor, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not prepare protected file ACL.");
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), SecurityDescriptor = descriptor, InheritHandle = false };
            // CREATE_NEW, no sharing, overlapped + write-through + open reparse point.
            var handle = CreateFileSecure(path, allowDelete ? 0xc0030000u : 0xc0020000u, 0, ref attributes, 1, 0xc0200080, IntPtr.Zero);
            if (handle.IsInvalid) { int error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(error, "Could not create exclusive protected staging file."); }
            return handle;
        }
        finally { _ = LocalFree(descriptor); }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeFileId { public ulong VolumeSerial, IdLow, IdHigh; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileDisposition { public byte DeleteFile; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Length; public IntPtr SecurityDescriptor; [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileSecure(string path, uint access, uint share, ref SecurityAttributes security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(SafeFileHandle file);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int informationClass,out NativeFileId information,uint size);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file,int informationClass,ref FileDisposition information,uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateDirectoryW(string path, ref SecurityAttributes attributes);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, uint revision, out IntPtr descriptor, out uint size);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, uint objectType, uint securityInformation, out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr descriptor);
    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, out int elevation, int informationLength, out int returnedLength);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}

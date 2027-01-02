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

/// <summary>UNWIRED, non-executing foundation. No caller path is ever opened by
/// this privileged adapter. Future trusted bootstrap must supply the pinned key,
/// independently read protected opt-in/version/serial state, bound input transport
/// and take maintenance/replay ownership. A staged path is not a launch permit.</summary>
internal sealed class ProtectedBetaStage : IDisposable
{
    private readonly List<SafeFileHandle> _ancestors;
    private readonly SafeFileHandle _directoryHandle;
    private FileStream _installer;
    private readonly string _directory;
    private bool _disposed, _sealedForExecution;
    internal string InstallerPath { get; }
    internal SignedBetaManifest Manifest { get; }

    private ProtectedBetaStage(List<SafeFileHandle> ancestors, SafeFileHandle directoryHandle,
        string directory, FileStream installer, string installerPath, SignedBetaManifest manifest)
    {
        _ancestors = ancestors; _directoryHandle = directoryHandle; _directory = directory;
        _installer = installer; InstallerPath = installerPath; Manifest = manifest;
    }

    internal static async Task<ProtectedBetaStage> CreateAsync(SignedBetaUpdate verifier,
        ReadOnlyMemory<byte> signedBytes, ReadOnlyMemory<byte> signature, BetaReleaseIdentity expected,
        Func<ProtectedBetaInstallState> readProtectedState, Stream callerInput, CancellationToken ct = default)
    {
        if (!Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess || !IsElevatedAdminOrSystem())
            throw new UnauthorizedAccessException("Protected staging requires an elevated native Windows helper.");
        if (!callerInput.CanRead || signedBytes.Length is < 1 or > SignedBetaUpdate.MaxManifestBytes ||
            signature.Length is < 1 or > SignedBetaUpdate.MaxSignatureBytes)
            throw new InvalidDataException("Invalid signed beta input bounds.");
        byte[] manifestSnapshot = signedBytes.ToArray(), signatureSnapshot = signature.ToArray();
        // Invalid/unapproved manifests must not even create a protected directory.
        var verified = ProtectedBetaStaging.VerifyCurrent(verifier, manifestSnapshot, signatureSnapshot, expected, readProtectedState);
        ct.ThrowIfCancellationRequested();
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(programFiles) || !Path.IsPathFullyQualified(programFiles) || programFiles.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("Native local Program Files could not be verified.");
        programFiles = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programFiles));
        string root = Path.GetPathRoot(programFiles) ?? throw new IOException("Native local Program Files could not be verified.");
        if (string.Equals(root, programFiles, StringComparison.OrdinalIgnoreCase) || new DriveInfo(root).DriveType != DriveType.Fixed)
            throw new IOException("Protected staging requires a fixed local Program Files directory.");

        var ancestors = new List<SafeFileHandle>();
        SafeFileHandle? candidateHandle = null;
        FileStream? output = null;
        string? candidate = null, installerPath = null;
        bool created = false, fileCreated = false;
        try
        {
            // Open root-first, keep every handle until the protected stage is
            // disposed; no delete sharing, no following a reparse point.
            var parents = new Stack<string>();
            for (DirectoryInfo? d = new(programFiles); d is not null; d = d.Parent) parents.Push(d.FullName);
            foreach (string parent in parents) ancestors.Add(OpenPinnedDirectory(parent));
            if (!ProtectedBetaStageAcl.IsProtectedParent(ReadAcl(ancestors[^1])))
                throw new UnauthorizedAccessException("Program Files has untrusted effective write authority.");

            candidate = Path.Combine(programFiles, "Squadock-Beta-Stage-" + Guid.NewGuid().ToString("N"));
            CreateProtectedDirectory(candidate);
            created = true; // never clean up a pre-existing colliding directory
            candidateHandle = OpenPinnedDirectory(candidate);
            if (!ProtectedBetaStageAcl.IsExactStage(ReadAcl(candidateHandle)))
                throw new UnauthorizedAccessException("Candidate directory ACL is not the expected protected ACL.");
            string name = verified.Installer.Name;
            if (Path.GetFileName(name) != name || name.Contains(':') || name.Contains('\\') || name.Contains('/'))
                throw new InvalidDataException("Unsafe signed installer filename.");
            installerPath = Path.Combine(candidate, name);
            // Explicit protected owner and ACL on the FILE as well. Inheriting
            // a directory ACL alone can leave a split-token administrator's
            // individual SID as owner, giving its normal token WRITE_DAC.
            var fileHandle = CreateProtectedFile(installerPath);
            fileCreated = true;
            try
            {
                if (!GetFileInformationByHandle(fileHandle, out var fileInfo)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if ((fileInfo.Attributes & 0x410) != 0 || fileInfo.Links != 1 || !ProtectedBetaStageAcl.IsExactFile(ReadAcl(fileHandle)))
                    throw new UnauthorizedAccessException("Candidate file is not a single ordinary protected file.");
                output = new FileStream(fileHandle, FileAccess.ReadWrite, 65536, isAsync: true);
            }
            catch { fileHandle.Dispose(); throw; }
            var copied = await ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifestSnapshot, signatureSnapshot,
                expected, readProtectedState, callerInput, output, ct).ConfigureAwait(false);
            output.Flush(flushToDisk: true);
            // Verify destination bytes again after durable flush while the exclusive
            // file handle and protected pinned directory handles are still owned.
            output.Position = 0;
            using var finalRead = CancellationTokenSource.CreateLinkedTokenSource(ct);
            finalRead.CancelAfter(TimeSpan.FromMinutes(10));
            var hash = await SHA256.HashDataAsync(output, finalRead.Token).ConfigureAwait(false);
            if (output.Length != copied.Installer.Size || !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(copied.Sha256), hash))
                throw new CryptographicException("Protected destination hash mismatch.");
            var final = ProtectedBetaStaging.VerifyCurrent(verifier, manifestSnapshot, signatureSnapshot, expected, readProtectedState);
            if (final != copied) throw new CryptographicException("Protected manifest changed during verification.");
            ct.ThrowIfCancellationRequested();
            output.Position = 0;
            return new(ancestors, candidateHandle, candidate, output, installerPath, final);
        }
        catch
        {
            output?.Dispose();
            if (fileCreated && installerPath is not null) DeleteFileBestEffort(installerPath);
            candidateHandle?.Dispose();
            if (created && candidate is not null) DeleteEmptyDirectoryBestEffort(candidate);
            foreach (var handle in ancestors.AsEnumerable().Reverse()) handle.Dispose();
            throw;
        }
    }

    /// <summary>Repeat the exact protected-copy checks while the original file
    /// and directory handles remain held, before each affirmative lease reply
    /// and after voluntary process exit but BEFORE durable Stage burns the serial.
    /// No new file, path lookup, execution or journal mutation is performed.</summary>
    internal async Task<bool> ReverifyBeforeJournalStageAsync(SignedBetaUpdate verifier,ReadOnlyMemory<byte> signedBytes,
        ReadOnlyMemory<byte> signature,BetaReleaseIdentity expected,Func<ProtectedBetaInstallState> readProtectedState,CancellationToken ct=default)
    {
        if(_disposed || _sealedForExecution || !IsElevatedAdminOrSystem() || signedBytes.Length is <1 or >SignedBetaUpdate.MaxManifestBytes ||
            signature.Length is <1 or >SignedBetaUpdate.MaxSignatureBytes) return false;
        byte[] manifestSnapshot=signedBytes.ToArray(), signatureSnapshot=signature.ToArray();
        try
        {
            var current=ProtectedBetaStaging.VerifyCurrent(verifier,manifestSnapshot,signatureSnapshot,expected,readProtectedState);
            if(current!=Manifest || _ancestors.Count==0 || _ancestors.Any(handle=>handle.IsClosed || handle.IsInvalid ||
                !GetFileInformationByHandle(handle,out FileInformation info) || (info.Attributes&0x410)!=0x10) ||
                !ProtectedBetaStageAcl.IsProtectedParent(ReadAcl(_ancestors[^1])) ||
                !GetFileInformationByHandle(_directoryHandle,out FileInformation directoryInfo) || (directoryInfo.Attributes&0x410)!=0x10 ||
                !ProtectedBetaStageAcl.IsExactStage(ReadAcl(_directoryHandle)) ||
                !GetFileInformationByHandle(_installer.SafeFileHandle,out FileInformation fileInfo) || (fileInfo.Attributes&0x410)!=0 || fileInfo.Links!=1 ||
                !ProtectedBetaStageAcl.IsExactFile(ReadAcl(_installer.SafeFileHandle)) || _installer.Length!=current.Installer.Size) return false;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(10));
            _installer.Position=0;
            var hash=await SHA256.HashDataAsync(_installer,timeout.Token).ConfigureAwait(false);
            if(!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(current.Sha256),hash)) return false;
            timeout.Token.ThrowIfCancellationRequested();
            return ProtectedBetaStaging.VerifyCurrent(verifier,manifestSnapshot,signatureSnapshot,expected,readProtectedState)==current;
        }
        catch(Exception) { return false; }
        finally { if(!_disposed) _installer.Position=0; }
    }

    /// <summary>UNWIRED future execution lease. Require an exact durably committed
    /// Installing phase before sealing the file. Reopen only this stage's own
    /// protected path as a read/execute-share-compatible handle, compare the
    /// volume/file identity, exact ACL, link count, path and hash, then reread the
    /// protected journal and reverify the original signed pending package. The
    /// pinned directory handles and read handle deny replacement/write/delete.
    /// A sealed read lease still does NOT start a process; actual Windows loader
    /// sharing compatibility and maintenance/rollback checks are activation gates.</summary>
    internal async Task<PreparedExecutionLease> SealForFutureExecutionAsync(ProtectedBetaJournalStore journal,
        ReadOnlyMemory<byte> pinnedSpki, ReadOnlyMemory<byte> signedBytes, ReadOnlyMemory<byte> signature,
        BetaReleaseIdentity expected, CancellationToken ct=default)
    {
        if (_disposed || _sealedForExecution || !IsElevatedAdminOrSystem()) throw new UnauthorizedAccessException("Protected installer cannot be sealed.");
        var before=BetaJournalCommit.Read(journal);
        if (before.State.Transaction is not { Phase: BetaJournalPhase.Installing } tx)
            throw new InvalidOperationException("Protected Installing journal phase must be durably committed before sealing.");
        byte[] manifestSnapshot=signedBytes.ToArray(), signatureSnapshot=signature.ToArray(), pin=pinnedSpki.ToArray();
        var artifact=BetaJournalPackageVerification.ReverifyPendingTarget(before.State,pin,manifestSnapshot,signatureSnapshot,expected,Manifest.PayloadClosureSha256);
        if (artifact!=tx.Target || artifact.InstallerSha256!=Manifest.Sha256 || artifact.InstallerSize!=Manifest.Installer.Size)
            throw new CryptographicException("Staged installer differs from protected pending identity.");
        VerifyProtectedFile(_installer.SafeFileHandle,InstallerPath);
        if (!GetFileInformationByHandle(_installer.SafeFileHandle,out var identity)) throw new Win32Exception(Marshal.GetLastWin32Error());
        _installer.Flush(flushToDisk:true);
        // Exclusive writer cannot coexist with the loader. Seal while the
        // private admin/System directory and ancestor handles remain pinned.
        _sealedForExecution=true;
        _installer.Dispose();
        var read=CreateFileW(InstallerPath,0x80020000,1,IntPtr.Zero,3,0x40200000,IntPtr.Zero); // read + READ_CONTROL, share READ only, open reparse point/overlapped
        if (read.IsInvalid) { int error=Marshal.GetLastWin32Error(); read.Dispose(); throw new Win32Exception(error,"Could not seal protected installer read handle."); }
        try
        {
            VerifyProtectedFile(read,InstallerPath);
            if (GetFileType(read)!=1 || !GetFileInformationByHandle(read,out var after) || identity.VolumeSerial!=after.VolumeSerial ||
                identity.IndexHigh!=after.IndexHigh || identity.IndexLow!=after.IndexLow)
                throw new UnauthorizedAccessException("Protected installer file identity changed during sealing.");
            _installer=new FileStream(read,FileAccess.Read,65536,isAsync:true);
        }
        catch { read.Dispose(); throw; }
        var lease=new PreparedExecutionLease(this,journal,before,pin,manifestSnapshot,signatureSnapshot,expected,artifact);
        await lease.VerifyFreshAsync(ct).ConfigureAwait(false);
        return lease;
    }

    /// <summary>Internal held read lease; not a launch permit. The future helper
    /// must keep the owner alive through actual installer completion and recheck
    /// all-session/maintenance authorization immediately before any execution.</summary>
    internal sealed class PreparedExecutionLease
    {
        private readonly ProtectedBetaStage _stage;
        private readonly ProtectedBetaJournalStore _journal;
        private readonly BetaJournalReadResult _expectedJournal;
        private readonly byte[] _pin,_manifest,_signature;
        private readonly BetaReleaseIdentity _expected;
        internal JournalArtifact Artifact { get; }
        internal string InstallerPath => _stage.InstallerPath;
        internal PreparedExecutionLease(ProtectedBetaStage stage,ProtectedBetaJournalStore journal,BetaJournalReadResult expectedJournal,
            byte[] pin,byte[] manifest,byte[] signature,BetaReleaseIdentity expected,JournalArtifact artifact)
        { _stage=stage; _journal=journal; _expectedJournal=expectedJournal; _pin=pin; _manifest=manifest; _signature=signature; _expected=expected; Artifact=artifact; }
        internal async Task VerifyFreshAsync(CancellationToken ct=default)
        {
            if (_stage._disposed || !_stage._sealedForExecution || !_stage._installer.CanRead || _stage._installer.CanWrite || !IsElevatedAdminOrSystem())
                throw new UnauthorizedAccessException("Protected read lease unavailable.");
            if (_stage._ancestors.Count==0 || _stage._ancestors.Any(handle=>handle.IsClosed || handle.IsInvalid ||
                !GetFileInformationByHandle(handle,out FileInformation info) || (info.Attributes&0x410)!=0x10) ||
                !ProtectedBetaStageAcl.IsProtectedParent(ReadAcl(_stage._ancestors[^1])) ||
                !GetFileInformationByHandle(_stage._directoryHandle,out FileInformation dir) || (dir.Attributes&0x410)!=0x10 ||
                !ProtectedBetaStageAcl.IsExactStage(ReadAcl(_stage._directoryHandle))) throw new UnauthorizedAccessException("Protected directories changed.");
            VerifyProtectedFile(_stage._installer.SafeFileHandle,_stage.InstallerPath);
            var current=BetaJournalCommit.Read(_journal);
            if (current!=_expectedJournal || current.State.Transaction?.Phase!=BetaJournalPhase.Installing ||
                BetaJournalPackageVerification.ReverifyPendingTarget(current.State,_pin,_manifest,_signature,_expected,Artifact.PayloadClosureSha256)!=Artifact)
                throw new CryptographicException("Pending protected installer authorization changed.");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(10));
            _stage._installer.Position=0;
            try
            {
                var hash=await SHA256.HashDataAsync(_stage._installer,timeout.Token).ConfigureAwait(false);
                if (_stage._installer.Length!=Artifact.InstallerSize || !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(Artifact.InstallerSha256),hash))
                    throw new CryptographicException("Protected read lease content changed.");
                timeout.Token.ThrowIfCancellationRequested();
                current=BetaJournalCommit.Read(_journal);
                if (current!=_expectedJournal || BetaJournalPackageVerification.ReverifyPendingTarget(current.State,_pin,_manifest,_signature,_expected,Artifact.PayloadClosureSha256)!=Artifact)
                    throw new CryptographicException("Protected installer authorization changed during final hash.");
            }
            finally { _stage._installer.Position=0; }
        }
    }

    // No method opens or starts the installer. Disposal drops only the exact
    // create-new file and empty directory; never recursively removes content.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _installer.Dispose();
        DeleteFileBestEffort(InstallerPath);
        _directoryHandle.Dispose();
        DeleteEmptyDirectoryBestEffort(_directory);
        foreach (var handle in _ancestors.AsEnumerable().Reverse()) handle.Dispose();
    }

    private static void DeleteFileBestEffort(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    private static void DeleteEmptyDirectoryBestEffort(string path) { try { Directory.Delete(path, recursive: false); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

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
            if ((info.Attributes & 0x410) != 0x10) throw new IOException("Staging directory is not ordinary or is a reparse point.");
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
        if ((info.Attributes & 0x410) != 0 || info.Links != 1 || !ProtectedBetaStageAcl.IsExactFile(ReadAcl(handle)))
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

    private static void CreateProtectedDirectory(string path)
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

    internal static SafeFileHandle CreateProtectedFile(string path)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(ProtectedBetaStageAcl.FileSddl, 1, out IntPtr descriptor, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not prepare protected file ACL.");
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), SecurityDescriptor = descriptor, InheritHandle = false };
            // CREATE_NEW, no sharing, overlapped + write-through + open reparse point.
            var handle = CreateFileSecure(path, 0xc0020000, 0, ref attributes, 1, 0xc0200080, IntPtr.Zero);
            if (handle.IsInvalid) { int error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(error, "Could not create exclusive protected staging file."); }
            return handle;
        }
        finally { _ = LocalFree(descriptor); }
    }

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

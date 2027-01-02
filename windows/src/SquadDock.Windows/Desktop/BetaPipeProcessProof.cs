// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>UNWIRED future beta pipe peer proof. The caller must pass the actual
/// expected process handle from its authorized launch context, not open a PID
/// obtained from IPC. All queries are read-only; denial fails closed.</summary>
internal sealed partial class BetaPipeProcessProof : IDisposable
{
    private const string InstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F9DAEA0-04C5-4A3F-9D1A-EE07D87A5A9A}_is1";
    private const string AdminSid = "S-1-5-32-544", SystemSid = "S-1-5-18";
    private const string TrustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
    private const uint RegistryMutatingRights = 0x500d0026; // GenericWrite/All, DELETE, WRITE_DAC/OWNER, registry mutate
    private const uint QueryAndSynchronize = 0x00101000, WaitTimeout = 258;
    private readonly SafeProcessHandle _process;
    private readonly List<SafeFileHandle> _files = new();
    private readonly List<RegistryKey> _registry = new();
    private readonly string _expectedImage, _expectedDirectory;
    private int _programFilesIndex;
    private bool _disposed;
    internal BetaPipePeerExpectation Expectation { get; }

    private BetaPipeProcessProof(SafeProcessHandle process, BetaPipePeerExpectation expectation)
    {
        _process = process; Expectation = expectation;
        try
        {
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess ||
                !BetaPipePeerPolicy.IsCanonicalUserSid(expectation.AuthorizedNormalSid) || expectation.ExpectedPid == 0 || expectation.SessionId == 0)
                throw new UnauthorizedAccessException("Invalid beta updater process context.");
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                throw new UnauthorizedAccessException("Native Program Files is not a verified local path.");
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            string drive = Path.GetPathRoot(root) ?? throw new IOException("Missing Program Files root.");
            if (string.Equals(root,drive,StringComparison.OrdinalIgnoreCase) || new DriveInfo(drive).DriveType != DriveType.Fixed)
                throw new UnauthorizedAccessException("Native Program Files is not on a fixed local drive.");
            // The machine uninstall registration always identifies the app.
            // The elevated helper has a separate fixed protected sibling and
            // runtime so an app installer need not replace a running helper.
            _expectedDirectory = Path.Combine(root,"Squadock");
            var (imageDirectory,imageName) = expectation.Role switch
            {
                BetaPipePeerRole.NormalInteractiveUser => (_expectedDirectory,"Squadock.Windows.exe"),
                BetaPipePeerRole.ElevatedInteractiveAdministrator or BetaPipePeerRole.NormalManualRepair => (Path.Combine(root,"Squadock-Beta-Helper"),"Squadock.UpdateHelper.exe"),
                _ => throw new UnauthorizedAccessException("Unknown installed beta peer role.")
            };
            _expectedImage = Path.Combine(imageDirectory,imageName);
            // Hold each ordinary ancestor, directory and executable, denying
            // rename/delete; the image additionally denies writes while held.
            // Independent helper enrollment/closure verification is still required.
            var ancestors = new Stack<string>();
            for (DirectoryInfo? d = new(imageDirectory); d is not null; d = d.Parent) ancestors.Push(d.FullName);
            while (ancestors.TryPop(out string? parent))
            {
                if (string.Equals(parent,root,StringComparison.OrdinalIgnoreCase)) _programFilesIndex = _files.Count;
                _files.Add(OpenPinned(parent,true));
            }
            _files.Add(OpenPinned(_expectedImage,false));
            if (_programFilesIndex <= 0 || !CheckFileProtection()) throw new UnauthorizedAccessException("Installed beta updater image is not protected.");
            _registry.Add(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64));
            string path = "";
            foreach (string part in InstallKey.Split('\\'))
            {
                path = path.Length == 0 ? part : path + "\\" + part;
                _registry.Add(_registry[0].OpenSubKey(path, writable:false) ?? throw new UnauthorizedAccessException("Registered installation is unavailable."));
            }
            if (!CheckRegisteredInstall()) throw new UnauthorizedAccessException("Registered installation is not protected or does not match the fixed image.");
            if (!Verify(() => Expectation.ExpectedPid)) throw new UnauthorizedAccessException("Beta updater expected process identity was not verified.");
        }
        catch { Dispose(); throw; }
    }

    internal static BetaPipeProcessProof HoldCurrent(BetaPipePeerRole role)
    {
        var handle = OpenProcess(QueryAndSynchronize,false,checked((uint)Environment.ProcessId));
        if (handle.IsInvalid) { int error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(error); }
        try
        {
            var token = ObserveToken(handle);
            var expected = new BetaPipePeerExpectation(checked((uint)Environment.ProcessId),token.TokenSessionId,
                token.UserSid ?? "",role);
            // Ownership transfers to the proof; on any failed constructor it is closed.
            return new(handle,expected);
        }
        catch { handle.Dispose(); throw; }
    }

    internal static BetaPipeProcessProof HoldExpected(SafeProcessHandle expectedProcess, BetaPipePeerExpectation expected)
    {
        if (expectedProcess.IsClosed || expectedProcess.IsInvalid) throw new UnauthorizedAccessException("Missing held expected beta process.");
        // Duplicate an already-held expected process object, never open a
        // caller-controlled numeric PID for a peer. Duplicate is non-inheritable.
        IntPtr current=GetCurrentProcess();
        if (!DuplicateHandle(current,expectedProcess,current,out SafeProcessHandle copy,0,false,2))
            throw new Win32Exception(Marshal.GetLastWin32Error(),"Could not hold expected beta peer process.");
        return new(copy,expected);
    }
    // Narrow exception to HoldExpected's actual launch handle requirement:
    // this is an already-held, ACL-verified local pipe server endpoint. Open
    // only its independently kernel-reported PID with query/sync, then recheck.
    internal static BetaPipeProcessProof HoldKernelNormalPeer(SafePipeHandle pipe,BetaPipePeerExpectation expected)
    {
        if(expected.Role!=BetaPipePeerRole.NormalInteractiveUser||expected.ExpectedPid==0)
            throw new UnauthorizedAccessException("Invalid kernel normal peer expectation.");
        BetaPipeNative.VerifyHandle(pipe,expected.AuthorizedNormalSid);
        uint pid=BetaPipeNative.ServerPid(pipe);
        if(pid==0||pid!=expected.ExpectedPid)throw new UnauthorizedAccessException("Kernel normal peer changed.");
        var handle=OpenProcess(QueryAndSynchronize,false,pid);
        if(handle.IsInvalid){int error=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(error);}
        BetaPipeProcessProof? result=null;
        try
        {
            result=new(handle,expected);
            if(!result.Verify(()=>BetaPipeNative.ServerPid(pipe)))throw new UnauthorizedAccessException("Held kernel normal peer continuity failed.");
            return result;
        }
        catch{if(result is not null)result.Dispose();else handle.Dispose();throw;}
    }
    // Elevated repair dispatch opens only the kernel-reported connected
    // repair server PID after strict correlation match, never a commandline
    // PID by itself. Retain the actual process object and recheck endpoint.
    internal static BetaPipeProcessProof HoldKernelRepairPeer(SafePipeHandle pipe,BetaPipePeerExpectation expected)
    {
        BetaPipeNative.VerifyHandle(pipe,expected.AuthorizedNormalSid);
        uint kernelPid=BetaPipeNative.ServerPid(pipe);
        if(expected.Role!=BetaPipePeerRole.NormalManualRepair || kernelPid==0 || kernelPid!=expected.ExpectedPid)
            throw new UnauthorizedAccessException("Repair kernel peer mismatch.");
        var handle=OpenProcess(QueryAndSynchronize,false,kernelPid);
        if(handle.IsInvalid){int error=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(error);}
        BetaPipeProcessProof? proof=null;
        try
        {
            proof=new(handle,expected);
            if(!proof.Verify(()=>BetaPipeNative.ServerPid(pipe))) throw new UnauthorizedAccessException("Repair kernel peer identity changed.");
            return proof;
        }
        catch{if(proof is not null)proof.Dispose();else handle.Dispose();throw;}
    }
    internal static uint PidOf(SafeProcessHandle expectedProcess) => GetProcessId(expectedProcess);

    internal bool Verify(Func<uint> kernelPeerPid)
    {
        if (_disposed) return false;
        try
        {
            uint first=kernelPeerPid();
            uint pid=GetProcessId(_process);
            if (pid != Expectation.ExpectedPid || first != pid || !Alive(_process) || !ProcessIdToSessionId(pid,out uint processSession)) return false;
            var token=ObserveToken(_process);
            var image=new StringBuilder(32768); uint chars=(uint)image.Capacity;
            bool path=QueryFullProcessImageNameW(_process,0,image,ref chars) && chars>0 &&
                string.Equals(image.ToString(),_expectedImage,StringComparison.OrdinalIgnoreCase);
            bool protectedImage=path && CheckFileProtection();
            bool registry=CheckRegisteredInstall();
            uint last=kernelPeerPid();
            return BetaPipePeerPolicy.Allows(Expectation, token with
            {
                KernelPeerPidBefore=first, KernelPeerPidAfter=last, HeldProcessPid=GetProcessId(_process),
                ExpectedProcessHandleHeld=!_process.IsClosed && !_process.IsInvalid,
                ProcessAlive=Alive(_process), ProcessSessionId=processSession,
                ProtectedInstalledImage=protectedImage, RegisteredInstallIdentity=registry,
                NoReparseVerified=protectedImage // all ancestor/file handles have been pinned and checked
            });
        }
        catch (Exception) { return false; }
    }

    // Only the held expected normal process is observed. No process is closed,
    // killed or restarted. A normal exit code is necessary but not sufficient;
    // the lease state and trusted independent post-exit gates are also required.
    internal Task<bool> WaitForHeldNormalExitAsync(CancellationToken ct)=>WaitForHeldExitCoreAsync(BetaPipePeerRole.NormalInteractiveUser,ct);
    internal Task<bool> WaitForHeldRepairExitAsync(CancellationToken ct)=>WaitForHeldExitCoreAsync(BetaPipePeerRole.NormalManualRepair,ct);
    private async Task<bool> WaitForHeldExitCoreAsync(BetaPipePeerRole role,CancellationToken ct)
    {
        if(_disposed || Expectation.Role!=role) return false;
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct); lifetime.CancelAfter(TimeSpan.FromSeconds(30));
        while(true)
        {
            lifetime.Token.ThrowIfCancellationRequested();
            if(_process.IsClosed || _process.IsInvalid || GetProcessId(_process)!=Expectation.ExpectedPid) return false;
            uint wait=WaitForSingleObject(_process,0);
            if(wait==0) return GetExitCodeProcess(_process,out uint exitCode) && exitCode==0;
            if(wait!=WaitTimeout) return false;
            await Task.Delay(TimeSpan.FromMilliseconds(100),lifetime.Token).ConfigureAwait(false);
        }
    }

    // Duplicate only the already-held authenticated normal process object.
    // The duplicate keeps the exit identity stable without pinning its image
    // file across installation. No numeric PID from IPC is accepted.
    internal SafeProcessHandle DuplicateCompletedNormalExit()=>DuplicateCompletedExitCore(BetaPipePeerRole.NormalInteractiveUser);
    internal SafeProcessHandle DuplicateCompletedRepairExit()=>DuplicateCompletedExitCore(BetaPipePeerRole.NormalManualRepair);
    private SafeProcessHandle DuplicateCompletedExitCore(BetaPipePeerRole role)
    {
        if(_disposed || Expectation.Role!=role ||
            !CompletedNormalExit(_process,Expectation.ExpectedPid))
            throw new UnauthorizedAccessException("Authenticated normal process has not exited normally.");
        IntPtr current=GetCurrentProcess();
        if(!DuplicateHandle(current,_process,current,out SafeProcessHandle copy,0,false,2))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if(!CompletedNormalExit(copy,Expectation.ExpectedPid)) { copy.Dispose(); throw new UnauthorizedAccessException("Held normal exit identity unavailable."); }
        return copy;
    }
    internal static bool CompletedNormalExit(SafeProcessHandle handle,uint expectedPid)
        => !handle.IsClosed && !handle.IsInvalid && GetProcessId(handle)==expectedPid &&
           WaitForSingleObject(handle,0)==0 && GetExitCodeProcess(handle,out uint exitCode) && exitCode==0;

    private bool CheckFileProtection()
    {
        if(_files.Count<3) return false;
        for(int i=0;i<_files.Count;i++)
        {
            var file=_files[i]; bool directory=i!=_files.Count-1;
            if(file.IsClosed || file.IsInvalid || !GetFileInformationByHandle(file,out FileInformation info) ||
                (info.Attributes&0x410)!=(directory?0x10u:0u) || (!directory && info.Links!=1)) return false;
            if(i>=_programFilesIndex && !ProtectedBetaStageAcl.IsProtectedParent(ReadAcl(file,1))) return false;
        }
        return true;
    }

    private bool CheckRegisteredInstall()
    {
        var key=_registry[^1];
        return _registry.Skip(1).All(k=>IsProtectedRegistry(ReadAcl(k.Handle,4))) &&
            key.GetValueKind("InstallLocation")==RegistryValueKind.String &&
            key.GetValue("InstallLocation",null,RegistryValueOptions.DoNotExpandEnvironmentNames) is string location &&
            string.Equals(Path.TrimEndingDirectorySeparator(location),_expectedDirectory,StringComparison.OrdinalIgnoreCase);
    }

    private static bool TrustedOwner(SecurityIdentifier? sid) => sid?.Value is AdminSid or SystemSid or TrustedInstallerSid;
    private static bool IsProtectedRegistry(RawSecurityDescriptor descriptor)
    {
        if (!TrustedOwner(descriptor.Owner) || !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent) || descriptor.DiscretionaryAcl is not { } acl) return false;
        foreach (GenericAce ace in acl)
        {
            if (ace.AceFlags.HasFlag(AceFlags.InheritOnly)) continue;
            if (ace is not CommonAce common || common.IsCallback) return false;
            if (common.AceQualifier==AceQualifier.AccessDenied) continue;
            if (common.AceQualifier!=AceQualifier.AccessAllowed ||
                ((unchecked((uint)common.AccessMask)&RegistryMutatingRights)!=0 && !TrustedOwner(common.SecurityIdentifier))) return false;
        }
        return true;
    }

    private static bool Alive(SafeProcessHandle process) => WaitForSingleObject(process,0)==WaitTimeout;
    private static BetaPipePeerObservation ObserveToken(SafeProcessHandle process)
    {
        const uint tokenQuery=8;
        if (!OpenProcessToken(process,tokenQuery,out SafeAccessTokenHandle token)) throw new Win32Exception(Marshal.GetLastWin32Error());
        using(token) return ObserveToken(token);
    }
    private static BetaPipePeerObservation ObserveToken(SafeAccessTokenHandle token)
    {
            int type=ReadTokenInt(token,8), session=ReadTokenInt(token,12), elevated=ReadTokenInt(token,20), container=ReadTokenInt(token,29);
            if(session<0 || elevated is not (0 or 1) || container is not (0 or 1)) throw new UnauthorizedAccessException("Unknown process token role.");
            // Read only TOKEN_QUERY on the primary process token. No duplication
            // to impersonation tokens or impersonation of the elevated process.
            string user=ReadTokenUser(token);
            var groups=ReadTokenGroups(token);
            bool Enabled(string sid)=>groups.Any(g=>g.Sid==sid && (g.Attributes&0x14)==0x04);
            bool service=groups.Any(g=>g.Sid=="S-1-5-6") || !BetaPipePeerPolicy.IsCanonicalUserSid(user);
            return new BetaPipePeerObservation
            {
                UserSid=user, TokenSessionId=checked((uint)session), PrimaryToken=type==1,
                TokenRoleKnown=true, InteractiveUser=Enabled("S-1-5-4") && Enabled("S-1-5-11"),
                NotServiceOrSystem=!service, NotAppContainer=container==0, Elevated=elevated==1,
                AdministratorEnabled=Enabled(AdminSid)
            };
    }
    private static string ReadTokenUser(SafeAccessTokenHandle token)
    {
        IntPtr buffer=ReadTokenBuffer(token,1,out int length);
        try
        {
            if(length<Marshal.SizeOf<SidAndAttributes>()) throw new InvalidDataException("Invalid token user.");
            return ReadBoundedSid(Marshal.PtrToStructure<SidAndAttributes>(buffer).Sid,buffer,length);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    private static List<(string Sid,uint Attributes)> ReadTokenGroups(SafeAccessTokenHandle token)
    {
        IntPtr buffer=ReadTokenBuffer(token,2,out int length);
        try
        {
            if(length<sizeof(int)) throw new InvalidDataException("Invalid token group list.");
            int count=Marshal.ReadInt32(buffer), offset=Marshal.OffsetOf<TokenGroupsHeader>(nameof(TokenGroupsHeader.First)).ToInt32(), size=Marshal.SizeOf<SidAndAttributes>();
            if(count<0 || count>1024 || (long)offset+(long)count*size>length) throw new InvalidDataException("Invalid token group list bounds.");
            var groups=new List<(string,uint)>(count);
            for(int i=0;i<count;i++)
            {
                var group=Marshal.PtrToStructure<SidAndAttributes>(IntPtr.Add(buffer,offset+i*size));
                groups.Add((ReadBoundedSid(group.Sid,buffer,length),group.Attributes));
            }
            return groups;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    private static string ReadBoundedSid(IntPtr sid,IntPtr buffer,int length)
    {
        long offset=sid.ToInt64()-buffer.ToInt64();
        if(offset<0 || offset>length-8) throw new InvalidDataException("Invalid token SID pointer.");
        int size=8+4*Marshal.ReadByte(sid,1);
        if(size>68 || offset+size>length) throw new InvalidDataException("Invalid token SID size.");
        byte[] binary=new byte[size]; Marshal.Copy(sid,binary,0,size);
        return new SecurityIdentifier(binary,0).Value;
    }
    private static IntPtr ReadTokenBuffer(SafeAccessTokenHandle token,int field,out int length)
    {
        _=GetTokenBuffer(token,field,IntPtr.Zero,0,out int required);
        if(required is <1 or >262144) throw new InvalidDataException("Invalid token query bounds.");
        IntPtr buffer=Marshal.AllocHGlobal(required);
        if(GetTokenBuffer(token,field,buffer,required,out length) && length>=1 && length<=required) return buffer;
        int error=Marshal.GetLastWin32Error(); Marshal.FreeHGlobal(buffer);
        throw new Win32Exception(error,"Could not query beta peer primary token.");
    }
    [StructLayout(LayoutKind.Sequential)] private struct SidAndAttributes { public IntPtr Sid; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct TokenGroupsHeader { public uint Count; public SidAndAttributes First; }
    private static int ReadTokenInt(SafeAccessTokenHandle token,int field)
    {
        if (!GetTokenInformation(token,field,out int value,sizeof(int),out int actual) || actual!=sizeof(int))
            throw new Win32Exception(Marshal.GetLastWin32Error(),"Could not query beta peer primary token.");
        return value;
    }

    private static SafeFileHandle OpenPinned(string path,bool directory)
    {
        const uint attributesAndReadControl=0x00020080, readShare=1, writeShare=2, openExisting=3, openReparse=0x00200000, backupSemantics=0x02000000;
        var handle=CreateFileW(path,attributesAndReadControl,directory?readShare|writeShare:readShare,IntPtr.Zero,openExisting,openReparse|(directory?backupSemantics:0),IntPtr.Zero);
        if(handle.IsInvalid) { int error=Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(error); }
        try
        {
            if(!GetFileInformationByHandle(handle,out FileInformation info) || (info.Attributes&0x410)!=(directory?0x10u:0u) || (!directory && info.Links!=1))
                throw new UnauthorizedAccessException("Reparse point, unexpected file type, or multiply linked beta image.");
            var resolved=new StringBuilder(32768); uint length=GetFinalPathNameByHandleW(handle,resolved,(uint)resolved.Capacity,0);
            if(length==0 || length>=resolved.Capacity || !resolved.ToString().StartsWith(@"\\?\",StringComparison.Ordinal) ||
                !string.Equals(Path.TrimEndingDirectorySeparator(resolved.ToString()[4..]),Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Pinned beta image path did not resolve exactly.");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    internal static RawSecurityDescriptor ReadAcl(SafeHandle handle,uint objectType)
    {
        uint result=GetSecurityInfo(handle,objectType,5,out _,out _,out _,out _,out IntPtr descriptor);
        if(result!=0 || descriptor==IntPtr.Zero) throw new Win32Exception((int)result,"Could not query protected beta peer ACL.");
        try
        {
            uint size=GetSecurityDescriptorLength(descriptor);
            if(size is <20 or >65536) throw new InvalidDataException("Invalid beta peer ACL bounds.");
            byte[] binary=new byte[size]; Marshal.Copy(descriptor,binary,0,(int)size); return new RawSecurityDescriptor(binary,0);
        }
        finally { _=LocalFree(descriptor); }
    }
    public void Dispose()
    {
        if(_disposed) return; _disposed=true;
        foreach(var key in _registry.AsEnumerable().Reverse()) key.Dispose();
        foreach(var file in _files.AsEnumerable().Reverse()) file.Dispose();
        _process.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] private struct FileInformation
    {
        public uint Attributes; public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;
        public uint VolumeSerial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",SetLastError=true)] private static extern SafeProcessHandle OpenProcess(uint access,[MarshalAs(UnmanagedType.Bool)] bool inherit,uint pid);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool DuplicateHandle(IntPtr source,SafeProcessHandle process,IntPtr target,out SafeProcessHandle copy,uint access,[MarshalAs(UnmanagedType.Bool)] bool inherit,uint options);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool ProcessIdToSessionId(uint process,out uint session);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint WaitForSingleObject(SafeProcessHandle handle,uint milliseconds);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint exitCode);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,StringBuilder name,ref uint size);
    [DllImport("advapi32.dll",SetLastError=true)] private static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll",SetLastError=true)] private static extern bool GetTokenInformation(SafeAccessTokenHandle token,int informationClass,out int value,int length,out int returnedLength);
    [DllImport("advapi32.dll",EntryPoint="GetTokenInformation",SetLastError=true)] private static extern bool GetTokenBuffer(SafeAccessTokenHandle token,int informationClass,IntPtr buffer,int length,out int returnedLength);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInformation information);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file,StringBuilder path,uint size,uint flags);
    [DllImport("advapi32.dll")] private static extern uint GetSecurityInfo(SafeHandle handle,uint type,uint securityInformation,out IntPtr owner,out IntPtr group,out IntPtr dacl,out IntPtr sacl,out IntPtr descriptor);
    [DllImport("advapi32.dll")] private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}

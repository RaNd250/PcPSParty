// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

internal sealed partial class BetaPipeProcessProof
{
    // Only the independently verified live original normal peer. No arbitrary
    // PID, token, linked elevated token, impersonation, or privilege adjustment.
    internal NormalHealthToken CaptureNormalHealthToken(Func<uint> kernelPeerPid)=>CaptureHealthTokenCore(BetaPipePeerRole.NormalInteractiveUser,kernelPeerPid);
    internal NormalHealthToken CaptureRepairHealthToken(Func<uint> kernelPeerPid)=>CaptureHealthTokenCore(BetaPipePeerRole.NormalManualRepair,kernelPeerPid);
    private NormalHealthToken CaptureHealthTokenCore(BetaPipePeerRole role,Func<uint> kernelPeerPid)
    {
        if (Expectation.Role != role || !Verify(kernelPeerPid))
            throw new UnauthorizedAccessException("Original live normal peer not verified.");
        const uint query=8, duplicate=2, assignPrimary=1;
        if(!OpenProcessToken(_process,query|duplicate,out var source))
            throw new Win32Exception(Marshal.GetLastWin32Error(),"Original normal token unavailable.");
        using(source)
        {
            if(!NormalTokenMatches(ObserveToken(source),Expectation))throw new UnauthorizedAccessException("Original token changed.");
            if(!DuplicateTokenEx(source,query|duplicate|assignPrimary,IntPtr.Zero,2,1,out var primary))
                throw new Win32Exception(Marshal.GetLastWin32Error(),"Normal primary token duplication denied.");
            try
            {
                if(!NormalTokenMatches(ObserveToken(primary),Expectation)||!Verify(kernelPeerPid))
                    throw new UnauthorizedAccessException("Original normal token proof changed.");
                return new NormalHealthToken(primary,Expectation);
            }
            catch{primary.Dispose();throw;}
        }
    }

    private static bool NormalTokenMatches(BetaPipePeerObservation token,BetaPipePeerExpectation expected)=>
        (expected.Role is BetaPipePeerRole.NormalInteractiveUser or BetaPipePeerRole.NormalManualRepair) && expected.SessionId!=0 &&
        token.UserSid==expected.AuthorizedNormalSid && token.TokenSessionId==expected.SessionId &&
        token.PrimaryToken && token.TokenRoleKnown && token.InteractiveUser && token.NotServiceOrSystem &&
        token.NotAppContainer && !token.Elevated && !token.AdministratorEnabled;

    /// <summary>UNWIRED one-purpose held normal token. Only fixed early offline
    /// application self-tests on the independently verified installed closure.
    /// No generic token accessor, command, argument, executable or environment
    /// supplied by IPC. Failure to create as user is a hard blocker.</summary>
    internal sealed class NormalHealthToken : IDisposable
    {
        private readonly SafeAccessTokenHandle _token;
        private readonly BetaPipePeerExpectation _peer;
        private readonly SemaphoreSlim _gate=new(1,1);
        private bool _disposed,_invalid;
        private SafeProcessHandle? _suspendedHealthChild;
        private static UncertainHealth? _uncertain;
        private sealed record UncertainHealth(SafeProcessHandle Process,SafeWaitHandle Thread,SafeWaitHandle Job,
            ProtectedInstalledClosure Closure,NormalHealthToken Token,IBetaExecutionMaintenanceLease Maintenance);
        internal static bool HasUnconfirmedHealth=>Volatile.Read(ref _uncertain) is not null;
        internal NormalHealthToken(SafeAccessTokenHandle token,BetaPipePeerExpectation peer){_token=token;_peer=peer;}
        internal bool MatchesProtectedOwner(string sid,uint session)=>
            !_disposed&&!_invalid&&_peer.AuthorizedNormalSid==sid&&_peer.SessionId==session&&
            NormalTokenMatches(ObserveToken(_token),_peer);
        internal uint? VerifyExactSuspendedChild(SafeProcessHandle child)
        {
            if(_disposed||_invalid||!ReferenceEquals(child,_suspendedHealthChild)||child.IsInvalid||child.IsClosed)return null;
            try
            {
                string app=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify),"Squadock","Squadock.Windows.exe");
                uint pid=GetProcessId(child);
                return pid!=0&&Alive(child)&&ExactHealthImage(child,app)&&NormalTokenMatches(ObserveToken(child),_peer)&&
                    ProcessIdToSessionId(pid,out uint session)&&session==_peer.SessionId ? pid : null;
            }
            catch(Exception){return null;}
        }

        internal async Task<JournalObservation> ProbeAsync(IProtectedBetaJournalStore journal,BetaJournalReadResult exactHead,
            JournalArtifact expectedArtifact,IBetaExecutionMaintenanceLease maintenance,
            Func<BetaJournalReadResult,SafeProcessHandle?,CancellationToken,Task<bool>> boundary,CancellationToken ct=default)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            ProtectedInstalledClosure? closure=null;
            try
            {
                if(_disposed||_invalid||HasUnconfirmedHealth)throw new UnauthorizedAccessException("Normal health token unavailable.");
                var state=exactHead.State;
                var tx=state.Transaction;
                bool artifactAllowed=tx is null ? expectedArtifact==state.Current :
                    tx.Id==maintenance.TransactionId && (expectedArtifact==state.Current ||
                       (tx.Phase is BetaJournalPhase.Installing or BetaJournalPhase.VerifiedInstalled && expectedArtifact==tx.Target) ||
                       (tx.Phase==BetaJournalPhase.RollbackRecovery && expectedArtifact==tx.Previous));
                if(state.AuthorizedUserSid!=_peer.AuthorizedNormalSid||maintenance.TransactionId==Guid.Empty||!artifactAllowed)
                    throw new UnauthorizedAccessException("Exact protected health transaction unavailable.");
                async Task RequireBoundary(SafeProcessHandle? suspended,CancellationToken token)
                {
                    token.ThrowIfCancellationRequested();
                    bool maintenanceOwned=suspended is null ? await maintenance.VerifyOwnedAsync(token).ConfigureAwait(false) :
                        maintenance is BetaWindowsMaintenanceLease concrete && concrete.VerifyForExactHealthProcess(this,suspended);
                    if(BetaJournalCommit.Read(journal)!=exactHead||!NormalTokenMatches(ObserveToken(_token),_peer)||
                        !maintenanceOwned||
                        !await boundary(exactHead,suspended,token).ConfigureAwait(false)||BetaJournalCommit.Read(journal)!=exactHead)
                        throw new UnauthorizedAccessException("Normal health boundary changed.");
                }
                await RequireBoundary(null,ct).ConfigureAwait(false);
                closure=ProtectedInstalledClosure.Probe(state.InstallId,expectedArtifact,expectedArtifact.PayloadClosureSha256,ct);
                string root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);
                string path=Path.Combine(root,"Squadock","Squadock.Windows.exe");
                if(!Path.IsPathFullyQualified(path)||!closure.Observation.EntireClosureVerified)
                    throw new UnauthorizedAccessException("Exact installed health path unavailable.");
                foreach(string arg in new[]{"--self-test","--self-test-native"})
                {
                    await RequireBoundary(null,ct).ConfigureAwait(false);
                    if(!await RunOneAsync(path,arg,closure,maintenance,RequireBoundary,ct).ConfigureAwait(false))
                        throw new InvalidOperationException("Normal offline application health failed or was unconfirmed.");
                }
                // Independent rehash after both jobs exit while original exact
                // closure handles remain pinned. No Healthy claim without this.
                using var second=ProtectedInstalledClosure.Probe(state.InstallId,expectedArtifact,expectedArtifact.PayloadClosureSha256,ct);
                await RequireBoundary(null,ct).ConfigureAwait(false);
                return second.Observation with { Healthy=true };
            }
            catch{_invalid=true;throw;}
            finally
            {
                if(!HasUnconfirmedHealth)closure?.Dispose();
                _gate.Release();
            }
        }

        private async Task<bool> RunOneAsync(string path,string arg,ProtectedInstalledClosure closure,
            IBetaExecutionMaintenanceLease maintenance,Func<SafeProcessHandle?,CancellationToken,Task> boundary,CancellationToken ct)
        {
            SafeProcessHandle? process=null;SafeWaitHandle? thread=null,job=null;
            bool resumeAttempted=false,complete=false,assigned=false;
            try
            {
                if(arg is not ("--self-test" or "--self-test-native"))throw new InvalidOperationException();
                string system=Environment.GetFolderPath(Environment.SpecialFolder.System,Environment.SpecialFolderOption.DoNotVerify);
                string windows=Path.GetDirectoryName(system)??throw new IOException("System path unavailable.");
                if(!Path.IsPathFullyQualified(system)||!Path.IsPathFullyQualified(windows))throw new IOException("System path unavailable.");
                // No inherited user/elevated environment, profiler/startup-hook
                // settings or PATH search. Windows Temp only for synthetic WAV.
                // No elevated reads of this normal-user temp directory.
                string temp=Path.Combine(windows,"Temp");
                var vars=new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase)
                {["SystemRoot"]=windows,["WINDIR"]=windows,["PATH"]=system,["TEMP"]=temp,["TMP"]=temp,
                    ["SystemDrive"]=Path.GetPathRoot(windows)!.TrimEnd('\\')};
                string environment=string.Join("\0",vars.Select(v=>v.Key+"="+v.Value))+"\0\0";
                job=CreateJobObjectW(IntPtr.Zero,null);
                if(job.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
                VerifyPrivateJob(job);
                var startup=new HealthStartupInfo{Cb=Marshal.SizeOf<HealthStartupInfo>()};
                var env=Marshal.StringToHGlobalUni(environment);HealthProcessInfo pi;
                try
                {
                    // CreateProcessAsUser may require unavailable privileges.
                    // Never enable privilege, substitute elevated context, use
                    // shell, explorer or a different login session.
                    if(!CreateProcessAsUserW(_token,path,new StringBuilder("\""+path+"\" "+arg),
                        IntPtr.Zero,IntPtr.Zero,false,0x08000404,env,Path.GetDirectoryName(path)!,ref startup,out pi))
                        throw new Win32Exception(Marshal.GetLastWin32Error(),"Normal-user self-test creation denied.");
                }
                finally{Marshal.FreeHGlobal(env);}
                process=new SafeProcessHandle(pi.Process,true);thread=new SafeWaitHandle(pi.Thread,true);
                if(process.IsInvalid||thread.IsInvalid||GetProcessId(process)!=pi.ProcessId||
                    !ExactHealthImage(process,path)||!Alive(process)||!NormalTokenMatches(ObserveToken(process),_peer)||
                    !ProcessIdToSessionId(pi.ProcessId,out uint session)||session!=_peer.SessionId)
                    throw new UnauthorizedAccessException("Suspended normal health process not verified.");
                if(!AssignProcessToJobObject(job,process))throw new Win32Exception(Marshal.GetLastWin32Error());
                assigned=true;
                _suspendedHealthChild=process;
                try{await boundary(process,ct).ConfigureAwait(false);}
                finally{_suspendedHealthChild=null;}
                if(!ExactHealthImage(process,path)||!Alive(process)||!NormalTokenMatches(ObserveToken(process),_peer)||
                    !IsProcessInJob(process,job,out bool member)||!member||ActiveCount(job)!=1)
                    throw new UnauthorizedAccessException("Normal health process changed.");
                VerifyPrivateJob(job);
                ct.ThrowIfCancellationRequested();resumeAttempted=true;
                if(ResumeThread(thread)!=1)throw new Win32Exception(Marshal.GetLastWin32Error());
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(60));
                while(true)
                {
                    timeout.Token.ThrowIfCancellationRequested();uint wait=WaitForSingleObject(process,0);
                    if(wait==0&&ActiveCount(job)==0)
                    {
                        VerifyPrivateJob(job);complete=true;
                        return GetExitCodeProcess(process,out uint exit)&&exit==0;
                    }
                    if(wait is not (0 or WaitTimeout))throw new IOException("Health observation failed.");
                    await Task.Delay(100,timeout.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Only an exact never-resumed child may be terminated. No
                // termination after resume, no retry and no mistaken healthy.
                if(process is not null&&!process.IsInvalid&&!resumeAttempted)
                {
                    try
                    {
                        if(TerminateProcess(process,1)&&WaitForSingleObject(process,5000)==0&&(!assigned||ActiveCount(job!)==0))complete=true;
                    }
                    catch{ /* retain all uncertain process handles */ }
                }
                if(process is not null&&!complete&&thread is not null&&job is not null)
                {
                    Volatile.Write(ref _uncertain,new UncertainHealth(process,thread,job,closure,this,maintenance));
                    process=null;thread=null;job=null;
                }
                return false;
            }
            finally{process?.Dispose();thread?.Dispose();job?.Dispose();}
        }
        private static bool ExactHealthImage(SafeProcessHandle process,string expected)
        { var name=new StringBuilder(32768);uint size=(uint)name.Capacity;return QueryFullProcessImageNameW(process,0,name,ref size)&&string.Equals(name.ToString(),expected,StringComparison.OrdinalIgnoreCase); }
        private static uint ActiveCount(SafeWaitHandle job)
        { if(!QueryAccounting(job,1,out var info,(uint)Marshal.SizeOf<JobAccounting>(),out _))throw new Win32Exception(Marshal.GetLastWin32Error());return info.Active; }
        private static void VerifyPrivateJob(SafeWaitHandle job)
        { if(!QueryLimits(job,9,out var info,(uint)Marshal.SizeOf<JobExtendedLimits>(),out _)||(info.Basic.Flags&0x3800)!=0)throw new UnauthorizedAccessException("Health job policy unavailable."); }
        public void Dispose()
        {
            _gate.Wait();try{if(_disposed||HasUnconfirmedHealth)return;_disposed=true;_token.Dispose();}finally{_gate.Release();}
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct HealthStartupInfo
    {
        public int Cb;public IntPtr Reserved,Desktop,Title;public uint X,Y,XSize,YSize,XCountChars,YCountChars,FillAttribute,Flags;
        public ushort ShowWindow,Reserved2;public IntPtr Reserved2Ptr,StdInput,StdOutput,StdError;
    }
    [StructLayout(LayoutKind.Sequential)] private struct HealthProcessInfo {public IntPtr Process,Thread;public uint ProcessId,ThreadId;}
    [StructLayout(LayoutKind.Sequential)] private struct JobAccounting {public long User,Kernel,PeriodUser,PeriodKernel;public uint Faults,Total,Active,Terminated;}
    [StructLayout(LayoutKind.Sequential)] private struct JobBasicLimits {public long PerProcess,PerJob;public uint Flags;public UIntPtr Min,Max;public uint Active;public UIntPtr Affinity;public uint Priority,Scheduling;}
    [StructLayout(LayoutKind.Sequential)] private struct JobIo {public ulong ReadCount,WriteCount,OtherCount,ReadBytes,WriteBytes,OtherBytes;}
    [StructLayout(LayoutKind.Sequential)] private struct JobExtendedLimits {public JobBasicLimits Basic;public JobIo Io;public UIntPtr ProcessMem,JobMem,PeakProcess,PeakJob;}
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool DuplicateTokenEx(SafeAccessTokenHandle existing,uint access,IntPtr attributes,int level,int type,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]private static extern bool CreateProcessAsUserW(SafeAccessTokenHandle token,string app,StringBuilder cmd,IntPtr processAttrs,IntPtr threadAttrs,bool inherit,uint flags,IntPtr env,string cwd,ref HealthStartupInfo start,out HealthProcessInfo process);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]private static extern SafeWaitHandle CreateJobObjectW(IntPtr attributes,string? name);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool AssignProcessToJobObject(SafeWaitHandle job,SafeProcessHandle process);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool IsProcessInJob(SafeProcessHandle process,SafeWaitHandle job,[MarshalAs(UnmanagedType.Bool)]out bool member);
    [DllImport("kernel32.dll",EntryPoint="QueryInformationJobObject",SetLastError=true)]private static extern bool QueryAccounting(SafeWaitHandle job,int info,out JobAccounting data,uint size,out uint returned);
    [DllImport("kernel32.dll",EntryPoint="QueryInformationJobObject",SetLastError=true)]private static extern bool QueryLimits(SafeWaitHandle job,int info,out JobExtendedLimits data,uint size,out uint returned);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern uint ResumeThread(SafeWaitHandle thread);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool TerminateProcess(SafeProcessHandle process,uint exit);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Internal trusted adapters only: a held protected package lease with
/// exact transaction/purpose binding and a verified local loader path. No IPC
/// or unprivileged caller supplies this path or any invocation arguments.</summary>
internal interface IWindowsBetaExecutionFileLease : IBetaPreparedPackageLease
{
    string ProtectedInstallerPath { get; }
    Guid TransactionId { get; }
    BetaProtectedExecutionPurpose Purpose { get; }
}

/// <summary>UNWIRED execution primitive. Only an independently authenticated
/// protected runtime may supply these ports. A durable pending journal, held
/// package and maintenance lease, and fresh local boundary proof are all required.
/// No application entry point invokes this class. No UAC, shell, restart,
/// process force-close or automatic recovery is implemented here.</summary>
internal sealed class WindowsBetaInstallerExecutor(IProtectedBetaJournalStore journal,
    Func<BetaJournalReadResult, BetaInstallerInvocation, CancellationToken, Task<bool>> reverifyExecutionBoundary)
{
    private const uint CreateSuspended = 0x00000004, CreateUnicodeEnvironment = 0x00000400;
    private const uint WaitObject0 = 0, WaitTimeout = 258, InvalidResume = uint.MaxValue;
    private const uint JobBreakawayOk = 0x800, JobSilentBreakawayOk = 0x1000, JobKillOnClose = 0x2000;
    private static readonly SemaphoreSlim Single = new(1, 1);
    // Strong process-lifetime ownership: do not let an uncertain process/job or
    // its authorization leases become collectible if the caller drops a runtime.
    // No automatic cleanup or retry. A future explicit inspection owner may
    // observe these handles; process loss leaves the durable journal pending.
    private static UnconfirmedRun? _unconfirmed;
    private bool _attempted;
    internal static bool HasUnconfirmedExecution => Volatile.Read(ref _unconfirmed) is not null;
    private sealed record UnconfirmedRun(SafeProcessHandle Process, KernelHandle Thread, KernelHandle Job,
        ExecutionScratch Scratch, IWindowsBetaExecutionFileLease Package, IBetaExecutionMaintenanceLease Maintenance,
        IProtectedBetaJournalStore Journal, BetaInstallerInvocation Invocation);

    internal async Task<BetaInstallerCompletion> ExecuteAsync(BetaInstallerInvocation invocation,
        IWindowsBetaExecutionFileLease package, IBetaExecutionMaintenanceLease maintenance, CancellationToken ct = default)
    {
        BetaInstallerCompletion Result(bool exact, bool stopped, int? code) => new(invocation.TransactionId,
            invocation.Purpose, invocation.Artifact, exact, stopped, code);
        if (!await Single.WaitAsync(0, CancellationToken.None).ConfigureAwait(false)) return Result(false, false, null);
        SafeProcessHandle? process = null; KernelHandle? thread = null, job = null; ExecutionScratch? scratch = null;
        bool exact = false, assigned = false, resumeAttempted = false, stopped = false;
        try
        {
            if (_attempted || HasUnconfirmedExecution) return Result(false, false, null);
            _attempted = true;
            ct.ThrowIfCancellationRequested();
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess ||
                !ProtectedBetaStage.IsElevatedAdminOrSystem()) throw new UnauthorizedAccessException("Trusted elevated native beta helper required.");
            var head = BetaJournalCommit.Read(journal);
            ValidatePending(head, invocation, package, maintenance);
            string path = ExactProtectedPath(package.ProtectedInstallerPath, head, invocation);
            await RequireFreshAsync(head, invocation, package, maintenance, ct).ConfigureAwait(false);
            scratch = ExecutionScratch.Create();
            job = CreateJobObjectW(IntPtr.Zero, null); // anonymous noninheritable job
            if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create private installer job.");
            VerifyJobPolicy(job);
            await RequireFreshAsync(head, invocation, package, maintenance, ct).ConfigureAwait(false);
            if (!string.Equals(path, ExactProtectedPath(package.ProtectedInstallerPath, head, invocation), StringComparison.Ordinal))
                throw new UnauthorizedAccessException("Protected installer path changed.");
            scratch.Verify();
            ct.ThrowIfCancellationRequested();
            // Fixed argument tokens from BetaInstallerInvocation, not caller
            // strings. lpApplicationName explicitly names the authenticated file;
            // no shell, SearchPath, file association, runas verb or inherited handles.
            string command = "\"" + path + "\" " + string.Join(" ", invocation.Arguments);
            var startup = new StartupInfo { Cb = Marshal.SizeOf<StartupInfo>() };
            var environment = scratch.EnvironmentBlock();
            IntPtr env = Marshal.StringToHGlobalUni(environment);
            ProcessInformation pi;
            try
            {
                if (!CreateProcessW(path, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, false,
                    CreateSuspended | CreateUnicodeEnvironment, env, scratch.Path, ref startup, out pi))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create suspended protected installer.");
            }
            finally { Marshal.FreeHGlobal(env); }
            process = new SafeProcessHandle(pi.Process, true); thread = new KernelHandle(pi.Thread);
            if (process.IsInvalid || thread.IsInvalid || pi.ProcessId == 0 || GetProcessId(process) != pi.ProcessId ||
                !ExactProcessImage(process, path) || WaitForSingleObject(process, 0) != WaitTimeout)
                throw new UnauthorizedAccessException("Suspended installer process identity could not be established.");
            exact = true;
            // The primary thread has not run. Assign the process to a private job
            // BEFORE any resume; failed/nested-job assignment never falls back to
            // uncontained execution. No breakaway or kill-on-close limits enabled.
            if (!AssignProcessToJobObject(job, process)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not contain suspended installer in private job.");
            assigned = true;
            if (!IsProcessInJob(process, job, out bool member) || !member || JobActiveCount(job) != 1)
                throw new UnauthorizedAccessException("Private installer job membership is unconfirmed.");
            VerifyJobPolicy(job);
            // Hold the exact package/maintenance/scratch/job through completion.
            // Independent helper closure and all-session checks remain mandatory
            // on this final boundary callback, not inferred from the invocation.
            await RequireFreshAsync(head, invocation, package, maintenance, ct).ConfigureAwait(false);
            scratch.Verify();
            if (!string.Equals(path, ExactProtectedPath(package.ProtectedInstallerPath, head, invocation), StringComparison.Ordinal) ||
                !ExactProcessImage(process, path) || WaitForSingleObject(process, 0) != WaitTimeout ||
                !IsProcessInJob(process, job, out member) || !member || JobActiveCount(job) != 1)
                throw new UnauthorizedAccessException("Installer identity changed before resume.");
            VerifyJobPolicy(job); ct.ThrowIfCancellationRequested();
            // Mark before calling ResumeThread. If it fails or its previous count
            // is unexpected, execution is uncertain: never terminate or retry.
            resumeAttempted = true;
            if (ResumeThread(thread) != 1) throw new Win32Exception(Marshal.GetLastWin32Error(), "Protected installer resume unconfirmed.");
            using var observation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            observation.CancelAfter(TimeSpan.FromMinutes(15));
            int? exit = await ObserveCompleteAsync(process, job, observation.Token).ConfigureAwait(false);
            // ObserveCompleteAsync only returns after both root handle signal and
            // private job ActiveProcesses zero. Job policy still disallows escape.
            stopped = true;
            return Result(exact, true, exit);
        }
        catch (Exception)
        {
            if (process is not null && !process.IsInvalid && !resumeAttempted)
            {
                // ONLY a never-resumed child created suspended by this call may
                // be terminated. No process that might have executed is killed.
                stopped = TryTerminateNeverResumed(process, assigned ? job : null);
            }
            if (process is not null && !process.IsInvalid && !stopped && thread is not null && job is not null && scratch is not null)
            {
                // Retain every ownership object on any uncertain outcome. Default
                // job has no kill-on-close; even helper loss cannot kill setup.
                Volatile.Write(ref _unconfirmed, new(process, thread, job, scratch, package, maintenance, journal, invocation));
                process = null; thread = null; job = null; scratch = null;
            }
            return Result(exact, stopped, null);
        }
        finally
        {
            // If execution is unconfirmed, handles and leases were deliberately
            // moved to the strong retained owner. Otherwise close only handles;
            // no implicit recovery or deletion of nonempty scratch content.
            process?.Dispose(); thread?.Dispose(); job?.Dispose(); scratch?.Dispose();
            Single.Release();
        }
    }

    private async Task RequireFreshAsync(BetaJournalReadResult head, BetaInstallerInvocation invocation,
        IWindowsBetaExecutionFileLease package, IBetaExecutionMaintenanceLease maintenance, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (BetaJournalCommit.Read(journal) != head) throw new InvalidOperationException("Durable beta journal changed.");
        ValidatePending(head, invocation, package, maintenance);
        if (!await package.VerifyFreshAsync(head, ct).ConfigureAwait(false) ||
            !await maintenance.VerifyOwnedAsync(ct).ConfigureAwait(false) ||
            !await reverifyExecutionBoundary(head, invocation, ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException("Protected package/maintenance/execution boundary proof failed.");
        if (BetaJournalCommit.Read(journal) != head) throw new InvalidOperationException("Durable beta journal changed during boundary check.");
        ValidatePending(head, invocation, package, maintenance);
        ct.ThrowIfCancellationRequested();
    }

    private static void ValidatePending(BetaJournalReadResult head, BetaInstallerInvocation invocation,
        IWindowsBetaExecutionFileLease package, IBetaExecutionMaintenanceLease maintenance)
    {
        var tx = head.State.Transaction;
        if (tx is null || invocation.TransactionId == Guid.Empty || tx.Id != invocation.TransactionId ||
            package.TransactionId != tx.Id || maintenance.TransactionId != tx.Id || !maintenance.AtomicInstallerHandoffVerified ||
            package.Purpose != invocation.Purpose || package.Artifact != invocation.Artifact)
            throw new UnauthorizedAccessException("Protected invocation/lease identity mismatch.");
        bool valid = invocation.Purpose switch
        {
            BetaProtectedExecutionPurpose.Update => head.State.OptedIn && tx.Phase == BetaJournalPhase.Installing && tx.Target == invocation.Artifact,
            BetaProtectedExecutionPurpose.Recovery => tx.Phase == BetaJournalPhase.RollbackRecovery && tx.Previous == invocation.Artifact,
            _ => false
        };
        if (!valid) throw new UnauthorizedAccessException("Protected pending phase does not authorize exact invocation.");
        // Defensive exact comparison; invocation itself exposes a fixed readonly
        // sequence and no arbitrary flags. No install-directory override.
        if (!invocation.Arguments.SequenceEqual(new[]{ "/SP-", "/SILENT", "/NORESTART", "/NOCLOSEAPPLICATIONS", "/NOFORCECLOSEAPPLICATIONS", "/NORESTARTAPPLICATIONS", "/RESTARTEXITCODE=3010" }, StringComparer.Ordinal))
            throw new UnauthorizedAccessException("Unexpected fixed installer arguments.");
    }

    private static string NativeProgramFiles()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("Native local Program Files unavailable.");
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string drive = Path.GetPathRoot(root) ?? "";
        if (drive.Length == 0 || string.Equals(root, drive, StringComparison.OrdinalIgnoreCase) || new DriveInfo(drive).DriveType != DriveType.Fixed)
            throw new IOException("Native Program Files must be fixed local.");
        return root;
    }
    private static string ExactProtectedPath(string path, BetaJournalReadResult head, BetaInstallerInvocation invocation)
    {
        string root = NativeProgramFiles();
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.Any(c => char.IsControl(c) || c == '"') || !string.Equals(path, Path.GetFullPath(path), StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Noncanonical protected installer path.");
        string version = GitHubUpdate.ParseVersion(invocation.Artifact.Version).ToString();
        string name = $"Squadock-{version}-Windows-x64-UNSIGNED-BETA-Setup.exe";
        string? directory = Path.GetDirectoryName(path);
        bool correct = invocation.Purpose switch
        {
            BetaProtectedExecutionPurpose.Update => directory is not null && string.Equals(Path.GetDirectoryName(directory), root, StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(Path.GetFileName(directory), @"\ASquadock-Beta-Stage-[0-9a-f]{32}\z", RegexOptions.CultureInvariant),
            BetaProtectedExecutionPurpose.Recovery => string.Equals(directory, Path.Combine(root, "Squadock-Beta-Retained",
                head.State.InstallId.ToString("N"), invocation.Artifact.Serial.ToString("D20", CultureInfo.InvariantCulture)), StringComparison.OrdinalIgnoreCase),
            _ => false
        };
        if (!correct || Path.GetFileName(path) != name) throw new UnauthorizedAccessException("Protected installer must use exact fixed candidate path.");
        return path;
    }

    private static bool ExactProcessImage(SafeProcessHandle process, string expected)
    {
        var path = new StringBuilder(32768); uint count = (uint)path.Capacity;
        return QueryFullProcessImageNameW(process, 0, path, ref count) && count > 0 && count < path.Capacity &&
            string.Equals(path.ToString(), expected, StringComparison.OrdinalIgnoreCase);
    }
    private static void VerifyJobPolicy(KernelHandle job)
    {
        if (!QueryJobLimits(job, 9 /* JobObjectExtendedLimitInformation */, out var info, (uint)Marshal.SizeOf<JobExtendedLimitInformation>(), out uint returned) ||
            returned != Marshal.SizeOf<JobExtendedLimitInformation>() ||
            (info.Basic.LimitFlags & (JobBreakawayOk | JobSilentBreakawayOk | JobKillOnClose)) != 0)
            throw new UnauthorizedAccessException("Private installer job escape/lifetime policy is unverified.");
    }
    private static uint JobActiveCount(KernelHandle job)
    {
        if (!QueryJobAccounting(job, 1 /* JobObjectBasicAccountingInformation */, out var info, (uint)Marshal.SizeOf<JobBasicAccountingInformation>(), out uint returned) ||
            returned != Marshal.SizeOf<JobBasicAccountingInformation>())
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Private installer process tree state unavailable.");
        return info.ActiveProcesses;
    }
    private static async Task<int?> ObserveCompleteAsync(SafeProcessHandle process, KernelHandle job, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            uint wait = WaitForSingleObject(process, 0);
            if (wait is not (WaitObject0 or WaitTimeout)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Exact installer process observation failed.");
            uint active = JobActiveCount(job);
            if (wait == WaitObject0 && active == 0)
            {
                VerifyJobPolicy(job);
                ct.ThrowIfCancellationRequested();
                return GetExitCodeProcess(process, out uint exitCode) ? unchecked((int)exitCode) : null;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
        }
    }
    private static bool TryTerminateNeverResumed(SafeProcessHandle process, KernelHandle? assignedJob)
    {
        try
        {
            if (WaitForSingleObject(process, 0) != WaitObject0 && !TerminateProcess(process, 0xc0000120)) return false;
            if (WaitForSingleObject(process, 5000) != WaitObject0) return false;
            return assignedJob is null || JobActiveCount(assignedJob) == 0;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Separate private scratch, never writes into immutable retained
    /// package or stage. Atomic ACL creation and pinned ancestors; cleanup only
    /// exact empty owned directory by handle, never recursive deletion.</summary>
    private sealed class ExecutionScratch : IDisposable
    {
        private readonly List<SafeFileHandle> _ancestors;
        private readonly SafeFileHandle _directory;
        private readonly NativeFileId _identity;
        internal string Path { get; }
        private readonly string _programFiles;
        private ExecutionScratch(string path, string programFiles, List<SafeFileHandle> ancestors, SafeFileHandle directory, NativeFileId identity)
        { Path=path; _programFiles=programFiles; _ancestors=ancestors; _directory=directory; _identity=identity; }
        internal static ExecutionScratch Create()
        {
            string programFiles = NativeProgramFiles();
            var ancestors = new List<SafeFileHandle>(); SafeFileHandle? directory = null;
            try
            {
                var parents = new Stack<string>(); for (DirectoryInfo? d = new(programFiles); d is not null; d=d.Parent) parents.Push(d.FullName);
                foreach (string parent in parents) ancestors.Add(ProtectedBetaStage.OpenPinnedDirectory(parent));
                if (!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(ancestors[^1]))) throw new UnauthorizedAccessException("Program Files untrusted.");
                string path = System.IO.Path.Combine(programFiles,"Squadock-Beta-Run-"+Guid.NewGuid().ToString("N"));
                if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(ProtectedBetaStageAcl.StageSddl,1,out IntPtr sd,out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    var attrs = new SecurityAttributes { Length=Marshal.SizeOf<SecurityAttributes>(), SecurityDescriptor=sd, InheritHandle=false };
                    if (!CreateDirectoryW(path,ref attrs)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create exclusive protected execution scratch.");
                }
                finally { _=LocalFree(sd); }
                directory=ProtectedBetaStage.OpenPinnedDirectory(path);
                var result=new ExecutionScratch(path,programFiles,ancestors,directory,DirectoryIdentity(directory));
                result.Verify(); return result;
            }
            catch { directory?.Dispose(); foreach(var ancestor in ancestors.AsEnumerable().Reverse()) ancestor.Dispose(); throw; }
        }
        internal void Verify()
        {
            if (_ancestors.Any(x=>x.IsClosed||x.IsInvalid) || !ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(_ancestors[^1])) ||
                _directory.IsInvalid || _directory.IsClosed || !DirectoryIdentity(_directory).Equals(_identity) || !ProtectedBetaStageAcl.IsExactStage(ProtectedBetaStage.ReadAcl(_directory)))
                throw new UnauthorizedAccessException("Protected execution scratch identity changed.");
            VerifyDirectoryPath(_directory,Path);
        }
        internal string EnvironmentBlock()
        {
            // Do not inherit caller PATH/TEMP, compatibility or runtime injection
            // environment. System directory paths come from native Windows APIs.
            string windows=KnownDirectory(GetWindowsDirectoryW), system=KnownDirectory(GetSystemDirectoryW);
            string drive=System.IO.Path.GetPathRoot(windows)!.TrimEnd('\\');
            var values=new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase)
            {
                ["SystemRoot"]=windows,["windir"]=windows,["SystemDrive"]=drive,["PATH"]=system+";"+windows,
                ["TEMP"]=Path,["TMP"]=Path,["ProgramFiles"]=_programFiles,["ProgramW6432"]=_programFiles
            };
            if(values.Any(x=>x.Value.Contains('\0'))) throw new InvalidDataException("Invalid trusted environment value.");
            return string.Join("\0",values.Select(x=>x.Key+"="+x.Value))+"\0\0";
        }
        private delegate uint NativeDirectory(StringBuilder buffer,uint size);
        private static string KnownDirectory(NativeDirectory query)
        {
            var buffer=new StringBuilder(32768);uint size=query(buffer,(uint)buffer.Capacity);
            string value=buffer.ToString();
            if(size==0||size>=buffer.Capacity||!System.IO.Path.IsPathFullyQualified(value)||value.StartsWith(@"\\",StringComparison.Ordinal)||
                new DriveInfo(System.IO.Path.GetPathRoot(value)!).DriveType!=DriveType.Fixed) throw new IOException("Trusted native system directory unavailable.");
            return System.IO.Path.GetFullPath(value);
        }
        public void Dispose()
        {
            bool safe=false; try{Verify();safe=true;}catch(Exception){} finally{_directory.Dispose();}
            if(safe)
            {
                try
                {
                    using var handle=CreateFileW(Path,0x00030080,0,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
                    if(!handle.IsInvalid && DirectoryIdentity(handle).Equals(_identity) && ProtectedBetaStageAcl.IsExactStage(ProtectedBetaStage.ReadAcl(handle)))
                    {
                        VerifyDirectoryPath(handle,Path);
                        if(!Directory.EnumerateFileSystemEntries(Path).Any())
                        { var deletion=new FileDisposition{DeleteFile=1};_=SetFileInformationByHandle(handle,4,ref deletion,(uint)Marshal.SizeOf<FileDisposition>()); }
                    }
                }
                catch(Exception){/* uncertain/nonempty protected scratch intentionally retained */}
            }
            foreach(var ancestor in _ancestors.AsEnumerable().Reverse())ancestor.Dispose();
        }
        private static NativeFileId DirectoryIdentity(SafeFileHandle handle)
        {
            if(GetFileType(handle)!=1||!GetFileInformationByHandle(handle,out var info)||(info.Attributes&0x450)!=0x10||
                !GetFileInformationByHandleEx(handle,18,out NativeFileId id,(uint)Marshal.SizeOf<NativeFileId>())) throw new IOException("Protected scratch directory identity unavailable.");
            return id;
        }
        private static void VerifyDirectoryPath(SafeFileHandle handle,string path)
        {
            var final=new StringBuilder(32768);uint n=GetFinalPathNameByHandleW(handle,final,(uint)final.Capacity,0);
            if(n==0||n>=final.Capacity||!final.ToString().StartsWith(@"\\?\",StringComparison.Ordinal)||
                !string.Equals(System.IO.Path.TrimEndingDirectorySeparator(final.ToString()[4..]),System.IO.Path.TrimEndingDirectorySeparator(path),StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Protected scratch final path changed.");
        }
    }

    private sealed class KernelHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public KernelHandle():base(true){}
        internal KernelHandle(IntPtr value):base(true)=>SetHandle(value);
        protected override bool ReleaseHandle()=>CloseHandle(handle);
    }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfo
    {
        public int Cb; public IntPtr Reserved,Desktop,Title; public int X,Y,XSize,YSize,XCountChars,YCountChars,FillAttribute,Flags;
        public ushort ShowWindow,Reserved2; public IntPtr ReservedPtr,StdInput,StdOutput,StdError;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public IntPtr Process,Thread;public uint ProcessId,ThreadId; }
    [StructLayout(LayoutKind.Sequential)] private struct JobBasicLimitInformation
    { public long PerProcessUserTimeLimit,PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize,MaximumWorkingSetSize;public uint ActiveProcessLimit; public UIntPtr Affinity;public uint PriorityClass,SchedulingClass; }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong ReadOperationCount,WriteOperationCount,OtherOperationCount,ReadTransferCount,WriteTransferCount,OtherTransferCount; }
    [StructLayout(LayoutKind.Sequential)] private struct JobExtendedLimitInformation { public JobBasicLimitInformation Basic;public IoCounters Io;public UIntPtr ProcessMemoryLimit,JobMemoryLimit,PeakProcessMemoryUsed,PeakJobMemoryUsed; }
    [StructLayout(LayoutKind.Sequential)] private struct JobBasicAccountingInformation { public long TotalUserTime,TotalKernelTime,ThisPeriodTotalUserTime,ThisPeriodTotalKernelTime;public uint TotalPageFaultCount,TotalProcesses,ActiveProcesses,TotalTerminatedProcesses; }
    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes { public int Length; public IntPtr SecurityDescriptor;[MarshalAs(UnmanagedType.Bool)] public bool InheritHandle; }
    [StructLayout(LayoutKind.Sequential)] private struct FileInformation { public uint Attributes;public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;public uint VolumeSerial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeFileId : IEquatable<NativeFileId>
    {
        public ulong VolumeSerial,Low,High;
        public readonly bool Equals(NativeFileId other)=>VolumeSerial==other.VolumeSerial&&Low==other.Low&&High==other.High;
        public override readonly bool Equals(object? other)=>other is NativeFileId id&&Equals(id);
        public override readonly int GetHashCode()=>HashCode.Combine(VolumeSerial,Low,High);
    }
    [StructLayout(LayoutKind.Sequential)] private struct FileDisposition { public byte DeleteFile; }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CreateProcessW(string application,StringBuilder command,IntPtr processAttrs,IntPtr threadAttrs,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint flags,IntPtr environment,string currentDirectory,ref StartupInfo startup,out ProcessInformation information);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern KernelHandle CreateJobObjectW(IntPtr attributes,string? name);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool AssignProcessToJobObject(KernelHandle job,SafeProcessHandle process);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsProcessInJob(SafeProcessHandle process,KernelHandle job,[MarshalAs(UnmanagedType.Bool)]out bool result);
    [DllImport("kernel32.dll",EntryPoint="QueryInformationJobObject",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryJobLimits(KernelHandle job,int infoClass,out JobExtendedLimitInformation info,uint length,out uint returned);
    [DllImport("kernel32.dll",EntryPoint="QueryInformationJobObject",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryJobAccounting(KernelHandle job,int infoClass,out JobBasicAccountingInformation info,uint length,out uint returned);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint ResumeThread(KernelHandle thread);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateProcess(SafeProcessHandle process,uint code);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,StringBuilder name,ref uint size);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CreateDirectoryW(string path,ref SecurityAttributes attrs);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string descriptor,uint revision,out IntPtr security,out uint size);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern uint GetWindowsDirectoryW(StringBuilder buffer,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern uint GetSystemDirectoryW(StringBuilder buffer,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(SafeFileHandle file);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInformation info);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int infoClass,out NativeFileId info,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file,StringBuilder path,uint size,uint flags);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool SetFileInformationByHandle(SafeFileHandle file,int infoClass,ref FileDisposition disposition,uint size);
}

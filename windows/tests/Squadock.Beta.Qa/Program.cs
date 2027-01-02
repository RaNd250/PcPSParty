// SPDX-License-Identifier: AGPL-3.0-or-later
// QA ONLY: native adapters are linked here; never deploy this harness or fixture.
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;
using SquadDock.Windows.Desktop;

internal static class Program
{
    private const string Installed = "2027.1.11.0", Next = "2027.1.12.0";
    private const string Tag = "v" + Next + "-beta.6", Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string Asset = "Squadock-" + Next + "-Windows-x64-UNSIGNED-BETA-Setup.exe";
    private const string Url = "https://github.com/RaNd250/squadock/releases/download/" + Tag + "/" + Asset;
    private static readonly BetaHelperIdentity Helper = new(2, new string('e',64));
    private static readonly List<(string Path, byte[] Bytes)> OwnedFiles = [];
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static void Require(bool condition,string detail) { if(!condition) throw new InvalidOperationException(detail); }
    private static void Check(string name) => Console.WriteLine("PASS: " + name);
    private static void Refuse(Action action,string name)
    {
        try { action(); } catch(Exception ex) when(ex is UnauthorizedAccessException or IOException or CryptographicException or InvalidOperationException or System.Security.SecurityException) { Check(name);return; }
        throw new InvalidOperationException("Unexpected success: " + name);
    }
    private static async Task RefuseAsync(Func<Task> action,string name)
    {
        try { await action(); } catch(Exception ex) when(ex is UnauthorizedAccessException or IOException or CryptographicException or InvalidOperationException) { Check(name);return; }
        throw new InvalidOperationException("Unexpected success: " + name);
    }
    private static JournalAuthorization Auth(BetaJournalState s,bool maintenance=false) =>
        new(s.Revision,s.InstallId,s.AuthorizedUserSid,s.PinnedKeySha256,true,true,true,true,true,
            maintenance?JournalMaintenance.OwnedByTransaction:JournalMaintenance.None,maintenance?s.Transaction?.Id:null,Helper);
    private static ProtectedBetaInstallState StageState(BetaJournalState s) =>
        new(s.Current.Version,s.SerialFloor,s.OptedIn,Helper);
    private static string Utc(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture);

    private static void Guard()
    {
        Require(OperatingSystem.IsWindows() && Environment.Is64BitOperatingSystem && Environment.Is64BitProcess,
            "This QA harness must run as native x64 Windows.");
        Require(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted" &&
            Environment.GetEnvironmentVariable("SQUADOCK_DISPOSABLE_BETA_QA")=="1",
            "Refusing non-disposable, non-GitHub-hosted or not explicitly opted-in runner.");
        Require(ProtectedBetaStage.IsElevatedAdminOrSystem(),"Native elevated hosted Windows runner required.");
    }

    private static async Task<int> Main(string[] args)
    {
        bool cancellationCase;
        try
        {
            Guard(); Require(args.Length==0,"No caller path or arguments accepted.");
            string? mode=Environment.GetEnvironmentVariable("SQUADOCK_DISPOSABLE_BETA_QA_CASE");
            Require(mode is null or "" or "normal" or "cancel","Unknown fixed QA case.");
            cancellationCase=mode=="cancel";
        }
        catch(Exception ex) { Console.Error.WriteLine(ex.Message);return 2; }
        string programFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);
        string directory=Path.Combine(programFiles,"Squadock-Beta-Journal");
        string fixture=Path.Combine(AppContext.BaseDirectory,"Squadock.Beta.QaFixture.exe");
        bool madeDirectory=false,madeKey=false; byte[]? expectedAnchor=null; int outcome=1;
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var software=machine.OpenSubKey("SOFTWARE",writable:true)??throw new IOException("HKLM SOFTWARE inaccessible.");
        RegistryKey? anchor=null;
        try
        {
            // Positively inspect all fixed names before creating anything; never
            // open/overwrite existing journal or app/helper enrollments or stages.
            Require(!Directory.EnumerateFileSystemEntries(programFiles).Select(Path.GetFileName)
                .Any(n=>n is not null && (n.Equals("Squadock",StringComparison.OrdinalIgnoreCase) || n.StartsWith("Squadock-Beta-",StringComparison.OrdinalIgnoreCase))),
                "Refusing pre-existing app/helper/journal/stage names.");
            Require(!software.GetSubKeyNames().Any(n=>n.Equals("SquadockBetaUpdateJournal",StringComparison.OrdinalIgnoreCase)),
                "Refusing existing protected registry anchor.");
            Require(File.Exists(fixture),"Missing fixed inert fixture EXE.");
            byte[] installer=File.ReadAllBytes(fixture);
            Require(installer.Length is > 0 and < 150_000_000,"Unexpected inactive fixture size.");
            string sid=WindowsIdentity.GetCurrent().User?.Value??throw new IOException("Runner user SID unavailable.");
            Require(ProtectedBetaJournalAnchor.EligibleReaderSid(sid),"Expected normal account SID on elevated hosted runner.");
            using var rsa=RSA.Create(3072); byte[] spki=rsa.ExportSubjectPublicKeyInfo(); string pin=Digest(spki);
            using var verifier=new SignedBetaUpdate(spki,Helper);
            var expected=new BetaReleaseIdentity(Tag,123,Commit,new(Asset,new Uri(Url),installer.LongLength));
            DateTimeOffset now=DateTimeOffset.UtcNow;
            byte[] manifest=JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string,object>
            {
                ["schema"]=2,["repository"]=GitHubUpdate.Repository,["channel"]="beta",["platform"]="windows",
                ["architecture"]="x64",["version"]=Next,["tag"]=Tag,["release_id"]=123L,["serial"]=24L,["source_commit"]=Commit,
                ["issued_utc"]=Utc(now.AddMinutes(-2)),["expires_utc"]=Utc(now.AddHours(1)),["asset"]=Asset,["url"]=Url,
                ["size"]=installer.LongLength,["sha256"]=Digest(installer),["payload_closure_sha256"]=new string('d',64),
                ["helper_protocol"]=Helper.Protocol,["helper_bundle_sha256"]=Helper.ClosureSha256
            });
            byte[] signature=rsa.SignData(manifest,HashAlgorithmName.SHA256,RSASignaturePadding.Pss);
            var verified=verifier.Verify(manifest,signature,expected,Installed,23);
            var target=JournalArtifact.FromVerifiedManifest(verified,manifest,signature);
            // Synthetic installed identity only: no installed app, key distribution or PSN.
            var installed=target with {Version=Installed,Tag="v"+Installed+"-beta.5",ReleaseId=122,Serial=23};
            var initial=BetaInstallJournal.Initialize(Guid.NewGuid(),sid,pin,installed);
            byte[] first=BetaJournalCodec.EncodeInitial(initial);
            string firstHash=BetaJournalCodec.ProposedFrameSha256(first);
            var firstHead=BetaJournalCodec.ReadChain([first],0,firstHash);
            Native.CreateDirectoryNew(directory,ProtectedBetaStageAcl.StageSddl);madeDirectory=true;
            WriteNew(Path.Combine(directory,"writer.v1.lock"),[]);
            WriteNew(Path.Combine(directory,"frame-000000.json"),first);
            anchor=Native.CreateRegistryNew(software.Handle,"SquadockBetaUpdateJournal",
                "O:BAG:BAD:P(A;;KA;;;SY)(A;;KA;;;BA)(A;;KR;;;"+sid+")");
            madeKey=true;
            byte[] initialAnchor=ProtectedBetaJournalAnchor.From(firstHead).Encode();
            anchor.SetValue(ProtectedBetaJournalStore.AnchorValue,initialAnchor,RegistryValueKind.Binary);
            Native.Flush(anchor.Handle); expectedAnchor=initialAnchor;
            Require(ProtectedBetaJournalStore.VerifyRegistry(software,anchor)==sid,"Exact owner/SID/registry ACL.");
            using(var store=ProtectedBetaJournalStore.OpenExisting())
            {
                var current=BetaJournalCommit.Read(store);
                Require(current==firstHead,"Exact enrolled initial frame and anchor.");
                Refuse(()=>{using var other=ProtectedBetaJournalStore.OpenExisting();},"exclusive journal writer lock");
                Check("protected anchor and canonical journal read");
                var normal=Native.RestrictedToken();
                using(normal)
                {
                    WindowsIdentity.RunImpersonated(normal,()=>{
                        using var normalMachine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
                        using(var read=normalMachine.OpenSubKey(ProtectedBetaJournalStore.RegistryPath,false))
                        { Require(read is not null && initialAnchor.AsSpan().SequenceEqual(ProtectedBetaJournalStore.ReadAnchorBytes(read.Handle)),"Normal enrolled SID read failed."); }
                        Refuse(()=>{using var write=normalMachine.OpenSubKey(ProtectedBetaJournalStore.RegistryPath,true)??throw new UnauthorizedAccessException();},"restricted token cannot open anchor for write");
                        Refuse(()=>{using var file=File.Open(Path.Combine(directory,"frame-000000.json"),FileMode.Open,FileAccess.Write);},"restricted token cannot write protected frame");
                    });
                }
                current=BetaJournalCommit.Commit(store,current,BetaInstallJournal.SetOptIn(current.State,Auth(current.State),true));
                TrackCommitted(store,anchor,directory,current,ref expectedAnchor);
                Require(current.State.OptedIn && current.State.Revision==1,"Opt-in durable write/readback.");
                Check("append and independently flushed anchor");
                var before=current.State;
                var tampered=(byte[])installer.Clone();tampered[^1]^=1;
                await RefuseAsync(async()=>{using var no=await ProtectedBetaStage.CreateAsync(verifier,manifest,signature,expected,()=>StageState(before),new MemoryStream(tampered));},"tampered installer rejected");
                await RefuseAsync(async()=>{using var no=await ProtectedBetaStage.CreateAsync(verifier,manifest.Append((byte)' ').ToArray(),signature,expected,()=>StageState(before),new MemoryStream(installer));},"tampered manifest rejected");
                string stagePath;
                using(var stage=await ProtectedBetaStage.CreateAsync(verifier,manifest,signature,expected,()=>StageState(before),new MemoryStream(installer)))
                {
                    stagePath=stage.InstallerPath;
                    Require(await stage.ReverifyBeforeJournalStageAsync(verifier,manifest,signature,expected,()=>StageState(before)),"Protected stage pre-journal hash check.");
                    var installedObs=new JournalObservation(before.InstallId,before.Current,true,true);
                    current=BetaJournalCommit.Commit(store,current,BetaInstallJournal.Stage(before,Auth(before),installedObs,target,Guid.NewGuid()));
                    TrackCommitted(store,anchor,directory,current,ref expectedAnchor);
                    Require(current.State.SerialFloor==24 && current.State.Transaction?.Phase==BetaJournalPhase.Staged,"Serial floor burn.");
                    current=BetaJournalCommit.Commit(store,current,BetaInstallJournal.BeginInstall(current.State,Auth(current.State,true),installedObs,target));
                    TrackCommitted(store,anchor,directory,current,ref expectedAnchor);
                    var lease=await stage.SealForFutureExecutionAsync(store,spki,manifest,signature,expected);
                    await lease.VerifyFreshAsync();
                    Require(lease.Artifact==target,"Exact protected lease identity.");
                    Refuse(()=>{using var file=File.Open(stagePath,FileMode.Open,FileAccess.Write);},"sealed handle blocks overwrite");
                    Refuse(()=>File.Delete(stagePath),"sealed handle blocks delete");
                    Check("sealed exact stage + journal lease");
                    using(var normalStage=Native.RestrictedToken())
                    WindowsIdentity.RunImpersonated(normalStage,()=>{
                        Refuse(()=>{using var file=File.Open(stagePath,FileMode.Open,FileAccess.Read);},"restricted token cannot read protected installer");
                        Refuse(()=>{using var file=File.Open(stagePath,FileMode.Open,FileAccess.Write);},"restricted token cannot write protected installer");
                    });
                    // Loader-only compatibility check. The bytes are generated
                    // from the inert fixture project and authenticated above;
                    // no installer action, UAC, actual app, or enrollment occurs.
                    using var process=Process.Start(new ProcessStartInfo(lease.InstallerPath)
                    { UseShellExecute=false,CreateNoWindow=true })??throw new IOException("Inert loader fixture could not start.");
                    using(var wait=new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                    try { await process.WaitForExitAsync(wait.Token); }
                    catch(OperationCanceledException)
                    {
                        if(!process.HasExited) { process.Kill(entireProcessTree:false);await process.WaitForExitAsync(); }
                        throw;
                    }
                    Require(process.ExitCode==0,"Inert loader fixture did not exit 0.");
                    await lease.VerifyFreshAsync();
                    Check("actual Windows loader under retained sealed read handle");
                    await RunFixtureJobAsync(store,current,lease,cancellationCase);
                }
                Require(!File.Exists(stagePath),"Owned staged file cleanup did not complete.");
                Check("exact owned staged file cleanup");
                // Fresh store read and invalid anchor are detected, not repaired.
                Require(BetaJournalCommit.Read(store)==current,"Durable exact Installing state.");
                byte[] liveAnchor=ProtectedBetaJournalStore.ReadAnchorBytes(anchor.Handle);
                anchor.SetValue(ProtectedBetaJournalStore.AnchorValue,initialAnchor,RegistryValueKind.Binary);Native.Flush(anchor.Handle);
                try { Refuse(()=>BetaJournalCommit.Read(store),"replayed anchor against newer frames rejected"); }
                finally { anchor.SetValue(ProtectedBetaJournalStore.AnchorValue,liveAnchor,RegistryValueKind.Binary);Native.Flush(anchor.Handle); }
                Require(BetaJournalCommit.Read(store)==current,"Restored exact QA anchor.");
            }
            using(var reopened=ProtectedBetaJournalStore.OpenExisting())
            { Require(BetaJournalCommit.Read(reopened).State.Transaction?.Phase==BetaJournalPhase.Installing,"Reopen must retain interrupted state."); }
            Check("reopened durable journal; no automatic recovery or execution");
            outcome=0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex);outcome=1; }
        finally
        {
            // Never recurse or remove foreign content. If cleanup can't prove
            // exact ownership leave protected residue on disposable runner.
            try
            {
                if(madeDirectory)
                {
                    Require(Directory.EnumerateFileSystemEntries(directory).ToHashSet(StringComparer.OrdinalIgnoreCase)
                        .SetEquals(OwnedFiles.Select(x=>x.Path)),"Unexpected or unproven QA journal files.");
                    using(var root=ProtectedBetaStage.OpenPinnedDirectory(directory))
                        Require(ProtectedBetaStageAcl.IsExactStage(ProtectedBetaStage.ReadAcl(root)),"QA directory cleanup ACL changed.");
                    foreach(var (path,bytes) in OwnedFiles) VerifyOwnedFile(path,bytes);
                }
                if(madeKey && anchor is not null)
                {
                    Require(ProtectedBetaJournalStore.VerifyRegistry(software,anchor)==WindowsIdentity.GetCurrent().User?.Value,"Anchor cleanup ACL changed.");
                    Require(anchor.GetSubKeyNames().Length==0 && anchor.GetValueNames().SequenceEqual([ProtectedBetaJournalStore.AnchorValue]) && expectedAnchor is not null && expectedAnchor.AsSpan().SequenceEqual(ProtectedBetaJournalStore.ReadAnchorBytes(anchor.Handle)),"Anchor contains unknown state.");
                    anchor.Dispose();anchor=null;
                    software.DeleteSubKey("SquadockBetaUpdateJournal",throwOnMissingSubKey:true);
                }
                if(madeDirectory)
                {
                    foreach(var (path,bytes) in OwnedFiles.AsEnumerable().Reverse())
                    {
                        VerifyOwnedFile(path,bytes);
                        File.Delete(path);
                    }
                    if(!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory,false);
                    else throw new IOException("QA-only directory contains unproven residue; left intact.");
                }
            }
            catch(Exception ex) { Console.Error.WriteLine("QA cleanup refused: "+ex.Message);outcome=1; }
            finally { anchor?.Dispose(); }
        }
        return outcome;
    }

    // QA-only adapter over the actual sealed stage. Authentication, durable
    // pending journal and native file checks are real; installed app, helper
    // enrollment and maintenance consent are synthetic and never externally
    // accepted. No production trust or friend-assembly widening is introduced.
    private sealed class QaPackage(ProtectedBetaStage.PreparedExecutionLease lease,BetaJournalReadResult head) : IWindowsBetaExecutionFileLease
    {
        public JournalArtifact Artifact=>lease.Artifact;
        public string ProtectedInstallerPath=>lease.InstallerPath;
        public Guid TransactionId=>head.State.Transaction!.Id;
        public BetaProtectedExecutionPurpose Purpose=>BetaProtectedExecutionPurpose.Update;
        internal bool Disposed { get; private set; }
        public async Task<bool> VerifyFreshAsync(BetaJournalReadResult exactJournal,CancellationToken ct)
        {
            if(Disposed||exactJournal!=head) return false;
            await lease.VerifyFreshAsync(ct);return true;
        }
        public ValueTask DisposeAsync() { Disposed=true;return ValueTask.CompletedTask; }
    }

    private sealed class QaMaintenance(Guid id) : IBetaExecutionMaintenanceLease
    {
        public Guid TransactionId=>id;
        public bool AtomicInstallerHandoffVerified=>!Disposed;
        internal bool Disposed { get; private set; }
        public Task<bool> VerifyOwnedAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested();return Task.FromResult(!Disposed); }
        public ValueTask DisposeAsync() { Disposed=true;return ValueTask.CompletedTask; }
    }

    // QA only; internal constructor of fixed typed invocation is invoked via
    // reflection so production Core does not grant friend/execution access.
    private static BetaInstallerInvocation CreateFixtureInvocation(Guid id,JournalArtifact exact,BetaProtectedExecutionPurpose purpose=BetaProtectedExecutionPurpose.Update)
    {
        var ctor=typeof(BetaInstallerInvocation).GetConstructor(BindingFlags.Instance|BindingFlags.NonPublic,null,
            [typeof(Guid),typeof(BetaProtectedExecutionPurpose),typeof(JournalArtifact)],null)
            ??throw new InvalidOperationException("Fixed internal invocation constructor missing.");
        return (BetaInstallerInvocation)ctor.Invoke([id,purpose,exact]);
    }

    private static Dictionary<int,Process> ExactLiveFixtureProcesses(string path)
    {
        var found=new Dictionary<int,Process>();
        foreach(var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
        {
            try
            {
                if(!process.HasExited && string.Equals(process.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase))
                {
                    _=process.SafeHandle; // pin actual process, never later resolve arbitrary reused PID
                    found.Add(process.Id,process);continue;
                }
            }
            catch(InvalidOperationException) {}
            catch(Win32Exception) {}
            process.Dispose();
        }
        return found;
    }

    private static async Task RunFixtureJobAsync(ProtectedBetaJournalStore store,BetaJournalReadResult current,
        ProtectedBetaStage.PreparedExecutionLease lease,bool cancelCase)
    {
        var package=new QaPackage(lease,current);
        var maintenance=new QaMaintenance(package.TransactionId);
        var invocation=CreateFixtureInvocation(package.TransactionId,lease.Artifact);
        var executor=new WindowsBetaInstallerExecutor(store,(head,operation,ct)=>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(head==current && operation.TransactionId==package.TransactionId &&
                operation.Artifact==lease.Artifact && operation.Purpose==BetaProtectedExecutionPurpose.Update);
        });
        using var cancel=new CancellationTokenSource();
        var timer=Stopwatch.StartNew();
        var execution=executor.ExecuteAsync(invocation,package,maintenance,cancel.Token);
        var observed=new Dictionary<int,Process>();
        try
        {
            // Precise observed root+child identities, with bounded discovery.
            // No cancellation until both exact inert process handles observed.
            while(observed.Count<2 && !execution.IsCompleted && timer.Elapsed<TimeSpan.FromSeconds(60))
            {
                foreach(var (id,process) in ExactLiveFixtureProcesses(lease.InstallerPath))
                    if(!observed.TryAdd(id,process)) process.Dispose();
                if(observed.Count<2) await Task.Delay(50);
            }
            if(observed.Count!=2)
            {
                cancel.Cancel();
                _=await execution.WaitAsync(TimeSpan.FromSeconds(30));
                throw new InvalidOperationException("Did not observe exact fixture root and child.");
            }
            Check("observed exact native job fixture root and child");
            if(cancelCase) cancel.Cancel();
            BetaInstallerCompletion result=await execution.WaitAsync(TimeSpan.FromSeconds(60));
            Require(result.TransactionId==package.TransactionId && result.Artifact==lease.Artifact && result.ExactLaunchedProcessVerified,
                "Native job result did not identify exact fixture.");
            if(cancelCase)
            {
                Require(!result.EntireSetupProcessTreeStopped && result.ExitCode is null && WindowsBetaInstallerExecutor.HasUnconfirmedExecution,
                    "Post-resume cancellation must retain uncertain ownership.");
                Require(!package.Disposed && !maintenance.Disposed && observed.Values.Any(p=>!p.HasExited),
                    "Cancellation unexpectedly released retained fixture ownership.");
                Refuse(()=>File.Delete(lease.InstallerPath),"cancelled execution still pins exact payload");
                Require(await package.VerifyFreshAsync(current,CancellationToken.None),"Unconfirmed exact package lease lost.");
                // Wait on known exact pinned handles only; no termination,
                // forced cleanup or arbitrary process-name kill.
                foreach(var process in observed.Values)
                {
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
                    Require(process.ExitCode==0,"Inert fixture process did not exit naturally.");
                }
                Require(WindowsBetaInstallerExecutor.HasUnconfirmedExecution &&
                    BetaJournalCommit.Read(store)==current && !package.Disposed && !maintenance.Disposed,
                    "Cancellation lost durable pending state or retained ownership.");
                Check("post-resume cancellation retained job/package/maintenance; both inert processes exited naturally");
                Console.WriteLine("QA-only pending protected state intentionally retained until separate disposable VM teardown.");
                // Intentional static uncertain state: do not run outer finally or
                // dispose the stage/store. Fresh separate hosted VM is required.
                Environment.Exit(0);
            }
            Require(result.EntireSetupProcessTreeStopped && result.ExitCode==0 &&
                !WindowsBetaInstallerExecutor.HasUnconfirmedExecution && timer.Elapsed>=TimeSpan.FromSeconds(4),
                "Native job did not confirm full root+descendant drain.");
            Require(observed.Values.All(p=>p.HasExited&&p.ExitCode==0),"Observed inert process tree did not fully exit.");
            Require(await package.VerifyFreshAsync(current,CancellationToken.None),"Sealed lease did not survive complete job.");
            Check("native suspended create/assign/resume and complete job child drain");
            await package.DisposeAsync();await maintenance.DisposeAsync();
        }
        catch(Exception ex)
        {
            // A timeout in the test observer is not evidence that the actual
            // native executor stopped. Cancel only its observation and wait for
            // disposition. If it cannot return, retain ownership to VM teardown.
            if(!execution.IsCompleted)
            {
                cancel.Cancel();
                try { _=await execution.WaitAsync(TimeSpan.FromSeconds(30)); }
                catch(Exception failure)
                {
                    if(!execution.IsCompleted)
                    {
                        Console.Error.WriteLine(failure);
                        Console.Error.WriteLine("QA executor state unconfirmed; leave protected state intact.");
                        Environment.Exit(1);
                    }
                }
            }
            if(WindowsBetaInstallerExecutor.HasUnconfirmedExecution)
            {
                // Inert child has finite self-exit. Preserve uncertain ownership;
                // no force termination or cleanup even when a QA assertion fails.
                foreach(var process in observed.Values)
                    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)); }
                    catch(Exception) {}
                Console.Error.WriteLine(ex);
                Console.Error.WriteLine("QA uncertain state left intact; VM teardown only.");
                Environment.Exit(1);
            }
            throw;
        }
        finally { foreach(var process in observed.Values) process.Dispose(); }
    }

    private static void TrackCommitted(ProtectedBetaJournalStore store,RegistryKey anchor,string directory,
        BetaJournalReadResult head,ref byte[]? expectedAnchor)
    {
        var snap=store.Read();
        Require(snap.AnchoredRevision==head.State.Revision && snap.AnchoredHeadSha256==head.HeadSha256,"QA committed state changed.");
        OwnedFiles.Add((Path.Combine(directory,$"frame-{head.State.Revision:D6}.json"),snap.Frames[^1].ToArray()));
        expectedAnchor=ProtectedBetaJournalAnchor.From(head).Encode();
        Require(expectedAnchor.AsSpan().SequenceEqual(ProtectedBetaJournalStore.ReadAnchorBytes(anchor.Handle)),"QA anchor mismatch.");
    }

    private static void VerifyOwnedFile(string path,byte[] bytes)
    {
        using var handle=ProtectedBetaStage.OpenExclusiveProtectedFile(path);
        using var file=new FileStream(handle,FileAccess.Read);
        Require(file.Length==bytes.Length,"Cleanup size changed.");
        byte[] actual=new byte[bytes.Length];file.ReadExactly(actual);
        Require(actual.AsSpan().SequenceEqual(bytes),"Cleanup bytes changed.");
    }

    private static void WriteNew(string path,byte[] bytes)
    {
        using var handle=ProtectedBetaStage.CreateProtectedFile(path);
        ProtectedBetaStage.VerifyProtectedFile(handle,path);
        using var file=new FileStream(handle,FileAccess.ReadWrite,65536,isAsync:true);
        file.Write(bytes);file.Flush(flushToDisk:true);
        OwnedFiles.Add((path,bytes));
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)] private struct SA { internal int Length;internal IntPtr Descriptor;internal int Inherit; }
        [StructLayout(LayoutKind.Sequential)] private struct SIDATTR { internal IntPtr Sid;internal uint Attributes; }
        private static IntPtr Descriptor(string sddl)
        {
            if(!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl,1,out var result,out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return result;
        }
        internal static void CreateDirectoryNew(string path,string sddl)
        {
            IntPtr desc=Descriptor(sddl);
            try { var sa=new SA{Length=Marshal.SizeOf<SA>(),Descriptor=desc};if(!CreateDirectoryW(path,ref sa)) throw new Win32Exception(Marshal.GetLastWin32Error(),"QA directory create-new refused."); }
            finally { _=LocalFree(desc); }
        }
        internal static RegistryKey CreateRegistryNew(SafeRegistryHandle parent,string name,string sddl)
        {
            IntPtr desc=Descriptor(sddl);
            try
            {
                var sa=new SA{Length=Marshal.SizeOf<SA>(),Descriptor=desc};
                int rc=RegCreateKeyExW(parent,name,0,null,0,0xF013F,ref sa,out SafeRegistryHandle key,out uint disposition);
                if(rc!=0 || disposition!=1) { key?.Dispose();throw new Win32Exception(rc,"QA registry create-new refused."); }
                return RegistryKey.FromHandle(key,RegistryView.Registry64);
            }
            finally { _=LocalFree(desc); }
        }
        internal static void Flush(SafeRegistryHandle key) { int rc=RegFlushKey(key);if(rc!=0) throw new Win32Exception(rc); }
        internal static SafeAccessTokenHandle RestrictedToken()
        {
            using var identity=WindowsIdentity.GetCurrent(TokenAccessLevels.Duplicate|TokenAccessLevels.Query);
            var sid=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
            var bytes=new byte[sid.BinaryLength];sid.GetBinaryForm(bytes,0);
            IntPtr ptr=Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes,0,ptr,bytes.Length);
                var deny=new SIDATTR{Sid=ptr};
                if(!CreateRestrictedToken(identity.AccessToken,1,1,ref deny,0,IntPtr.Zero,0,IntPtr.Zero,out var token))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return token;
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text,uint revision,out IntPtr desc,out uint size);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] private static extern bool CreateDirectoryW(string path,ref SA sa);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int RegCreateKeyExW(SafeRegistryHandle key,string name,uint reserved,string? cls,uint options,uint access,ref SA sa,out SafeRegistryHandle result,out uint disposition);
        [DllImport("advapi32.dll")] private static extern int RegFlushKey(SafeRegistryHandle key);
        [DllImport("advapi32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CreateRestrictedToken(SafeAccessTokenHandle existing,uint flags,uint disable,ref SIDATTR deny,uint delete,IntPtr privileges,uint restricted,IntPtr sids,out SafeAccessTokenHandle token);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);
    }
}

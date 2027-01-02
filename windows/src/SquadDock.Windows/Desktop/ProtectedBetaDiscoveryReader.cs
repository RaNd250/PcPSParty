// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

internal sealed record ProtectedBetaDiscoverySnapshot(Guid InstallId, long Revision, string HeadSha256, ProtectedBetaInstallState State);

/// <summary>UNWIRED read-only normal-user discovery hint. Reads only the exact
/// enrolled anchor ACE and bounded value; no machine-state/journal writes, UAC,
/// key enrollment or helper launch. Full chain verification remains mandatory
/// in the independently authenticated protected helper.</summary>
internal static class ProtectedBetaDiscoveryReader
{
    internal static ProtectedBetaDiscoverySnapshot? TryRead(ReadOnlySpan<byte> compiledPublicKeySpki,CancellationToken ct=default) => TryReadCore(compiledPublicKeySpki,true,ct);
    internal static ProtectedBetaDiscoverySnapshot? TryReadEnrollment(ReadOnlySpan<byte> compiledPublicKeySpki,CancellationToken ct=default) => TryReadCore(compiledPublicKeySpki,false,ct);

    private static ProtectedBetaDiscoverySnapshot? TryReadCore(ReadOnlySpan<byte> compiledPublicKeySpki,bool requireOptIn,CancellationToken ct)
    {
        if (compiledPublicKeySpki.Length is < 1 or > 2048 || !Environment.UserInteractive ||
            !Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess || !Program.VerifiedUnelevatedToken()) return null;
        byte[] key = compiledPublicKeySpki.ToArray();
        if (BetaUpdateBootstrapPolicy.Evaluate(key, false, false) != BetaUpdateBootstrapState.ProtectedHelperUnavailable) return null;
        var directories = new List<SafeFileHandle>(); var registration = new List<RegistryKey>();
        try
        {
            using var identity = WindowsIdentity.GetCurrent(); string? sid = identity.User?.Value;
            if (!ProtectedBetaJournalAnchor.EligibleReaderSid(sid) || Process.GetCurrentProcess().SessionId == 0) return null;
            var compiledVersion = typeof(Program).Assembly.GetName().Version?.ToString(4);
            if (compiledVersion is null) return null;
            _ = GitHubUpdate.ParseVersion(compiledVersion);
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || root.StartsWith(@"\\",StringComparison.Ordinal)) return null;
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            string drive = Path.GetPathRoot(root) ?? "";
            if (drive.Length == 0 || string.Equals(root,drive,StringComparison.OrdinalIgnoreCase) || new DriveInfo(drive).DriveType != DriveType.Fixed) return null;
            string installed = Path.Combine(root,"Squadock"), expectedExe = Path.Combine(installed,InstalledPayloadProbePolicy.AppName);
            string? actualExe = Environment.ProcessPath;
            if (actualExe is null || !string.Equals(Path.GetFullPath(actualExe),expectedExe,StringComparison.OrdinalIgnoreCase)) return null;
            // Fixed registered machine installation only; portable/dev/fixture
            // processes must not discover from another user's protected state.
            var parents = new Stack<string>();
            for (DirectoryInfo? d = new(installed); d is not null; d = d.Parent) parents.Push(d.FullName);
            foreach (string parent in parents) directories.Add(ProtectedBetaStage.OpenPinnedDirectory(parent));
            if (!ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(directories[^2])) ||
                !ProtectedBetaStageAcl.IsProtectedParent(ProtectedBetaStage.ReadAcl(directories[^1]))) return null;
            using var exeHandle = ProtectedBetaStage.OpenInstalledReadFile(expectedExe);
            using var exe = new FileStream(exeHandle,FileAccess.Read,65536,isAsync:false);
            using (var pe = new PEReader(exe, PEStreamOptions.LeaveOpen))
            {
                var headers = pe.PEHeaders;
                var version = FileVersionInfo.GetVersionInfo(expectedExe);
                InstalledPayloadProbePolicy.VerifyPeIdentity(compiledVersion,version.ProductName,version.FileVersion,version.ProductVersion,
                    headers.PEHeader?.Magic == PEMagic.PE32Plus && headers.CoffHeader.Machine == Machine.Amd64 &&
                    headers.CoffHeader.Characteristics.HasFlag(Characteristics.ExecutableImage) && !headers.CoffHeader.Characteristics.HasFlag(Characteristics.Dll));
            }
            ProtectedInstalledClosure.OpenProtectedRegistration(registration);
            string stem = ProtectedInstalledClosure.VerifyRegistration(registration, installed, compiledVersion);
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var software = machine.OpenSubKey("SOFTWARE",writable:false);
            using var anchorKey = machine.OpenSubKey(ProtectedBetaJournalStore.RegistryPath,writable:false);
            if (software is null || anchorKey is null) return null;
            string reader = ProtectedBetaJournalStore.VerifyRegistry(software,anchorKey);
            if (reader != sid) return null;
            byte[] bytes = ProtectedBetaJournalStore.ReadAnchorBytes(anchorKey.Handle);
            var anchor = ProtectedBetaJournalAnchor.Decode(bytes); anchor.MatchReader(reader);
            var state = anchor.DiscoveryState(sid!,compiledVersion,key,BetaHelperIdentity.CurrentProtocol,requireOptIn);
            if (state is null) return null;
            // Fixed independently enrolled helper closure, not part of the app
            // payload. QA helper explicitly disabled: never mark it ready.
            using var helper = ProtectedHelperClosure.Probe(anchor.HelperClosureSha256,anchor.HelperProtocol,ct);
            if (!helper.Identity.ExecutionEnabledClaim || helper.Identity.Protocol != anchor.HelperProtocol || helper.ClosureSha256 != anchor.HelperClosureSha256) return null;
            ct.ThrowIfCancellationRequested();
            // No hidden frame access is permitted to this normal user. If a
            // crash left an older idle anchor with a new unmatched frame, the
            // protected helper MUST independently read the chain and block handoff.
            if (ProtectedBetaJournalStore.VerifyRegistry(software,anchorKey) != sid ||
                !bytes.AsSpan().SequenceEqual(ProtectedBetaJournalStore.ReadAnchorBytes(anchorKey.Handle)) ||
                ProtectedInstalledClosure.VerifyRegistration(registration,installed,compiledVersion) != stem) return null;
            ProtectedBetaStage.VerifyInstalledReadFile(exeHandle,expectedExe);
            return new(anchor.InstallId,anchor.Revision,anchor.HeadSha256,state);
        }
        catch (Exception) { return null; } // Unavailable/opt-out: never fallback to a user-writable floor or pin.
        finally
        {
            foreach (var item in registration.AsEnumerable().Reverse()) item.Dispose();
            foreach (var item in directories.AsEnumerable().Reverse()) item.Dispose();
        }
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace SquadDock.Windows.Desktop;

/// <summary>Separate machine-wide existence marker. Held through the complete
/// helper transaction, never released to allow Inno's independent lock.
/// This marker is not an installer privilege or proof that all clients exited.</summary>
internal sealed class BetaTransactionMaintenance : IDisposable
{
    internal const string Marker = @"Global\Squadock.Beta.TransactionMaintenance.v2";
    internal const string MachineInstallerMarker = @"Global\SquadDock.Windows.MachineMaintenance";
    private const int FileNotFound = 2, AlreadyExists = 183;
    private const uint MutexAll = 0x001f0001, ObserveAccess = 0x00120000;
    internal const string Sddl = "O:BAG:BAD:P(A;;0x001f0001;;;SY)(A;;0x001f0001;;;BA)(A;;0x00120000;;;AU)";
    private readonly SafeWaitHandle _handle;
    private BetaTransactionMaintenance(SafeWaitHandle handle) => _handle=handle;

    // Creation is exclusive, including pre-existing hostile/wrong-type objects.
    // No reopening/adoption of existing markers or guessing ACLs.
    internal static BetaTransactionMaintenance Acquire()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var identity=WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)
            || identity.IsSystem || !Environment.UserInteractive || System.Diagnostics.Process.GetCurrentProcess().SessionId==0)
            throw new UnauthorizedAccessException("Interactive elevated administrator required.");
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(Sddl,1,out var sd,out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var sa=new SecurityAttributes { Length=Marshal.SizeOf<SecurityAttributes>(),Descriptor=sd,Inherit=false };
            Marshal.SetLastPInvokeError(0);
            var handle=CreateMutexExW(ref sa,Marker,0,MutexAll);
            int err=Marshal.GetLastWin32Error();
            if (handle.IsInvalid || err==AlreadyExists)
            {
                handle.Dispose();
                throw new Win32Exception(err,"Beta transaction marker already active or unavailable.");
            }
            var lease=new BetaTransactionMaintenance(handle);
            if (!lease.VerifyOwned())
            {
                lease.Dispose();
                throw new UnauthorizedAccessException("Beta transaction marker ACL or handle not verified.");
            }
            return lease;
        }
        finally { _=LocalFree(sd); }
    }

    // Only ERROR_FILE_NOT_FOUND establishes absence. Denial, unsupported names,
    // type collision and all other failures fail closed. No rights to mutate.
    internal static bool Active(string marker)
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            using var handle=OpenMutexW(ObserveAccess,false,marker);
            int err=Marshal.GetLastWin32Error();
            return !handle.IsInvalid || err!=FileNotFound;
        }
        catch (Exception) { return true; }
    }

    internal bool VerifyOwned()
    {
        if (_handle.IsClosed || _handle.IsInvalid) return false;
        try
        {
            if (!GetHandleInformation(_handle,out var flags) || (flags&1)!=0) return false;
            uint err=GetSecurityInfo(_handle,6,7,out _,out _,out _,out _,out var sd);
            if(err!=0 || sd==IntPtr.Zero) return false;
            try
            {
                uint size=GetSecurityDescriptorLength(sd);
                if(size==0 || size>65536) return false;
                byte[] bytes=new byte[size];
                Marshal.Copy(sd,bytes,0,bytes.Length);
                return ExactAcl(new RawSecurityDescriptor(bytes,0));
            }
            finally { _=LocalFree(sd); }
        }
        catch (Exception) { return false; }
    }

    internal static bool ExactAcl(RawSecurityDescriptor sd)
    {
        if (sd.Owner?.Value!="S-1-5-32-544" || sd.Group?.Value!="S-1-5-32-544" ||
            !sd.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent) ||
            !sd.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected) ||
            sd.DiscretionaryAcl is not {Count:3} acl) return false;
        var seen=new HashSet<string>();
        foreach(GenericAce ace in acl)
        {
            if(ace is not CommonAce {AceQualifier:AceQualifier.AccessAllowed, IsCallback:false} common || common.AceFlags!=AceFlags.None) return false;
            string sid=common.SecurityIdentifier.Value;
            uint expected=sid switch {"S-1-5-18" or "S-1-5-32-544"=>MutexAll,"S-1-5-11"=>ObserveAccess,_=>0};
            if(expected==0 || !seen.Add(sid) || unchecked((uint)common.AccessMask)!=expected) return false;
        }
        return seen.Count==3;
    }

    public void Dispose()=>_handle.Dispose();

    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes
    { public int Length; public IntPtr Descriptor; [MarshalAs(UnmanagedType.Bool)] public bool Inherit; }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text,uint revision,out IntPtr descriptor,out uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern SafeWaitHandle CreateMutexExW(ref SecurityAttributes sa,string name,uint flags,uint access);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern SafeWaitHandle OpenMutexW(uint access,[MarshalAs(UnmanagedType.Bool)] bool inherit,string name);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetHandleInformation(SafeWaitHandle handle,out uint flags);
    [DllImport("advapi32.dll",SetLastError=true)] private static extern uint GetSecurityInfo(SafeWaitHandle handle,uint type,uint parts,out IntPtr owner,out IntPtr group,out IntPtr dacl,out IntPtr sacl,out IntPtr descriptor);
    [DllImport("advapi32.dll")] private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}

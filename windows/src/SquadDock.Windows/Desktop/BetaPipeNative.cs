// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>UNWIRED local named-pipe primitives. One first-instance, one client,
/// overlapped, no inherited handles, no server-side impersonation. Methods do
/// not expose streams until the peer-proof layer validates kernel identity.</summary>
internal static class BetaPipeNative
{
    // PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE | FILE_FLAG_OVERLAPPED.
    internal const uint ServerOpenMode=0x40080003;
    // PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS.
    internal const uint ServerPipeMode=0x00000008;
    // FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION.
    internal const uint ClientFlags=0x40110000;
    // Explicit client read/write data, read attributes/control and SYNCHRONIZE;
    // no FILE_CREATE_PIPE_INSTANCE, WRITE_DAC/OWNER, GENERIC_WRITE/ALL.
    internal const uint ClientAccess=0x00120083;
    // Normal server creator requires duplex server creation access. The
    // first-instance flag + one-instance limit deny colliding servers.
    private const uint ServerUserAccess=0x0012019f;
    private const string Administrators="S-1-5-32-544";
    private const uint PipeObjectType=6; // SE_KERNEL_OBJECT; verify actual pipe ACL in Windows QA.

    internal static string Sddl(string normalSid)
    {
        if(!BetaPipePeerPolicy.IsCanonicalUserSid(normalSid)) throw new UnauthorizedAccessException("Invalid normal-user SID for beta pipe.");
        return $"D:P(A;;0x{ServerUserAccess:x8};;;{normalSid})(A;;0x{ClientAccess:x8};;;BA)";
    }
    internal static bool IsExactAcl(RawSecurityDescriptor descriptor,string normalSid,bool checkOwner)
    {
        if(!BetaPipePeerPolicy.IsCanonicalUserSid(normalSid) || (checkOwner && descriptor.Owner?.Value!=normalSid) ||
            !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent) || !descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected) ||
            descriptor.DiscretionaryAcl is not { Count:2 } acl) return false;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(GenericAce ace in acl)
        {
            if(ace is not CommonAce { AceQualifier:AceQualifier.AccessAllowed, IsCallback:false } common || common.AceFlags!=AceFlags.None) return false;
            string sid=common.SecurityIdentifier.Value;
            uint expected=sid==normalSid?ServerUserAccess:sid==Administrators?ClientAccess:0;
            if(expected==0 || !seen.Add(sid) || unchecked((uint)common.AccessMask)!=expected) return false;
        }
        return seen.SetEquals([normalSid,Administrators]);
    }

    internal static NamedPipeServerStream CreateServer(BetaPipeCorrelation correlation,string normalSid)
    {
        if(!ConvertStringSecurityDescriptorToSecurityDescriptorW(Sddl(normalSid),1,out IntPtr descriptor,out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var attributes=new SecurityAttributes { Length=Marshal.SizeOf<SecurityAttributes>(),SecurityDescriptor=descriptor,InheritHandle=false };
            var pipe=CreateNamedPipeW(correlation.LocalPath,ServerOpenMode,ServerPipeMode,1,65536,65536,15000,ref attributes);
            if(pipe.IsInvalid) { int error=Marshal.GetLastWin32Error(); pipe.Dispose(); throw new Win32Exception(error,"Could not create exclusive local beta pipe."); }
            try
            {
                VerifyHandle(pipe,normalSid);
                return new NamedPipeServerStream(PipeDirection.InOut,isAsync:true,isConnected:false,pipe);
            }
            catch { pipe.Dispose(); throw; }
        }
        finally { _=LocalFree(descriptor); }
    }

    internal static NamedPipeClientStream ConnectClient(BetaPipeCorrelation correlation,string normalSid)
    {
        // Identification prevents the normal pipe server from impersonating the
        // elevated token. Null SECURITY_ATTRIBUTES => non-inheritable handle.
        var pipe=CreateFileW(correlation.LocalPath,ClientAccess,0,IntPtr.Zero,3,ClientFlags,IntPtr.Zero);
        if(pipe.IsInvalid) { int error=Marshal.GetLastWin32Error(); pipe.Dispose(); throw new Win32Exception(error,"Could not connect to exclusive local beta pipe."); }
        try
        {
            VerifyHandle(pipe,normalSid);
            return new NamedPipeClientStream(PipeDirection.InOut,isAsync:true,isConnected:true,pipe);
        }
        catch { pipe.Dispose(); throw; }
    }
    internal static void VerifyHandle(SafePipeHandle pipe,string normalSid)
    {
        if(!GetHandleInformation(pipe,out uint flags) || (flags&1)!=0 || GetFileType(pipe)!=3 ||
            !IsExactAcl(BetaPipeProcessProof.ReadAcl(pipe,PipeObjectType),normalSid,checkOwner:true))
            throw new UnauthorizedAccessException("Local beta pipe handle or ACL was not verified.");
    }
    internal static uint ClientPid(SafePipeHandle pipe) => GetNamedPipeClientProcessId(pipe,out uint pid)?pid:0;
    internal static uint ServerPid(SafePipeHandle pipe) => GetNamedPipeServerProcessId(pipe,out uint pid)?pid:0;

    // Headless synthetic checks only. Never creates/opens a pipe or process.
    internal static bool SelfTest()
    {
        const string sid="S-1-5-21-1-2-3-1000", other="S-1-5-21-1-2-3-1001";
        string sddl=Sddl(sid);
        return ServerOpenMode==0x40080003 && ServerPipeMode==8 && ClientFlags==0x40110000 && (ClientAccess&0x500d0004)==0 &&
            IsExactAcl(new RawSecurityDescriptor($"O:{sid}"+sddl),sid,true) &&
            !IsExactAcl(new RawSecurityDescriptor($"O:{other}"+sddl),sid,true) &&
            !IsExactAcl(new RawSecurityDescriptor($"O:{sid}"+sddl+"(A;;FR;;;WD)"),sid,true) &&
            !IsExactAcl(new RawSecurityDescriptor($"O:{sid}D:(A;;0x{ServerUserAccess:x8};;;{sid})(A;;0x{ClientAccess:x8};;;BA)"),sid,true) &&
            !IsExactAcl(new RawSecurityDescriptor($"O:{sid}D:P(A;;0x{ServerUserAccess:x8};;;{sid})(A;;FW;;;BA)"),sid,true);
    }

    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes
    { public int Length; public IntPtr SecurityDescriptor; [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle; }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text,uint revision,out IntPtr descriptor,out uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern SafePipeHandle CreateNamedPipeW(string name,uint openMode,uint pipeMode,uint maxInstances,uint outBuffer,uint inBuffer,uint defaultTimeout,ref SecurityAttributes security);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern SafePipeHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetHandleInformation(SafePipeHandle handle,out uint flags);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint GetFileType(SafePipeHandle handle);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint clientProcessId);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint serverProcessId);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}

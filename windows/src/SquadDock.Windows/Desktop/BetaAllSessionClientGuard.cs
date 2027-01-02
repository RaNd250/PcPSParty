// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SquadDock.Windows.Desktop;

/// <summary>Read-only kernel process snapshot across all local sessions. Any
/// matching app basename (even portable/noncanonical or inaccessible) denies
/// maintenance. Never inspect or kill unrelated process contents. Other helper
/// processes deny maintenance; only an independently held current helper may
/// be excluded. Enumeration error, truncation or unknown filename fails closed.</summary>
internal static class BetaAllSessionClientGuard
{
    internal static bool IsClear(uint? exactVerifiedCurrentHelperPid=null)=>IsClearCore(exactVerifiedCurrentHelperPid,null);
    internal static bool IsClearWithExactHealth(uint helperPid,BetaPipeProcessProof.NormalHealthToken owner,SafeProcessHandle child)
    {
        uint? id=owner.VerifyExactSuspendedChild(child);
        return id is not null&&IsClearCore(helperPid,id)&&owner.VerifyExactSuspendedChild(child)==id;
    }
    private static bool IsClearCore(uint? exactVerifiedCurrentHelperPid,uint? exactVerifiedSuspendedHealthPid)
    {
        if(!OperatingSystem.IsWindows()) return false;
        try
        {
            using var snapshot=CreateToolhelp32Snapshot(2,0);
            if(snapshot.IsInvalid) return false;
            var row=new ProcessEntry { Size=(uint)Marshal.SizeOf<ProcessEntry>(),Exe="" };
            if(!Process32FirstW(snapshot,ref row)) return false;
            var seen=new HashSet<uint>();
            do
            {
                if(!seen.Add(row.Pid) || !Allows(row.Pid,row.Exe,exactVerifiedCurrentHelperPid,exactVerifiedSuspendedHealthPid)) return false;
                row.Size=(uint)Marshal.SizeOf<ProcessEntry>();
            } while(Process32NextW(snapshot,ref row));
            return Marshal.GetLastWin32Error()==18 /* ERROR_NO_MORE_FILES */ && seen.Count>0;
        }
        catch(Exception) { return false; }
    }

    internal static bool Allows(uint pid,string? name,uint? exactVerifiedCurrentHelperPid,uint? exactVerifiedSuspendedHealthPid=null)
    {
        if(string.IsNullOrWhiteSpace(name) || name.Length>=259) return false;
        if(name.Equals("Squadock.Windows.exe",StringComparison.OrdinalIgnoreCase))
            return pid!=0 && exactVerifiedSuspendedHealthPid==pid;
        if(name.Equals("SquadDock.exe",StringComparison.OrdinalIgnoreCase)||name.Equals("PcPSParty.exe",StringComparison.OrdinalIgnoreCase))return false;
        if(name.Equals("Squadock.UpdateHelper.exe",StringComparison.OrdinalIgnoreCase))
            return pid!=0 && exactVerifiedCurrentHelperPid==pid;
        return true;
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct ProcessEntry
    {
        public uint Size,Usage,Pid; public UIntPtr DefaultHeap;
        public uint ModuleId,Threads,ParentPid; public int Priority; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Exe;
    }
    [DllImport("kernel32.dll",SetLastError=true)] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags,uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern bool Process32FirstW(SafeFileHandle snapshot,ref ProcessEntry entry);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern bool Process32NextW(SafeFileHandle snapshot,ref ProcessEntry entry);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SquadDock.Windows.Desktop;

// QA-only external process proof. Never changes the production fixed helper
// role/path policy, never opens a caller PID. Normal side duplicates the actual
// ShellExecute-returned process, elevated side holds its actual current process.
internal sealed partial class BetaPipeProcessProof
{
    internal sealed class QaLifecyclePeer:IDisposable
    {
        private readonly SafeProcessHandle _process;private readonly QaLifecycleClosure _closure;
        private readonly string _sid;private readonly uint _session,_pid;private bool _disposed;
        private QaLifecyclePeer(SafeProcessHandle process,QaLifecycleClosure closure,string sid,uint session)
        {_process=process;_closure=closure;_sid=sid;_session=session;_pid=GetProcessId(process);if(!Verify(()=>_pid)){_process.Dispose();throw new UnauthorizedAccessException("Exact elevated lifecycle QA process unavailable.");}}
        internal static QaLifecyclePeer HoldExpected(SafeProcessHandle actualLaunched,QaLifecycleClosure closure,string sid,uint session)
        {
            if(actualLaunched.IsInvalid||actualLaunched.IsClosed)throw new UnauthorizedAccessException("Missing actual UAC-launched lifecycle host.");
            IntPtr current=GetCurrentProcess();
            if(!DuplicateHandle(current,actualLaunched,current,out SafeProcessHandle copy,0,false,2))throw new Win32Exception(Marshal.GetLastWin32Error());
            return new(copy,closure,sid,session);
        }
        internal static QaLifecyclePeer HoldCurrent(QaLifecycleClosure closure,string sid,uint session)
        {
            var handle=OpenProcess(QueryAndSynchronize,false,checked((uint)Environment.ProcessId));
            if(handle.IsInvalid){int err=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(err);}
            return new(handle,closure,sid,session);
        }
        internal bool Verify(Func<uint> kernelPid)
        {
            try
            {
                if(_disposed||_pid==0||_session==0||GetProcessId(_process)!=_pid||kernelPid()!=_pid||!Alive(_process)||
                    !ProcessIdToSessionId(_pid,out uint session)||session!=_session)return false;
                var token=ObserveToken(_process);var image=new StringBuilder(32768);uint size=(uint)image.Capacity;
                if(!QueryFullProcessImageNameW(_process,0,image,ref size)||size==0||!string.Equals(image.ToString(),_closure.Image,StringComparison.OrdinalIgnoreCase)||
                    token.UserSid!=_sid||token.TokenSessionId!=_session||!token.PrimaryToken||!token.TokenRoleKnown||!token.InteractiveUser||
                    !token.NotServiceOrSystem||!token.NotAppContainer||!token.Elevated||!token.AdministratorEnabled)return false;
                _closure.Verify();return kernelPid()==_pid&&GetProcessId(_process)==_pid&&Alive(_process);
            }
            catch(Exception){return false;}
        }
        public void Dispose(){if(!_disposed){_disposed=true;_process.Dispose();}}
    }
}

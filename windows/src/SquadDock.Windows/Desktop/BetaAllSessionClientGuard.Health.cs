// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Win32.SafeHandles;

namespace SquadDock.Windows.Desktop;

internal static partial class BetaAllSessionClientGuard
{
    internal static bool IsClearWithExactHealth(uint helperPid,BetaPipeProcessProof.NormalHealthToken owner,SafeProcessHandle child)
    {
        uint? id=owner.VerifyExactSuspendedChild(child);
        return id is not null&&IsClearCore(helperPid,id)&&owner.VerifyExactSuspendedChild(child)==id;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
namespace SquadDock.Windows.Desktop;
internal static class WindowsBetaEnrollmentActivation
{
    internal static bool Enabled=>false;
    internal static string BaselineVersion=>string.Empty;
    internal static string BaselineSourceCommit=>string.Empty;
    internal static bool IsReviewedLocalFixture(BetaReleaseIdentity identity,string installerSha256,string helperSha256)=>false;
}

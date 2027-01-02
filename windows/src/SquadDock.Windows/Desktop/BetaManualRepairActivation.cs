// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Windows.Desktop;

/// <summary>Hard false in draft. No command dispatch, production key or
/// automatic switch. Changing this requires separately reviewed trusted
/// bootstrap, real same-owner UAC/repair/health and multi-session QA.</summary>
internal static class BetaManualRepairActivation
{
    internal static bool Enabled=>false;
}

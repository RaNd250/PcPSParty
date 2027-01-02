// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Windows.Desktop;

internal static class WindowsBetaConsentActivation
{
    // Production remains disabled. The separately marked disposable interactive
    // QA build must supply its explicitly reviewed test gate, never a setting,
    // environment variable, command-line key or local marker in production.
    internal static bool Enabled=>false;
}

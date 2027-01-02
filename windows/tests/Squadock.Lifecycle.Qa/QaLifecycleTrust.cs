// SPDX-License-Identifier: AGPL-3.0-or-later
// QA-only source. Replace only in separately reviewed disposable fixture build.
// Host embeds public SPKI/source; normal fixture helper additionally embeds the
// exact signed host manifest digest AFTER the host bundle has been built.
namespace SquadDock.Windows.Desktop;
internal static class QaLifecycleTrust
{
    internal static string PublicSpkiBase64=>string.Empty;
    internal static string SourceCommit=>string.Empty;
    internal static string ExpectedHostManifestSha256=>string.Empty;
}

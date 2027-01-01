// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Storage;

namespace SquadDock.Windows.Storage;

/// <summary>
/// Composition root for <see cref="ITokenStore"/>. Wires
/// <see cref="FileTokenStore"/> with the real <see cref="DpapiDataProtector"/>
/// as the default: FileTokenStore's own Load/Clear already fail closed
/// (corrupt/undecryptable data returns null rather than throwing, see its
/// remarks), so the only thing worth guarding here is construction itself
/// (for example <see cref="Environment.GetFolderPath"/> returning an empty
/// path in some sandboxed environment) — falling back to
/// <see cref="InMemoryTokenStore"/> in that unlikely case rather than
/// preventing the app from starting.
/// </summary>
internal static class TokenStoreFactory
{
    public static ITokenStore Create()
    {
        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(localAppData))
            {
                return new InMemoryTokenStore();
            }
            string path = Path.Combine(localAppData, "SquadDock", "tokens.bin");
            return new FileTokenStore(path, new DpapiDataProtector());
        }
        catch (Exception)
        {
            return new InMemoryTokenStore();
        }
    }
}

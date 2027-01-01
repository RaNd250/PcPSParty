// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Psn;

namespace SquadDock.Core.Storage;

/// <summary>
/// Persistence boundary for <see cref="PsnTokens"/>. Milestone 1 shipped only
/// <see cref="InMemoryTokenStore"/> (tokens never survive process exit).
/// Milestone 2 adds <see cref="FileTokenStore"/>, a Windows-free store that
/// encrypts the serialized tokens through an injected <see cref="IDataProtector"/>
/// before writing them to disk; SquadDock.Windows supplies the real
/// encryption (DpapiDataProtector, wrapping
/// System.Security.Cryptography.ProtectedData with DataProtectionScope.CurrentUser)
/// and composes it with a path under the user's local app data folder. No
/// implementation of this interface ever writes plaintext token material to
/// disk, logs or exported diagnostics.
/// </summary>
public interface ITokenStore
{
    void Save(PsnTokens tokens);

    PsnTokens? Load();

    void Clear();
}

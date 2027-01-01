// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Psn;

namespace SquadDock.Core.Storage;

/// <summary>
/// Persistence boundary for <see cref="PsnTokens"/>. Milestone 1 ships only
/// <see cref="InMemoryTokenStore"/>: tokens never survive process exit,
/// matching the native squadbridge's own "everything is in-memory" policy
/// (native/chiaki-party/squadbridge.h) and pcpsparty's current behaviour.
///
/// Planned Windows-layer implementation (not part of Milestone 1, gated on
/// the project's release checklist in docs/psn-login-plan.md): a
/// DpapiTokenStore in SquadDock.Windows using
/// System.Security.Cryptography.ProtectedData (DPAPI, CurrentUser scope) or
/// the Windows.Security.Credentials.PasswordVault Credential Locker, behind
/// this same interface, so swapping it in is a single composition-root
/// change with no change to PsnOAuthClient or the UI.
/// </summary>
public interface ITokenStore
{
    void Save(PsnTokens tokens);

    PsnTokens? Load();

    void Clear();
}

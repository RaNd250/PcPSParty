// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Psn;

namespace SquadDock.Core.Storage;

/// <summary>Default, Milestone-1 token store: never touches disk; cleared on process exit.</summary>
public sealed class InMemoryTokenStore : ITokenStore
{
    private readonly object _gate = new();
    private PsnTokens? _tokens;

    public void Save(PsnTokens tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        lock (_gate)
        {
            _tokens = tokens;
        }
    }

    public PsnTokens? Load()
    {
        lock (_gate)
        {
            return _tokens;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _tokens = null;
        }
    }
}

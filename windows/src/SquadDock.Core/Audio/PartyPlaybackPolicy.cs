// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Audio;

/// <summary>One local playback attempt per explicit successful party-entry request. Never arms microphone.</summary>
public sealed class PartyPlaybackPolicy
{
    private DateTimeOffset? _deadline;
    public void Request(DateTimeOffset now) => _deadline = now.AddSeconds(60);
    public void Cancel() => _deadline = null;
    public bool TryConsume(DateTimeOffset now, bool signedIn, bool live, bool terminal)
    {
        if (_deadline is not DateTimeOffset deadline) return false;
        if (now >= deadline || !signedIn || terminal) { Cancel(); return false; }
        if (!live) return false;
        Cancel();
        return true;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Models;
/// <summary>Only a new, explicit supported controller press can trigger a local action. Held buttons, disabled setting or inactive party never trigger.</summary>
public sealed class ControllerEdge
{
    private bool _held;
    public bool Update(bool pressed, bool enabled, bool live)
    {
        bool edge = pressed && !_held;
        _held = pressed;
        return edge && enabled && live;
    }
}

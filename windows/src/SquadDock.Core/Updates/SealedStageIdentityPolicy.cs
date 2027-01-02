// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;

namespace SquadDock.Core.Updates;

/// <summary>Pure exact identity decision for the protected read-lease handoff.
/// Each artifact must already come from independently verified trusted inputs;
/// equality is not a signature, maintenance or execution authorization.</summary>
public static class SealedStageIdentityPolicy
{
    public static void RequireExact(JournalArtifact originalStage, JournalArtifact pendingTarget, JournalArtifact independentlyReverifiedTarget)
    {
        if(originalStage is null||pendingTarget is null||independentlyReverifiedTarget is null||
            originalStage!=pendingTarget||originalStage!=independentlyReverifiedTarget)
            throw new CryptographicException("Original stage, protected pending target and reverified signed identity must match exactly.");
        originalStage.Validate();
    }
}

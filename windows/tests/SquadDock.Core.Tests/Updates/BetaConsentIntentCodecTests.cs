// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;
public sealed class BetaConsentIntentCodecTests
{
    [Fact] public void StrictSeparateNamespaceAndHeadBinding()
    {
        var c=BetaPipeCorrelation.CreateConsent(123);var p=BetaPipeCorrelation.ParseConsent(c.Name);Assert.True(p.IsConsent);Assert.False(p.IsManualRepair);Assert.Equal(c.Name,p.Name);
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.Parse(c.Name,123));Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.ParseManualRepair(c.Name));
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.ParseConsent(BetaPipeCorrelation.Create(123).Name));
        var challenge=BetaConsentIntentCodec.HeadBoundChallenge(c,new string('a',64));var other=BetaConsentIntentCodec.HeadBoundChallenge(c,new string('b',64));
        foreach(var frame in Enum.GetValues<BetaConsentFrame>())Assert.Equal(frame,BetaConsentIntentCodec.Decode(BetaConsentIntentCodec.Encode(challenge,frame),challenge));
        Assert.Throws<InvalidDataException>(()=>BetaConsentIntentCodec.Decode(BetaConsentIntentCodec.Encode(challenge,BetaConsentFrame.Enable),other));
        Assert.Throws<InvalidDataException>(()=>BetaConsentIntentCodec.Encode(challenge,(BetaConsentFrame)255));
        var malformed=BetaConsentIntentCodec.Encode(challenge,BetaConsentFrame.FinalReceipt);malformed[0]=0;Assert.Throws<InvalidDataException>(()=>BetaConsentIntentCodec.Decode(malformed,challenge));
        Assert.Throws<InvalidDataException>(()=>BetaConsentIntentCodec.HeadBoundChallenge(BetaPipeCorrelation.Create(123),new string('a',64)));
    }
}

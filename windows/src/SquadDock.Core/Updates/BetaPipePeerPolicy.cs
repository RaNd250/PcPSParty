// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;

namespace SquadDock.Core.Updates;

/// <summary>One local pipe name derived from a fixed namespace, normal server PID
/// and a 256-bit random correlation value. Never accepts a caller-controlled path.
/// The nonce is public correlation, not an authentication credential.</summary>
public sealed class BetaPipeCorrelation
{
    private const string Prefix = "Squadock.BetaUpdate.v2.", RepairPrefix = "Squadock.BetaRepair.v2.", ConsentPrefix = "Squadock.BetaConsent.v2.", EnrollmentPrefix="Squadock.BetaEnrollment.v2.";
    private readonly byte[] _challenge;
    public uint ServerPid { get; }
    public bool IsManualRepair { get; }
    public bool IsConsent { get; }
    public bool IsEnrollment { get; }
    public string Name { get; }
    public string LocalPath => @"\\.\pipe\" + Name;
    public byte[] ChallengeCopy() => _challenge.ToArray();

    private BetaPipeCorrelation(uint serverPid, ReadOnlySpan<byte> challenge,bool repair=false,bool consent=false,bool enrollment=false)
    {
        if ((repair?1:0)+(consent?1:0)+(enrollment?1:0)>1 || serverPid == 0 || challenge.Length != BetaUpdateTransfer.ChallengeBytes || challenge.IndexOfAnyExcept((byte)0) < 0)
            throw new InvalidDataException("Invalid beta pipe correlation.");
        ServerPid = serverPid; _challenge = challenge.ToArray(); IsManualRepair=repair; IsConsent=consent; IsEnrollment=enrollment;
        Name = (enrollment?EnrollmentPrefix:consent?ConsentPrefix:repair?RepairPrefix:Prefix) + serverPid.ToString(CultureInfo.InvariantCulture) + "." + Convert.ToHexString(_challenge).ToLowerInvariant();
    }

    public static BetaPipeCorrelation Create(uint serverPid) => new(serverPid, RandomNumberGenerator.GetBytes(BetaUpdateTransfer.ChallengeBytes));
    public static BetaPipeCorrelation FromChallenge(uint expectedServerPid, ReadOnlySpan<byte> challenge) => new(expectedServerPid, challenge);
    public static BetaPipeCorrelation CreateManualRepair(uint serverPid)=>new(serverPid,RandomNumberGenerator.GetBytes(BetaUpdateTransfer.ChallengeBytes),true);
    public static BetaPipeCorrelation CreateConsent(uint serverPid)=>new(serverPid,RandomNumberGenerator.GetBytes(BetaUpdateTransfer.ChallengeBytes),false,true);
    public static BetaPipeCorrelation CreateEnrollment(uint serverPid)=>new(serverPid,RandomNumberGenerator.GetBytes(BetaUpdateTransfer.ChallengeBytes),false,false,true);
    public static BetaPipeCorrelation ParseEnrollment(string name)
    {
        if(name is null||!name.StartsWith(EnrollmentPrefix,StringComparison.Ordinal))throw new InvalidDataException("Invalid manual enrollment namespace.");
        int period=name.IndexOf('.',EnrollmentPrefix.Length);
        if(period<0||!uint.TryParse(name.AsSpan(EnrollmentPrefix.Length,period-EnrollmentPrefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out uint pid)||pid==0)throw new InvalidDataException("Invalid enrollment server PID.");
        return ParseCore(name,pid,false,false,true);
    }
    public static BetaPipeCorrelation ParseConsent(string name)
    {
        if(name is null||!name.StartsWith(ConsentPrefix,StringComparison.Ordinal))throw new InvalidDataException("Invalid consent namespace.");
        int period=name.IndexOf('.',ConsentPrefix.Length);
        if(period<0||!uint.TryParse(name.AsSpan(ConsentPrefix.Length,period-ConsentPrefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out uint pid)||pid==0)throw new InvalidDataException("Invalid consent server PID.");
        return ParseCore(name,pid,false,true);
    }
    public static BetaPipeCorrelation ParseManualRepair(string name,uint expectedServerPid)=>ParseCore(name,expectedServerPid,true);
    // Strict commandline correlation parser, never process-opening authority.
    // Kernel server PID and held peer role must independently match afterward.
    public static BetaPipeCorrelation ParseManualRepair(string name)
    {
        if(name is null || !name.StartsWith(RepairPrefix,StringComparison.Ordinal)) throw new InvalidDataException("Invalid repair namespace.");
        int period=name.IndexOf('.',RepairPrefix.Length);
        if(period<0 || !uint.TryParse(name.AsSpan(RepairPrefix.Length,period-RepairPrefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out uint pid) || pid==0)
            throw new InvalidDataException("Invalid repair server PID.");
        return ParseCore(name,pid,true);
    }
    public static BetaPipeCorrelation Parse(string name, uint expectedServerPid)=>ParseCore(name,expectedServerPid,false);
    private static BetaPipeCorrelation ParseCore(string name,uint expectedServerPid,bool repair,bool consent=false,bool enrollment=false)
    {
        string prefix = (enrollment?EnrollmentPrefix:consent?ConsentPrefix:repair?RepairPrefix:Prefix) + expectedServerPid.ToString(CultureInfo.InvariantCulture) + ".";
        if (name.Length != prefix.Length + BetaUpdateTransfer.ChallengeBytes * 2 || !name.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException("Invalid beta pipe name.");
        string hex = name[prefix.Length..];
        if (hex.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')))
            throw new InvalidDataException("Invalid beta pipe name.");
        return new(expectedServerPid, Convert.FromHexString(hex),repair,consent,enrollment);
    }
    public override string ToString() => "BetaPipeCorrelation { redacted }";
}

public enum BetaPipePeerRole { Unknown, NormalInteractiveUser, ElevatedInteractiveAdministrator, NormalManualRepair }
public sealed record BetaPipePeerExpectation(uint ExpectedPid, uint SessionId, string AuthorizedNormalSid, BetaPipePeerRole Role)
{
    public override string ToString() => "BetaPipePeerExpectation { redacted }";
}

/// <summary>Positive observations from held process and file handles, kernel pipe
/// peer PID APIs and primary process-token queries. Never deserialize from IPC.
/// Ambiguous, missing, denied or unknown observations leave default false values.</summary>
public sealed record BetaPipePeerObservation
{
    public uint KernelPeerPidBefore { get; init; }
    public uint KernelPeerPidAfter { get; init; }
    public uint HeldProcessPid { get; init; }
    public bool ExpectedProcessHandleHeld { get; init; }
    public bool ProcessAlive { get; init; }
    public uint ProcessSessionId { get; init; }
    public uint TokenSessionId { get; init; }
    public string? UserSid { get; init; }
    public bool PrimaryToken { get; init; }
    public bool TokenRoleKnown { get; init; }
    public bool InteractiveUser { get; init; }
    public bool NotServiceOrSystem { get; init; }
    public bool NotAppContainer { get; init; }
    public bool Elevated { get; init; }
    public bool AdministratorEnabled { get; init; }
    public bool ProtectedInstalledImage { get; init; }
    public bool RegisteredInstallIdentity { get; init; }
    public bool NoReparseVerified { get; init; }
    public override string ToString() => "BetaPipePeerObservation { redacted }";
}

/// <summary>Conservative, side-effect-free gate. Supports local/domain and Entra
/// user SID shapes, same-account UAC only. Alternate credentials, service
/// accounts, session zero, query denial, and any mismatch fail closed.</summary>
public static class BetaPipePeerPolicy
{
    public static bool IsCanonicalUserSid(string? value)
    {
        if (value is null || value.Length is < 12 or > 90) return false;
        string[] fields = value.Split('-');
        if (fields.Length != 8 || fields[0] != "S" || fields[1] != "1" ||
            !((fields[2] == "5" && fields[3] == "21") || (fields[2] == "12" && fields[3] == "1"))) return false;
        return fields.Skip(4).All(field => uint.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out uint number) &&
            field == number.ToString(CultureInfo.InvariantCulture));
    }

    public static bool Allows(BetaPipePeerExpectation expected, BetaPipePeerObservation observed)
    {
        if (expected.ExpectedPid == 0 || expected.SessionId == 0 || !IsCanonicalUserSid(expected.AuthorizedNormalSid) ||
            observed.KernelPeerPidBefore != expected.ExpectedPid || observed.KernelPeerPidAfter != expected.ExpectedPid ||
            observed.HeldProcessPid != expected.ExpectedPid || !observed.ExpectedProcessHandleHeld || !observed.ProcessAlive ||
            observed.ProcessSessionId != expected.SessionId || observed.TokenSessionId != expected.SessionId ||
            !string.Equals(observed.UserSid, expected.AuthorizedNormalSid, StringComparison.Ordinal) ||
            !observed.PrimaryToken || !observed.TokenRoleKnown || !observed.InteractiveUser || !observed.NotServiceOrSystem ||
            !observed.NotAppContainer || !observed.ProtectedInstalledImage || !observed.RegisteredInstallIdentity || !observed.NoReparseVerified)
            return false;
        return expected.Role switch
        {
            BetaPipePeerRole.NormalInteractiveUser or BetaPipePeerRole.NormalManualRepair => !observed.Elevated && !observed.AdministratorEnabled,
            BetaPipePeerRole.ElevatedInteractiveAdministrator => observed.Elevated && observed.AdministratorEnabled,
            _ => false
        };
    }
}

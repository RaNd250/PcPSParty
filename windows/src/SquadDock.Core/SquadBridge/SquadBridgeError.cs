// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.SquadBridge;

/// <summary>
/// Mirrors the SB_* result codes in native/chiaki-party/squadbridge.h exactly.
/// Non-negative is success (only <see cref="Ok"/> is currently returned).
/// </summary>
public enum SquadBridgeError
{
    Ok = 0,
    NotOpen = -1,
    Internal = -2,
    InvalidArg = -3,
    NotSignedIn = -4,
    SignInRejected = -5,
    SignInFailed = -6,
    PartyUnavailable = -7,
    InvalidParty = -8,
    JoinRefused = -9,
    NotInParty = -10,
    AlreadyInParty = -11,
    MicDisabled = -12,
    PsnFailed = -13,
    Busy = -14,
    ConsoleUnavailable = -15,
}

public static class SquadBridgeErrorExtensions
{
    /// <summary>Converts a raw sb_* return value to the typed error/result.</summary>
    public static SquadBridgeError ToSquadBridgeError(this int code) => code switch
    {
        0 => SquadBridgeError.Ok,
        -1 => SquadBridgeError.NotOpen,
        -2 => SquadBridgeError.Internal,
        -3 => SquadBridgeError.InvalidArg,
        -4 => SquadBridgeError.NotSignedIn,
        -5 => SquadBridgeError.SignInRejected,
        -6 => SquadBridgeError.SignInFailed,
        -7 => SquadBridgeError.PartyUnavailable,
        -8 => SquadBridgeError.InvalidParty,
        -9 => SquadBridgeError.JoinRefused,
        -10 => SquadBridgeError.NotInParty,
        -11 => SquadBridgeError.AlreadyInParty,
        -12 => SquadBridgeError.MicDisabled,
        -13 => SquadBridgeError.PsnFailed,
        -14 => SquadBridgeError.Busy,
        -15 => SquadBridgeError.ConsoleUnavailable,
        _ => SquadBridgeError.Internal,
    };

    public static bool IsOk(this SquadBridgeError error) => error == SquadBridgeError.Ok;

    /// <summary>Human text, mirroring pcpsparty/squadbridge.py's ERROR_TEXT table.</summary>
    public static string ToErrorText(this SquadBridgeError error) => error switch
    {
        SquadBridgeError.Ok => "ok",
        SquadBridgeError.NotOpen => "bridge is not open",
        SquadBridgeError.Internal => "internal bridge error",
        SquadBridgeError.InvalidArg => "invalid argument",
        SquadBridgeError.NotSignedIn => "sign in first",
        SquadBridgeError.SignInRejected => "PSN rejected the sign-in or requires verification",
        SquadBridgeError.SignInFailed => "sign-in failed (network, rate limit or malformed NPSSO)",
        SquadBridgeError.PartyUnavailable => "party voice is unavailable in this build",
        SquadBridgeError.InvalidParty => "invalid party id",
        SquadBridgeError.JoinRefused => "join refused",
        SquadBridgeError.NotInParty => "not in a party",
        SquadBridgeError.AlreadyInParty => "already in a party; leave first",
        SquadBridgeError.MicDisabled => "microphone not enabled or the visit is not live",
        SquadBridgeError.PsnFailed => "PSN did not answer the request",
        SquadBridgeError.Busy => "a QR sign-in is already running",
        SquadBridgeError.ConsoleUnavailable => "no PS5 console is available for this join",
        _ => $"unknown error ({(int)error})",
    };
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SquadDock.Core.Psn;

/// <summary>
/// chiaki-ng's account ID encoding: a decimal PSN user_id as 8
/// little-endian bytes, base64-encoded. Ported from
/// pcpsparty/psn.py's account_id_from_user_id (itself chiaki-ng's
/// to_bytes_little_endian(stoll(user_id), 8) + base64).
/// </summary>
public static class PsnAccountId
{
    private static readonly Regex UserIdPattern = new("^[0-9]{1,19}$", RegexOptions.Compiled);

    public static bool IsValidUserIdFormat(string? userId) =>
        !string.IsNullOrEmpty(userId) && UserIdPattern.IsMatch(userId);

    /// <summary>Encodes a decimal user_id string as the base64 little-endian account ID.</summary>
    public static string FromUserId(string userId)
    {
        if (!IsValidUserIdFormat(userId) || !long.TryParse(userId, NumberStyles.None,
                CultureInfo.InvariantCulture, out long value) || value <= 0)
        {
            // A 19-digit value that overflows long (>= 2^63) fails TryParse,
            // matching Python's explicit `0 < value < 2 ** 63` range check.
            throw new PsnLoginException("Sony returned an invalid account identifier.");
        }
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        return Convert.ToBase64String(bytes);
    }

    /// <summary>Decodes a base64 little-endian account ID back to its decimal user_id string.</summary>
    public static string ToUserId(string accountId)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(accountId);
        }
        catch (FormatException)
        {
            throw new PsnLoginException("Invalid account identifier.");
        }
        if (bytes.Length != 8)
        {
            throw new PsnLoginException("Invalid account identifier.");
        }
        long value = BinaryPrimitives.ReadInt64LittleEndian(bytes);
        if (value <= 0)
        {
            throw new PsnLoginException("Invalid account identifier.");
        }
        return value.ToString(CultureInfo.InvariantCulture);
    }
}

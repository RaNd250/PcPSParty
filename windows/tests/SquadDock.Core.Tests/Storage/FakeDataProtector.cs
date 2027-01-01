// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Storage;

namespace SquadDock.Core.Tests.Storage;

/// <summary>
/// Stand-in for DPAPI in SquadDock.Core.Tests (which cannot reference
/// System.Security.Cryptography.ProtectedData: that API is Windows-only and
/// this test project must keep running on Linux CI). XORs every byte with a
/// fixed, non-zero key so encrypted output never contains the plaintext as a
/// substring (see FileTokenStoreTests.Save_NeverWritesThePlaintextTokenToDisk)
/// without needing a real cipher to prove FileTokenStore never writes
/// plaintext.
/// </summary>
internal sealed class FakeDataProtector : IDataProtector
{
    private const byte XorKey = 0x5A;

    public bool ThrowOnProtect;
    public bool ThrowOnUnprotect;

    public byte[] Protect(byte[] plaintext)
    {
        if (ThrowOnProtect)
        {
            throw new InvalidOperationException("fake protector refused to encrypt");
        }
        return Xor(plaintext);
    }

    public byte[] Unprotect(byte[] protectedBytes)
    {
        if (ThrowOnUnprotect)
        {
            throw new System.Security.Cryptography.CryptographicException("fake protector refused to decrypt");
        }
        return Xor(protectedBytes);
    }

    private static byte[] Xor(byte[] input)
    {
        byte[] output = new byte[input.Length];
        for (int i = 0; i < input.Length; i++)
        {
            output[i] = (byte)(input[i] ^ XorKey);
        }
        return output;
    }
}

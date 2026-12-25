using System.Numerics;
using System.Text;
using CodexNetworking.Transport;
using CodexNetworking.Transport.Crypto;

namespace CodexEngine.Tests;

/// <summary>ChaCha20, Poly1305 and the AEAD against the vectors of RFC 8439 and independent implementations; keys, nonces and connect tokens.</summary>
static class NetCryptoTests
{
    static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", ""));
    static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    static byte[] Counting(int from, int count) => [.. Enumerable.Range(from, count).Select(i => (byte)i)];
    static byte[] Bytes(Random random, int count) { var bytes = new byte[count]; random.NextBytes(bytes); return bytes; }

    const string Sunscreen = "Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, sunscreen would be it.";

    static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    [Test]
    public static void ChaCha20MatchesTheRfcVectors()
    {
        var block = new byte[64];
        ChaCha20.Block(Counting(0, 32), Hex("000000090000004a00000000"), 1, block);
        Check.That(Hex(block) == "10f1e7e4d13b5915500fdd1fa32071c4c7d1f4c733c068030422aa9ac3d46c4ed2826446079faa0914c2d705d98b02a2b5129cd1de164eb9cbd083e8a2503c4e", "RFC 8439 2.3.2");
        ChaCha20.Block(new byte[32], new byte[12], 0, block);
        Check.That(Hex(block) == "76b8e0ada0f13d90405d6ae55386bd28bdd219b8a08ded1aa836efcc8b770dc7da41597c5157488d7724e03fb8d84a376a43b8f41518a11cc387b669b2ee6586", "RFC 8439 A.1 #1");
        byte[] text = Encoding.ASCII.GetBytes(Sunscreen);
        ChaCha20.Xor(Counting(0, 32), Hex("000000000000004a00000000"), 1, text);
        Check.That(Hex(text) == "6e2e359a2568f98041ba0728dd0d6981e97e7aec1d4360c20a27afccfd9fae0bf91b65c5524733ab8f593dabcd62b3571639d624e65152ab8f530c359f0861d807ca0dbf500d6a6156a38e088a22b65e52bc514d16ccf806818ce91ab77937365af90bbf74a35be6b40b8eedf2785e42874d", "RFC 8439 2.4.2");
        ChaCha20.Xor(Counting(0, 32), Hex("000000000000004a00000000"), 1, text);
        Check.That(Encoding.ASCII.GetString(text) == Sunscreen, "the same call decrypts");
        Check.That(Throws(() => ChaCha20.Block(new byte[31], new byte[12], 0, new byte[64])) && Throws(() => ChaCha20.Block(new byte[32], new byte[12], 0, new byte[63])) && Throws(() => ChaCha20.Xor(new byte[32], new byte[11], 0, new byte[1])), "wrong sizes throw");
    }

    /// <summary>Any length is the data under consecutive keystream blocks.</summary>
    [Test]
    public static void XorIsTheKeystreamForEveryLength()
    {
        var random = new Random(1);
        byte[] key = Bytes(random, 32), nonce = Bytes(random, 12), stream = new byte[320];
        for (int b = 0; b < 5; b++) ChaCha20.Block(key, nonce, (uint)(uint.MaxValue - 1 + b), stream.AsSpan(b * 64)); // (the counter wraps)
        for (int length = 0; length <= 320; length++)
        {
            byte[] data = Bytes(random, length), copy = [.. data];
            ChaCha20.Xor(key, nonce, uint.MaxValue - 1, data);
            for (int i = 0; i < length; i++) Check.That(data[i] == (byte)(copy[i] ^ stream[i]), $"length {length}, byte {i}");
        }
    }

    static byte[] Mac(byte[] key, byte[] message) { var tag = new byte[16]; Poly1305.Mac(key, message, tag); return tag; }

    [Test]
    public static void Poly1305MatchesTheRfcVectors()
    {
        Check.That(Hex(Mac(Hex("85d6be7857556d337f4452fe42d506a80103808afb0db2fd4abff6af4149f51b"), Encoding.ASCII.GetBytes("Cryptographic Forum Research Group"))) == "a8061dc1305136c6c22b8baf0c0127a9", "RFC 8439 2.5.2");
        string zeros = new string('0', 32), ones = new string('f', 32);
        // The appendix's corner cases (A.3 #7 to #11): results around the modulus 2^130 - 5.
        Check.That(Hex(Mac(Hex("02" + zeros[2..] + zeros), Hex(ones))) == "03" + zeros[2..], "#7: the reduction must be complete");
        Check.That(Hex(Mac(Hex("02" + zeros[2..] + ones), Hex("02" + zeros[2..]))) == "03" + zeros[2..], "#8: the final addition wraps at 2^128");
        Check.That(Hex(Mac(Hex("01" + zeros[2..] + zeros), Hex(ones + "f0" + ones[2..] + "11" + zeros[2..]))) == "05" + zeros[2..], "#9");
        Check.That(Hex(Mac(Hex("01" + zeros[2..] + zeros), Hex(ones + "fb" + string.Concat(Enumerable.Repeat("fe", 15)) + string.Concat(Enumerable.Repeat("01", 16))))) == zeros, "#10: exactly the modulus is zero");
        Check.That(Hex(Mac(Hex("02" + zeros[2..] + zeros), Hex("fd" + ones[2..]))) == "fa" + ones[2..], "#11");
    }

    /// <summary>The definition, in big integers.</summary>
    static byte[] ReferenceMac(byte[] key, byte[] message)
    {
        BigInteger r = new BigInteger(key.AsSpan(0, 16), true) & BigInteger.Parse("00ffffffc0ffffffc0ffffffc0fffffff", System.Globalization.NumberStyles.HexNumber);
        BigInteger s = new(key.AsSpan(16, 16), true), p = (BigInteger.One << 130) - 5, h = 0;
        for (int i = 0; i < message.Length; i += 16)
        {
            int n = Math.Min(16, message.Length - i);
            h = (h + new BigInteger(message.AsSpan(i, n), true) + (BigInteger.One << (8 * n))) * r % p;
        }
        byte[] sum = ((h + s) & ((BigInteger.One << 128) - 1)).ToByteArray(true);
        Array.Resize(ref sum, 16);
        return sum;
    }

    [Test]
    public static void Poly1305MatchesTheDefinitionInAnyPieces()
    {
        var random = new Random(2);
        for (int round = 0; round < 3000; round++)
        {
            byte[] key = Bytes(random, 32), message = Bytes(random, random.Next(0, 100));
            if (round % 3 == 0) Array.Fill(message, (byte)0xFF); // long carries
            if (round % 6 == 0) Array.Fill(key, (byte)0xFF);
            byte[] expected = ReferenceMac(key, message);
            Check.That(Mac(key, message).AsSpan().SequenceEqual(expected), $"round {round}, {message.Length} bytes");
            var state = new Poly1305(key, stackalloc byte[16]);
            for (int at = 0; at < message.Length;)
            {
                int take = Math.Min(random.Next(0, 40), message.Length - at);
                state.Update(message.AsSpan(at, take));
                at += take;
            }
            var tag = new byte[16];
            state.Finish(tag);
            Check.That(tag.AsSpan().SequenceEqual(expected), "fed in pieces");
            Check.That(Poly1305.TagsEqual(tag, expected), "equal tags");
            tag[random.Next(16)] ^= (byte)(1 << random.Next(8));
            Check.That(!Poly1305.TagsEqual(tag, expected), "one bit apart");
        }
        Check.That(!Poly1305.TagsEqual(new byte[15], new byte[16]) && !Poly1305.TagsEqual(new byte[15], new byte[15]), "short tags are never equal");
        Check.That(Throws(() => new Poly1305(new byte[31], new byte[16])) && Throws(() => new Poly1305(new byte[32], new byte[16]).Finish(new byte[15])), "wrong sizes throw");
    }

    [Test]
    public static void TheAeadMatchesTheRfcAndThePlatform()
    {
        byte[] data = Encoding.ASCII.GetBytes(Sunscreen), tag = new byte[16];
        byte[] key = Counting(0x80, 32), nonce = Hex("070000004041424344454647"), aad = Hex("50515253c0c1c2c3c4c5c6c7");
        ChaCha20Poly1305.Seal(key, nonce, aad, data, tag);
        Check.That(Hex(data) == "d31a8d34648e60db7b86afbc53ef7ec2a4aded51296e08fea9e2b5a736ee62d63dbea45e8ca9671282fafb69da92728b1a71de0a9e060b2905d6a5b67ecd3b3692ddbd7f2d778b8c9803aee328091b58fab324e4fad675945585808b4831d7bc3ff4def08e4b7a9de576d26586cec64b6116", "RFC 8439 2.8.2 ciphertext");
        Check.That(Hex(tag) == "1ae10b594f09e26a7e902ecbd0600691", "RFC 8439 2.8.2 tag");
        Check.That(ChaCha20Poly1305.Open(key, nonce, aad, data, tag) && Encoding.ASCII.GetString(data) == Sunscreen, "it opens");
        if (!System.Security.Cryptography.ChaCha20Poly1305.IsSupported) return;
        var random = new Random(3);
        for (int i = 0; i < 300; i++)
        {
            byte[] plain = Bytes(random, random.Next(0, 300)), ours = [.. plain], theirs = new byte[plain.Length], ourTag = new byte[16], theirTag = new byte[16];
            key = Bytes(random, 32); nonce = Bytes(random, 12); aad = Bytes(random, random.Next(0, 40));
            ChaCha20Poly1305.Seal(key, nonce, aad, ours, ourTag);
            using var platform = new System.Security.Cryptography.ChaCha20Poly1305(key);
            platform.Encrypt(nonce, plain, theirs, theirTag, aad);
            Check.That(ours.AsSpan().SequenceEqual(theirs) && ourTag.AsSpan().SequenceEqual(theirTag), "the platform's implementation gives the same bytes");
        }
    }

    [Test]
    public static void AnyChangedBitIsRejectedAndLeavesTheDataAlone()
    {
        var random = new Random(4);
        byte[] key = Bytes(random, 32), aad = Bytes(random, 21), packet = new byte[40 + SessionKeys.TagSize];
        random.NextBytes(packet.AsSpan(0, 40));
        byte[] plain = packet[..40];
        Check.That(SessionKeys.Seal(key, SessionKeys.PurposeSession, 2, 77, aad, packet, 40) == 56, "the sealed length");
        for (int bit = 0; bit < packet.Length * 8; bit++)
        {
            byte[] bad = [.. packet];
            bad[bit / 8] ^= (byte)(1 << bit % 8);
            byte[] before = [.. bad];
            Check.That(!SessionKeys.Open(key, SessionKeys.PurposeSession, 2, 77, aad, bad) && bad.AsSpan().SequenceEqual(before), $"bit {bit} changed");
        }
        for (int bit = 0; bit < aad.Length * 8; bit++)
        {
            byte[] bad = [.. aad];
            bad[bit / 8] ^= (byte)(1 << bit % 8);
            Check.That(!SessionKeys.Open(key, SessionKeys.PurposeSession, 2, 77, bad, [.. packet]), $"header bit {bit} changed");
        }
        Check.That(!SessionKeys.Open(key, SessionKeys.PurposeDenied, 2, 77, aad, [.. packet]), "another purpose");
        Check.That(!SessionKeys.Open(key, SessionKeys.PurposeSession, 3, 77, aad, [.. packet]), "another fragment");
        Check.That(!SessionKeys.Open(key, SessionKeys.PurposeSession, 2, 78, aad, [.. packet]), "another counter");
        Check.That(!SessionKeys.Open(Bytes(random, 32), SessionKeys.PurposeSession, 2, 77, aad, [.. packet]), "another key");
        Check.That(!SessionKeys.Open(key, SessionKeys.PurposeSession, 2, 77, aad, new byte[15]), "shorter than a tag");
        Check.That(SessionKeys.Open(key, SessionKeys.PurposeSession, 2, 77, aad, packet) && packet.AsSpan(0, 40).SequenceEqual(plain), "the original opens");
    }

    [Test]
    public static void SessionKeysDependOnTheSecretAndBothSalts()
    {
        var random = new Random(5);
        byte[] secret = Bytes(random, 32);
        (string, string) Keys(byte[] s, ulong client, ulong server)
        {
            byte[] a = new byte[32], b = new byte[32];
            SessionKeys.Derive(s, client, server, a, b);
            return (Hex(a), Hex(b));
        }
        var keys = Keys(secret, 1, 2);
        Check.That(keys == Keys(secret, 1, 2) && keys.Item1 != keys.Item2, "repeatable, and each direction has its own");
        var seen = new HashSet<string> { keys.Item1, keys.Item2 };
        foreach (var other in new[] { Keys(secret, 3, 2), Keys(secret, 1, 3), Keys(secret, 1, 2 | 1UL << 32), Keys(Bytes(random, 32), 1, 2), Keys(secret, 2, 1) })
            Check.That(seen.Add(other.Item1) && seen.Add(other.Item2), "any other input gives other keys");
        var nonces = new HashSet<string>();
        foreach (byte purpose in new byte[] { 0, 1, 2, 3 })
            foreach (byte fragment in new byte[] { 0, 1, 63 })
                foreach (ulong counter in new ulong[] { 0, 1, 65536, ulong.MaxValue })
                {
                    var nonce = new byte[12];
                    SessionKeys.WriteNonce(nonce, purpose, fragment, counter);
                    Check.That(nonces.Add(Hex(nonce)), "nonces never repeat");
                }
    }

    [Test]
    public static void SixteenBitSequencesExtendToTheNearestCounter()
    {
        Check.That(SessionKeys.ExtendSequence(1234, 0, false) == 1234, "nothing seen: as it is");
        var random = new Random(6);
        for (int i = 0; i < 100000; i++)
        {
            ulong highest = (ulong)random.NextInt64(0, 1L << random.Next(17, 48));
            long delta = random.Next(-32767, 32768);
            if ((long)highest + delta < 0) continue;
            ulong counter = (ulong)((long)highest + delta);
            Check.That(SessionKeys.ExtendSequence((ushort)counter, highest, true) == counter, $"{counter} after {highest}");
        }
    }

    [Test]
    public static void ConnectTokensOpenOnlyWithTheirKeyAndProtocol()
    {
        byte[] key = Counting(1, 32), scratch = new byte[ConnectToken.SecretSize], material = new byte[32];
        var random = new XorShiftRandom(9);
        ConnectToken token = ConnectTokenFactory.Create(key, 55, 0xABCDEF, 1000, random), other = ConnectTokenFactory.Create(key, 55, 0xABCDEF, 1000, random);
        Check.That(token is { ClientId: 0xABCDEF, ExpiresAt: 1000 } && token.Bytes.Length == ConnectToken.Size && !token.Bytes.AsSpan().SequenceEqual(other.Bytes), "every token is fresh");
        Check.That(ConnectTokenFactory.TryOpen(key, 55, token.Bytes, scratch, out long expires, out ulong client, material) && expires == 1000 && client == 0xABCDEF && material.AsSpan().SequenceEqual(token.KeyMaterial), "the host reads what the backend sealed");
        Check.That(scratch.All(b => b == 0), "the scratch holds no secret afterwards");
        Check.That(token.Bytes.AsSpan().IndexOf(token.KeyMaterial.AsSpan(0, 8)) < 0, "the key material is not readable in the token");
        Check.That(!ConnectTokenFactory.TryOpen(key, 56, token.Bytes, scratch, out _, out _, material), "another protocol");
        Check.That(!ConnectTokenFactory.TryOpen(Counting(2, 32), 55, token.Bytes, scratch, out _, out _, material), "another key");
        for (int i = 0; i < ConnectToken.Size; i++)
        {
            byte[] bad = [.. token.Bytes];
            bad[i] ^= 0x40;
            Check.That(!ConnectTokenFactory.TryOpen(key, 55, bad, scratch, out expires, out client, material) && expires == 0 && client == 0, $"byte {i} changed");
        }
        Check.That(!ConnectTokenFactory.TryOpen(key, 55, token.Bytes.AsSpan(1), scratch, out _, out _, material) && !ConnectTokenFactory.TryOpen(key, 55, token.Bytes, new byte[3], out _, out _, material), "too short");
        Check.That(Throws(() => ConnectTokenFactory.Create(new byte[16], 1, 1, 1, random)), "a short token key is refused");
    }

    [Test]
    public static void AcceptedTokensAreRememberedUntilTheyExpire()
    {
        var memory = new TokenReplayMemory(4);
        byte[] Token(int i) { var t = new byte[ConnectToken.Size]; t[0] = (byte)i; t[11] = (byte)(i * 3); return t; }
        Check.That(!memory.SeenOrRemember(Token(1), 100, 50), "first use");
        Check.That(memory.SeenOrRemember(Token(1), 100, 99), "a replay");
        Check.That(!memory.SeenOrRemember(Token(1), 200, 100), "expired entries do not count");
        for (int i = 2; i <= 4; i++) Check.That(!memory.SeenOrRemember(Token(i), 200, 100), "others");
        Check.That(memory.SeenOrRemember(Token(4), 200, 100) && memory.SeenOrRemember(Token(2), 200, 100), "all still remembered");
        Check.That(!memory.SeenOrRemember(Token(5), 200, 100) && memory.SeenOrRemember(Token(5), 200, 100), "a full memory forgets its oldest");
    }

    [Test]
    public static void RandomSourcesFillEveryByte()
    {
        using var crypto = new CryptoRandom();
        Check.That(crypto.NextUInt64() != crypto.NextUInt64(), "the cryptographic source varies");
        XorShiftRandom a = new(3), b = new(3), zero = new(0);
        Check.That(a.NextUInt64() == b.NextUInt64() && zero.NextUInt64() != 0, "the deterministic one repeats");
        for (int i = 0; i < 1000; i++) Check.That(a.NextDouble() is >= 0 and < 1, "in [0, 1)");
        for (int length = 0; length < 20; length++)
        {
            var bytes = new byte[length + 1];
            bool[] touched = new bool[length];
            for (int k = 0; k < 40; k++) { SessionKeys.FillRandom(a, bytes.AsSpan(0, length)); for (int i = 0; i < length; i++) touched[i] |= bytes[i] != 0; }
            Check.That(touched.All(t => t) && bytes[length] == 0, "every byte asked for and none beyond");
        }
    }
}

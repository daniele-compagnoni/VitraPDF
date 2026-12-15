using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace VitraPdf.Signing;

/// <summary>
/// The standard security handler of an encrypted PDF, as far as appending to one needs: it finds the
/// file's key from a password, and encrypts the strings and streams of new objects with it. qpdf reads
/// encrypted files and writes whole ones, but cannot append.
/// </summary>
internal sealed class PdfEncryption
{
    private enum Cipher { None, Rc4, Aes128, Aes256 }

    private static readonly byte[] Padding =
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
    ];

    private readonly byte[] _key;
    private readonly Cipher _strings, _streams;

    private PdfEncryption(byte[] key, bool owner, Cipher strings, Cipher streams) =>
        (_key, IsOwner, _strings, _streams) = (key, owner, strings, streams);

    /// <summary>Whether the password given is the owner's, which lifts the author's restrictions.</summary>
    public bool IsOwner { get; }

    /// <summary>What the file says about its encryption.</summary>
    public sealed record Parameters(int V, int R, int Bits, int P, byte[] O, byte[] U, byte[] OE, byte[] UE, byte[] Id,
        bool EncryptMetadata, string StringMethod, string StreamMethod);

    /// <returns>Null when the password does not open the file, or the scheme is not one we know.</returns>
    public static PdfEncryption? Open(Parameters file, string password)
    {
        var (strings, streams) = file.V switch
        {
            1 or 2 => (Cipher.Rc4, Cipher.Rc4),
            4 or 5 => (Method(file.StringMethod), Method(file.StreamMethod)),
            _ => ((Cipher?)null, (Cipher?)null),
        };
        if (strings is not { } s || streams is not { } t) return null;

        var found = file.R switch
        {
            2 or 3 or 4 => OldKey(file, password),
            5 or 6 => NewKey(file, password),
            _ => null,
        };
        return found is var (key, owner) ? new PdfEncryption(key, owner, s, t) : null;
    }

    private static Cipher? Method(string name) => name switch
    {
        "/None" or "/Identity" => Cipher.None,
        "/V2" => Cipher.Rc4,
        "/AESV2" => Cipher.Aes128,
        "/AESV3" => Cipher.Aes256,
        _ => null,
    };

    public byte[] EncryptString(int id, int generation, byte[] data) => Encrypt(_strings, id, generation, data);

    public byte[] EncryptStream(int id, int generation, byte[] data) => Encrypt(_streams, id, generation, data);

    private byte[] Encrypt(Cipher cipher, int id, int generation, byte[] data)
    {
        switch (cipher)
        {
            case Cipher.None:
                return data;
            case Cipher.Rc4:
                return Rc4(ObjectKey(id, generation, aes: false), data);
            default:
                using (var aes = Aes.Create())
                {
                    aes.Key = cipher == Cipher.Aes256 ? _key : ObjectKey(id, generation, aes: true);
                    var iv = RandomNumberGenerator.GetBytes(16);
                    return [.. iv, .. aes.EncryptCbc(data, iv)];
                }
        }
    }

    private byte[] ObjectKey(int id, int generation, bool aes)
    {
        List<byte> input = [.. _key, (byte)id, (byte)(id >> 8), (byte)(id >> 16), (byte)generation, (byte)(generation >> 8)];
        if (aes) input.AddRange("sAlT"u8);
        return MD5.HashData(input.ToArray())[..Math.Min(_key.Length + 5, 16)];
    }

    // ---- revisions 2 to 4: MD5 and RC4 ----

    private static (byte[], bool)? OldKey(Parameters file, string password)
    {
        if (file.O.Length < 32 || file.U.Length < 32) return null;
        var given = Pad(Encoding.Latin1.GetBytes(password));
        int length = file.R == 2 ? 5 : Math.Clamp(file.Bits / 8, 5, 16);

        // As the owner's password it unlocks the user's, which is stored in /O.
        var ownerKey = MD5.HashData(given);
        if (file.R >= 3)
            for (int i = 0; i < 50; i++) ownerKey = MD5.HashData(ownerKey);
        ownerKey = ownerKey[..length];
        var user = file.O[..32];
        if (file.R == 2) user = Rc4(ownerKey, user);
        else
            for (int i = 19; i >= 0; i--) user = Rc4(Xor(ownerKey, i), user);
        if (Check(file, user, length) is { } asOwner) return (asOwner, true);
        return Check(file, given, length) is { } asUser ? (asUser, false) : null;
    }

    private static byte[]? Check(Parameters file, byte[] padded, int length)
    {
        var input = new List<byte>(padded);
        input.AddRange(file.O[..32]);
        var p = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(p, file.P);
        input.AddRange(p);
        input.AddRange(file.Id);
        if (file.R >= 4 && !file.EncryptMetadata) input.AddRange([0xFF, 0xFF, 0xFF, 0xFF]);
        var key = MD5.HashData(input.ToArray());
        if (file.R >= 3)
            for (int i = 0; i < 50; i++) key = MD5.HashData(key.AsSpan(0, length));
        key = key[..length];

        if (file.R == 2) return Rc4(key, Padding).AsSpan().SequenceEqual(file.U.AsSpan(0, 32)) ? key : null;
        var check = MD5.HashData([.. Padding, .. file.Id]);
        for (int i = 0; i < 20; i++) check = Rc4(Xor(key, i), check);
        return check.AsSpan().SequenceEqual(file.U.AsSpan(0, 16)) ? key : null;
    }

    private static byte[] Pad(byte[] password) => [.. password.Take(32), .. Padding.Take(32 - Math.Min(password.Length, 32))];

    private static byte[] Xor(byte[] key, int with) => key.Select(b => (byte)(b ^ with)).ToArray();

    private static byte[] Rc4(byte[] key, ReadOnlySpan<byte> data)
    {
        Span<byte> state = stackalloc byte[256];
        for (int n = 0; n < 256; n++) state[n] = (byte)n;
        for (int n = 0, m = 0; n < 256; n++)
        {
            m = (m + state[n] + key[n % key.Length]) & 255;
            (state[n], state[m]) = (state[m], state[n]);
        }
        var output = new byte[data.Length];
        for (int n = 0, i = 0, j = 0; n < data.Length; n++)
        {
            i = (i + 1) & 255;
            j = (j + state[i]) & 255;
            (state[i], state[j]) = (state[j], state[i]);
            output[n] = (byte)(data[n] ^ state[(state[i] + state[j]) & 255]);
        }
        return output;
    }

    // ---- revisions 5 and 6: AES-256 ----

    private static (byte[], bool)? NewKey(Parameters file, string password)
    {
        if (file.O.Length < 48 || file.U.Length < 48 || file.OE.Length < 32 || file.UE.Length < 32) return null;
        var secret = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC));
        if (secret.Length > 127) secret = secret[..127];
        var u = file.U[..48];

        if (Hash(file.R, secret, file.O[32..40], u).AsSpan().SequenceEqual(file.O.AsSpan(0, 32)))
            return (Unwrap(Hash(file.R, secret, file.O[40..48], u), file.OE), true);
        if (Hash(file.R, secret, u[32..40], []).AsSpan().SequenceEqual(u.AsSpan(0, 32)))
            return (Unwrap(Hash(file.R, secret, u[40..48], []), file.UE), false);
        return null;
    }

    private static byte[] Unwrap(byte[] key, byte[] wrapped)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(wrapped.AsSpan(0, 32), new byte[16], PaddingMode.None);
    }

    private static byte[] Hash(int revision, byte[] password, byte[] salt, byte[] user)
    {
        var k = SHA256.HashData([.. password, .. salt, .. user]);
        if (revision == 5) return k;

        using var aes = Aes.Create();
        for (int round = 0; ; round++)
        {
            byte[] once = [.. password, .. k, .. user];
            var block = new byte[once.Length * 64];
            for (int i = 0; i < 64; i++) once.CopyTo(block, i * once.Length);
            aes.Key = k[..16];
            var e = aes.EncryptCbc(block, k.AsSpan(16, 16), PaddingMode.None);
            k = (e.Take(16).Sum(b => b) % 3) switch
            {
                0 => SHA256.HashData(e),
                1 => SHA384.HashData(e),
                _ => SHA512.HashData(e),
            };
            if (round >= 63 && e[^1] <= round - 31) return k[..32];
        }
    }
}

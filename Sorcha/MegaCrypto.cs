using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// Mega's client-side encryption, as its own clients do it (the self-check's node keys and names are a real public
// folder's, mod 133526). A link's folder key decrypts each node's key (AES-128-ECB). A file's key is 32 bytes: its AES
// key is the two halves XORed, bytes 16 to 24 are the CTR nonce and bytes 24 to 32 the expected MAC. A node's
// attributes are AES-CBC with a zero IV under its AES key, "MEGA" followed by JSON whose n is its name.
internal static class MegaCrypto
{
    private const int MaxAttributeBytes = 64 << 10;

    // A node key and the name its attributes give, from the API's "k" (owner:key pairs joined by '/') and "a". Each
    // pair is tried with the folder's key; the one whose attributes decrypt is the node's (a public folder's nodes
    // carry two pairs, both under the link's key). Null when none does.
    public static (byte[] Key, string Name)? NodeKey(string pairs, string attributes, byte[] folderKey)
    {
        foreach (var pair in pairs.Split('/'))
        {
            var colon = pair.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0 || FromBase64Url(pair[(colon + 1)..]) is not { Length: 16 or 32 } encrypted)
                continue;
            using var aes = Aes.Create();
            aes.Key = folderKey;
            var key = aes.DecryptEcb(encrypted, PaddingMode.None);
            if (Name(key, attributes) is { } name)
                return (key, name);
        }
        return null;
    }

    // A node's name from its attributes under its key (32 bytes for a file, 16 for a folder), or null.
    public static string? Name(byte[] nodeKey, string attributes)
    {
        if (FromBase64Url(attributes) is not { Length: > 0 and <= MaxAttributeBytes } bytes || bytes.Length % 16 != 0)
            return null;
        using var aes = Aes.Create();
        aes.Key = AesKey(nodeKey);
        var plain = aes.DecryptCbc(bytes, new byte[16], PaddingMode.None);
        var text = Encoding.UTF8.GetString(plain).TrimEnd('\0');
        if (!text.StartsWith("MEGA{", StringComparison.Ordinal))
            return null;
        try
        {
            using var json = JsonDocument.Parse(text[4..]);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("n", out var name)
                && name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } found ? found : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A file key's AES key (the halves XORed); a folder key is its own.
    public static byte[] AesKey(byte[] nodeKey)
    {
        if (nodeKey.Length == 16)
            return nodeKey;
        var key = new byte[16];
        for (var index = 0; index < 16; index++)
            key[index] = (byte)(nodeKey[index] ^ nodeKey[index + 16]);
        return key;
    }

    public static byte[]? FromBase64Url(string text)
    {
        if (text.Length == 0 || text.Length % 4 == 1)
            return null;
        var padded = text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - text.Length % 4) % 4);
        try
        {
            return Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            return null;
        }
    }

#if DEBUG
    public static void SelfCheck()
    {
        // Mod 133526's public folder (its key is on its XMA page): one of its modpacks, as Mega's API listed it.
        var folderKey = FromBase64Url("_hsF-gsqWhDxhHloIlzCSA")!;
        const string pairs = "8T83DBrA:XchDYl_7yYtMmnCh44Ol1kXerYQMBWocPGNOVe8QQL0/EWtRwbaB:fO-xXKhPRs-SEl2I0sgPmQ240MX1LdH5fpfyg-nr7aQ";
        const string attributes = "n_coNxx0fJ4dKAiyp53z4lLVCgZFFVA8EcrA8p2haG8e6bBskLveBJQ2AYKzxZroiaWb2ngMN5CchE-oRa_nNTJr-fIfRVToIGA4JuKOQDw";
        if (NodeKey(pairs, attributes, folderKey) is not { Name: "Edith Lashes & Brows Delicate.pmp", Key.Length: 32 }
            || NodeKey("8T83DBrA:" + new string('A', 43), attributes, folderKey) is not null
            || NodeKey(pairs, attributes, new byte[16]) is not null || NodeKey("no pair", attributes, folderKey) is not null
            || NodeKey(pairs, attributes[..^1], folderKey) is not null)
            throw new InvalidOperationException("A Mega node's key and name must come only from its link's key.");

        // A file key from its parts: the AES key is the halves XORed, so the first half is chosen to give it.
        static byte[] FileKey(byte[] aesKey, byte[] nonce, byte[] mac)
        {
            var key = new byte[32];
            nonce.CopyTo(key, 16);
            mac.CopyTo(key, 24);
            for (var index = 0; index < 16; index++)
                key[index] = (byte)(aesKey[index] ^ key[index + 16]);
            return key;
        }
        var aesKey = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(8);
        var plain = RandomNumberGenerator.GetBytes(3 * 1048576 + 12345);
        // CTR is its own inverse: one pass encrypts the plain bytes, a second one gives them back with their MAC.
        var cipher = (byte[])plain.Clone();
        MegaDecryptor.Process(cipher, FileKey(aesKey, nonce, new byte[8]));
        var mac = MegaDecryptor.Process((byte[])cipher.Clone(), FileKey(aesKey, nonce, new byte[8]));
        var key = FileKey(aesKey, nonce, mac);
        if (!MegaDecryptor.Matches(cipher, key, out var decrypted) || !decrypted.AsSpan().SequenceEqual(plain)
            || MegaDecryptor.Matches(cipher, FileKey(aesKey, nonce, new byte[8]), out _))
            throw new InvalidOperationException("A Mega file must decrypt to its plain bytes and match its MAC.");
        cipher[2 * 1048576] ^= 1;
        if (MegaDecryptor.Matches(cipher, key, out _))
            throw new InvalidOperationException("A Mega file with a changed byte must fail its MAC.");
        if (MegaDecryptor.ChunkEnd(0) != 131072 || MegaDecryptor.ChunkEnd(131072) != 393216 || MegaDecryptor.ChunkEnd(4718591) != 4718592
            || MegaDecryptor.ChunkEnd(4718592) != 5767168 || MegaDecryptor.ChunkEnd(5767168 + 5) != 6815744)
            throw new InvalidOperationException("Mega's MAC chunks grow by 128 KB up to 1 MB.");
    }
#endif
}

// Decrypts one Mega file as it downloads and checks it against the MAC its key holds, so a file that is not the one the
// link names (a damaged transfer, or a storage server sending something else) never reaches the disk as a package.
// Feed it Mega's chunks in order (ChunkEnd gives each one's end): AES-128-CTR with the key's nonce and a 64-bit block
// counter, and per chunk a CBC-MAC of the plain bytes (IV nonce || nonce, zero padded), folded into the file's MAC.
internal sealed class MegaDecryptor : IDisposable
{
    private const int FirstChunk = 128 << 10;
    private const int LargestChunk = 1 << 20;
    // The first eight chunks are 128 KB, 256 KB ... 1 MB (4.5 MB in all); every later one is 1 MB.
    private const long GrowingChunks = 36L * FirstChunk;
    private readonly Aes aes = Aes.Create();
    private readonly byte[] nonce;
    private readonly byte[] expected;
    private readonly byte[] fileMac = new byte[16];
    private readonly byte[] chunkIv = new byte[16];
    private readonly byte[] counters = new byte[LargestChunk];
    private readonly byte[] work = new byte[LargestChunk];
    private long next;

    public MegaDecryptor(byte[] fileKey)
    {
        if (fileKey.Length != 32)
            throw new ArgumentException("A Mega file key is 32 bytes.", nameof(fileKey));
        aes.Key = MegaCrypto.AesKey(fileKey);
        nonce = fileKey[16..24];
        expected = fileKey[24..32];
        nonce.CopyTo(chunkIv, 0);
        nonce.CopyTo(chunkIv, 8);
    }

    // Where the MAC chunk holding offset ends.
    public static long ChunkEnd(long offset)
    {
        if (offset >= GrowingChunks)
            return GrowingChunks + ((offset - GrowingChunks) / LargestChunk + 1) * LargestChunk;
        long end = 0;
        for (var index = 1; ; index++)
        {
            end += index * FirstChunk;
            if (offset < end)
                return end;
        }
    }

    // Decrypts the next chunk in place: the whole chunk ChunkEnd gives, or the file's end.
    public void Decrypt(Span<byte> chunk, long offset)
    {
        if (offset != next || chunk.Length == 0 || chunk.Length > LargestChunk || offset + chunk.Length > ChunkEnd(offset))
            throw new ArgumentException("Mega's chunks must come whole and in order.", nameof(chunk));
        next = offset + chunk.Length;
        var length = (chunk.Length + 15) & ~15;
        var counter = (ulong)(offset / 16);
        for (var block = 0; block < length; block += 16)
        {
            nonce.CopyTo(counters, block);
            BinaryPrimitives.WriteUInt64BigEndian(counters.AsSpan(block + 8), counter++);
        }
        aes.EncryptEcb(counters.AsSpan(0, length), work.AsSpan(0, length), PaddingMode.None);
        for (var index = 0; index < chunk.Length; index++)
            chunk[index] ^= work[index];

        chunk.CopyTo(work);
        work.AsSpan(chunk.Length, length - chunk.Length).Clear();
        aes.EncryptCbc(work.AsSpan(0, length), chunkIv, counters.AsSpan(0, length), PaddingMode.None);
        var chunkMac = counters.AsSpan(length - 16, 16);
        for (var index = 0; index < 16; index++)
            work[index] = (byte)(fileMac[index] ^ chunkMac[index]);
        aes.EncryptEcb(work.AsSpan(0, 16), fileMac, PaddingMode.None);
    }

    // Whether the chunks so far make the MAC the key names (Mega condenses the 16 bytes to 8 by XOR).
    public bool MacMatches() => CryptographicOperations.FixedTimeEquals(Condensed(), expected);

    public void Dispose() => aes.Dispose();

    private byte[] Condensed()
    {
        var mac = new byte[8];
        for (var index = 0; index < 4; index++)
        {
            mac[index] = (byte)(fileMac[index] ^ fileMac[index + 4]);
            mac[index + 4] = (byte)(fileMac[index + 8] ^ fileMac[index + 12]);
        }
        return mac;
    }

#if DEBUG
    // For MegaCrypto.SelfCheck: runs a whole buffer through in Mega's chunks and gives the condensed MAC.
    internal static byte[] Process(byte[] data, byte[] fileKey)
    {
        using var decryptor = new MegaDecryptor(fileKey);
        for (long offset = 0; offset < data.Length;)
        {
            var end = Math.Min(ChunkEnd(offset), data.Length);
            decryptor.Decrypt(data.AsSpan((int)offset, (int)(end - offset)), offset);
            offset = end;
        }
        return decryptor.Condensed();
    }

    internal static bool Matches(byte[] cipher, byte[] fileKey, out byte[] plain)
    {
        plain = (byte[])cipher.Clone();
        using var decryptor = new MegaDecryptor(fileKey);
        for (long offset = 0; offset < plain.Length;)
        {
            var end = Math.Min(ChunkEnd(offset), plain.Length);
            decryptor.Decrypt(plain.AsSpan((int)offset, (int)(end - offset)), offset);
            offset = end;
        }
        return decryptor.MacMatches();
    }
#endif
}

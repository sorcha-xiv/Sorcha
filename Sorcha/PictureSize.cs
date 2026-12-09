using System.Buffers.Binary;
using System.Collections.Concurrent;
using Dalamud.Plugin.Services;

namespace Sorcha;

// The pixel size of a picture file, read from its header before anything decodes it. Every picture a card draws is
// untrusted (a site's, one packed into a mod, one in a creator's mod folder), and the byte caps (ModPackage.MaxImageBytes,
// the installed-mod thumbnail cap) do not bound what it decodes to: a small crafted PNG can declare 65535x65535 pixels,
// gigabytes once decoded on the game's render path. A picture whose header Sorcha cannot read is refused too, since the
// decoder (Dalamud's WIC loader) picks the format from the content, not the file name.
// Formats: PNG, JPEG and WebP (some mods ship WebP pictures named .png or .jpg).
// Limits: 4096x4096 pixels (64 MB decoded; the largest mod picture measured) and 8192 on either side.
internal static class PictureSize
{
    public const int MaxSide = 8192;
    public const long MaxPixels = 4096L * 4096;
    // A JPEG's size sits after its metadata segments; this many segments without one is not a picture.
    private const int MaxJpegSegments = 512;

    public static bool IsWithinLimits(int width, int height)
        => width > 0 && height > 0 && width <= MaxSide && height <= MaxSide && (long)width * height <= MaxPixels;

    // The picture's size, or null when the file is unreadable or not a PNG, JPEG or WebP.
    public static (int Width, int Height)? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096);
            return Read(stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static (int Width, int Height)? Read(Stream stream)
    {
        Span<byte> header = stackalloc byte[30];
        var length = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        header = header[..length];
        if (length >= 24 && header[..8].SequenceEqual(PngSignature) && header[12..16].SequenceEqual("IHDR"u8))
            return Size(BinaryPrimitives.ReadInt32BigEndian(header[16..]), BinaryPrimitives.ReadInt32BigEndian(header[20..]));
        if (length >= 30 && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8))
            return WebP(header);
        if (length >= 4 && header[0] == 0xFF && header[1] == 0xD8)
        {
            stream.Position = 2;
            return Jpeg(stream);
        }
        return null;
    }

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static (int, int)? Size(long width, long height)
        => width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue ? ((int)width, (int)height) : null;

    // The first chunk tells the kind: lossy (VP8, 14-bit sizes after the key frame's start code), lossless (VP8L, 14-bit
    // sizes minus one, packed) or extended (VP8X, 24-bit sizes minus one).
    private static (int, int)? WebP(ReadOnlySpan<byte> header)
    {
        var chunk = header[12..16];
        if (chunk.SequenceEqual("VP8 "u8) && header[23] == 0x9D && header[24] == 0x01 && header[25] == 0x2A)
            return Size(BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) & 0x3FFF);
        if (chunk.SequenceEqual("VP8L"u8) && header[20] == 0x2F)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(header[21..]);
            return Size((bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1);
        }
        if (chunk.SequenceEqual("VP8X"u8))
            return Size((header[24] | header[25] << 8 | header[26] << 16) + 1L, (header[27] | header[28] << 8 | header[29] << 16) + 1L);
        return null;
    }

    // Walks the segments after the start marker to the frame header (SOF0 to SOF15, which are not DHT, JPG or DAC).
    private static (int, int)? Jpeg(Stream stream)
    {
        Span<byte> bytes = stackalloc byte[7];
        for (var segment = 0; segment < MaxJpegSegments; segment++)
        {
            int marker;
            do
            {
                marker = stream.ReadByte();
                if (marker < 0)
                    return null;
            }
            while (marker != 0xFF);
            do
            {
                marker = stream.ReadByte();
            }
            while (marker == 0xFF);
            if (marker is < 0 or 0xD9 or 0xDA)
                return null;
            if (marker is 0x01 or >= 0xD0 and <= 0xD7)
                continue;
            if (stream.ReadAtLeast(bytes[..2], 2, throwOnEndOfStream: false) < 2)
                return null;
            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(bytes);
            if (segmentLength < 2)
                return null;
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (stream.ReadAtLeast(bytes[..5], 5, throwOnEndOfStream: false) < 5)
                    return null;
                return Size(BinaryPrimitives.ReadUInt16BigEndian(bytes[3..]), BinaryPrimitives.ReadUInt16BigEndian(bytes[1..]));
            }
            stream.Seek(segmentLength - 2, SeekOrigin.Current);
        }
        return null;
    }

#if DEBUG
    public static void SelfCheck()
    {
        static (int, int)? Of(byte[] bytes) => Read(new MemoryStream(bytes));
        static byte[] Png(uint width, uint height)
        {
            var bytes = new byte[33];
            PngSignature.CopyTo(bytes);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8), 13);
            "IHDR"u8.CopyTo(bytes.AsSpan(12));
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), width);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), height);
            return bytes;
        }
        // Start, an APP1 segment of 6 bytes, a DHT segment, then a baseline frame header of 1920x1080.
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE1, 0x00, 0x08, 1, 2, 3, 4, 5, 6, 0xFF, 0xC4, 0x00, 0x03, 0x00,
            0xFF, 0xC0, 0x00, 0x11, 0x08, 0x04, 0x38, 0x07, 0x80, 0x03];
        static byte[] WebPOf(string chunk, params byte[] data)
        {
            var bytes = new byte[30];
            "RIFF"u8.CopyTo(bytes);
            "WEBP"u8.CopyTo(bytes.AsSpan(8));
            System.Text.Encoding.ASCII.GetBytes(chunk).CopyTo(bytes.AsSpan(12));
            data.CopyTo(bytes.AsSpan(20));
            return bytes;
        }
        var lossy = WebPOf("VP8 ", 0, 0, 0, 0x9D, 0x01, 0x2A, 0x63, 0x01, 0xC8, 0x00);
        // 355x200 lossless: width-1 = 354 in bits 0-13, height-1 = 199 in bits 14-27.
        var packed = BitConverter.GetBytes(354u | 199u << 14);
        var lossless = WebPOf("VP8L", 0x2F, packed[0], packed[1], packed[2], packed[3]);
        var extended = WebPOf("VP8X", 0, 0, 0, 0, 0xFF, 0x0F, 0x00, 0x7F, 0x07, 0x00);
        if (Of(Png(4096, 4096)) != (4096, 4096) || Of(jpeg) != (1920, 1080) || Of(lossy) != (355, 200)
            || Of(lossless) != (355, 200) || Of(extended) != (4096, 1920))
            throw new InvalidOperationException("Picture sizes must be read from PNG, JPEG and WebP headers.");
        if (Of(Png(0x80000000, 1)) is not null || Of("GIF89a not a picture Sorcha draws"u8.ToArray()) is not null
            || Of([0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x02]) is not null || Of([0xFF, 0xD8, 0xFF, 0xE1, 0x00, 0x40, 1]) is not null || Of([]) is not null)
            throw new InvalidOperationException("Unreadable or unknown picture headers must give no size.");
        if (!IsWithinLimits(4096, 4096) || !IsWithinLimits(8192, 1024) || IsWithinLimits(4097, 4096) || IsWithinLimits(8193, 10)
            || IsWithinLimits(65535, 65535) || IsWithinLimits(0, 10))
            throw new InvalidOperationException("Picture limits must allow 4096x4096 and refuse larger pictures.");
    }
#endif
}

internal enum PictureCheck
{
    Pending,
    Allowed,
    Refused,
}

// Which picture files the studio may hand to the texture loader. A file is checked once on a background thread (the
// draw loop never reads files); while the check runs the card shows its loading spinner. A refused or missing file is
// checked again after RecheckAfter, because a picture may arrive later at the same path (a refetched site picture); it
// stays Refused during that recheck, so a card without a usable picture keeps its icon instead of flashing the spinner.
internal sealed class DrawablePictures(IPluginLog log)
{
    private static readonly TimeSpan RecheckAfter = TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<string, Check> checks = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Check(Task<bool> Result, DateTime Started, bool Recheck);

    public PictureCheck State(string path)
    {
        // TryGetValue first: GetOrAdd(path, Start) makes a new delegate on every call, and cards ask every frame.
        if (!checks.TryGetValue(path, out var check))
            check = checks.GetOrAdd(path, Start);
        if (!check.Result.IsCompleted)
            return check.Recheck ? PictureCheck.Refused : PictureCheck.Pending;
        if (check.Result.Result)
            return PictureCheck.Allowed;
        if (DateTime.UtcNow - check.Started > RecheckAfter)
            checks.TryUpdate(path, Start(path, recheck: true), check);
        return PictureCheck.Refused;
    }

    // Checks the file again at its next State: for a picture Sorcha just wrote where none was, which would otherwise wait
    // for RecheckAfter.
    public void Forget(string path) => checks.TryRemove(path, out _);

    private Check Start(string path) => Start(path, recheck: false);

    private Check Start(string path, bool recheck)
        => new(Task.Run(() =>
        {
            if (!File.Exists(path))
                return false;
            if (PictureSize.Read(path) is not { } size)
            {
                log.Warning("Sorcha did not draw a picture whose format it could not read.");
                return false;
            }
            if (PictureSize.IsWithinLimits(size.Width, size.Height))
                return true;
            log.Warning("Sorcha did not draw a {Width}x{Height} picture (the limit is 4096x4096).", size.Width, size.Height);
            return false;
        }), DateTime.UtcNow, recheck);
}

using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace Sorcha;

// The body skin's base colour texture on the character: the game path its material asks for (what a mod redirects) and
// the file shown now (a mod's file on disk, or the same game path when nothing replaces it). Neither is ever logged.
internal sealed record SkinTexture(string GamePath, string ActualPath);

// What a tattoo tryout needs besides its file: the builder, the skin textures read on the framework thread at the
// click (PenumbraPreview.BodySkinTextures), and what to call when the file turns out to be a texture and the build
// starts (it takes seconds; the card then says so).
internal sealed record TattooRequest(TattooBuilder Builder, IReadOnlyList<SkinTexture> Skin, Action Building);

// Turns a tattoo shared as a loose texture (ModPackage's PackageKind.Textures: a .png, .dds or .tex, the files players
// otherwise import by hand in Penumbra's texture tab or TexTools) into a Penumbra modpack for this character:
// - Penumbra decodes the texture and the character's current body skin texture (PenumbraTextureCodec: its
//   ConvertTextureFile IPC, the decoder a manual import uses); Sorcha reads only the uncompressed .tex written back.
// - A texture with transparent areas is an overlay: it is laid over the skin, whose own alpha is kept. A texture
//   without any is a whole skin texture and replaces it.
// - Penumbra writes the result as a BC7 .tex with mipmaps (PenumbraTextureCodec.WriteAsync), and the pack redirects the skin
//   texture's game path to it. Penumbra then installs the pack like any other (SorchaWindow.Tryouts.cs).
// - The pack also keeps the skin it was laid over (base\<n>.tex, or base\<n>.txt naming the game's own file). When
//   the skin on the character is a built pack's texture, the next tattoo is laid over that kept skin (SkinUnder), so
//   built tattoos replace each other like any two tattoo mods instead of piling up in one texture.
// The mod is made for the skin the character had at the click: another body mod or race needs a new one.
// The texture is untrusted: its declared size is read from its header and bounded before Penumbra decodes it, only a
// texture-sized picture is accepted (powers of two, which leaves out a creator's preview pictures), every wait on
// Penumbra has a time limit, and the game paths written into the pack come from Penumbra's resource tree and are
// checked again here.
internal sealed class TattooBuilder(PenumbraTextureCodec codec, IPluginLog log)
{
    public const string NoSkin = "Sorcha could not find your character's body skin texture, so it cannot place this tattoo.";
    public const int MaxSide = 4096;
    private const int MinSide = 256;
    private const int HeaderBytes = 80;
    // .tex header values (Penumbra 1.7.2.1 TexFileParser): a 2D texture, and 32-bit pixels stored blue, green, red, alpha.
    private const uint Texture2D = 0x00800000;
    private const uint Bgra = 0x1450;
    private const uint Bgrx = 0x1451;

    // Pixels as Penumbra's uncompressed .tex stores them, starting at Offset in Data.
    internal sealed record Image(byte[] Data, int Offset, int Width, int Height, bool HasAlpha);

    // Builds the pack at packPath. Throws InvalidDataException with a message for the player.
    public async Task BuildAsync(string texture, string packPath, string modName, string pageUrl, IReadOnlyList<SkinTexture> skin, Action<double> progress, CancellationToken cancellation)
    {
        if (skin.Count == 0)
            throw new InvalidDataException(NoSkin);
        if (ReadSize(texture) is not { } size)
            throw new InvalidDataException("This file is not a texture Sorcha can read.");
        if (!IsTextureSize(size.Width, size.Height))
            throw new InvalidDataException($"This picture is not a body texture: it is {size.Width} x {size.Height} pixels.");

        var work = Path.Combine(Path.GetDirectoryName(packPath)!, "work-" + Guid.NewGuid().ToString("N")[..8]);
        var started = Stopwatch.GetTimestamp();
        try
        {
            Directory.CreateDirectory(work);
            var tattoo = await codec.DecodeAsync(texture, Path.Combine(work, "tattoo.tex"), "read this texture", cancellation).ConfigureAwait(false);
            var overlay = IsOverlay(tattoo);
            progress(0.2);
            // Several game paths often show one file (a body mod sends every skin material to its one texture): each
            // file is built once.
            var textures = new List<(string Path, string Skin, List<string> GamePaths)>();
            var built = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int width = 0, height = 0;
            var inked = 0L;
            // One conversion after another: Penumbra runs them one at a time anyway (writing the textures side by side
            // takes as long).
            TimeSpan reading = Stopwatch.GetElapsedTime(started), laying = default, writing = default;
            for (var index = 0; index < skin.Count; index++)
            {
                var source = SkinUnder(skin[index].ActualPath);
                if (built.TryGetValue(source, out var same))
                {
                    textures[same].GamePaths.Add(skin[index].GamePath);
                    continue;
                }
                var step = Stopwatch.GetTimestamp();
                var current = await codec.DecodeAsync(source, Path.Combine(work, $"skin{index}.tex"), "read your character's skin texture", cancellation).ConfigureAwait(false);
                reading += Stopwatch.GetElapsedTime(step);
                step = Stopwatch.GetTimestamp();
                var composed = Compose(current, tattoo, overlay);
                if (composed.Inked == 0)
                    throw new InvalidDataException("This texture is empty: it has nothing to put on the skin.");
                (width, height, inked) = (composed.Width, composed.Height, composed.Inked);
                laying += Stopwatch.GetElapsedTime(step);
                step = Stopwatch.GetTimestamp();
                var output = Path.Combine(work, $"{textures.Count}.tex");
                await codec.WriteAsync(composed.Rgba, composed.Width, output, "write the tattoo's texture", cancellation).ConfigureAwait(false);
                writing += Stopwatch.GetElapsedTime(step);
                built[source] = textures.Count;
                textures.Add((output, source, [skin[index].GamePath]));
                progress(0.2 + 0.7 * (index + 1) / skin.Count);
            }
            WritePack(packPath, modName, $"Built by Sorcha from a loose texture of this mod, for the skin texture your character had at the time. {pageUrl}", pageUrl,
                [.. textures.Select(entry => (entry.Path, entry.Skin, (IReadOnlyList<string>)entry.GamePaths))]);
            log.Information("Sorcha built a tattoo pack: {Kind} of {TattooWidth} x {TattooHeight} on {Count} skin texture(s) from {Files} file(s), {Width} x {Height} with {Inked:F1} % of it changed, in {Milliseconds:F0} ms (Penumbra reading {Reading:F0} ms, laying {Laying:F0} ms, Penumbra writing {Writing:F0} ms).",
                overlay ? "an overlay" : "a whole texture", tattoo.Width, tattoo.Height, skin.Count, textures.Count, width, height, 100.0 * inked / Math.Max(1L, (long)width * height), Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                reading.TotalMilliseconds, laying.TotalMilliseconds, writing.TotalMilliseconds);
            progress(1);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not save a tattoo pack ({ErrorType}).", exception.GetType().Name);
            throw new InvalidDataException("Sorcha could not save the tattoo. Check that your disk has free space.");
        }
        finally
        {
            try
            {
                if (Directory.Exists(work))
                    Directory.Delete(work, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                log.Warning("Sorcha could not delete its tattoo work files ({ErrorType}).", exception.GetType().Name);
            }
        }
    }

    // The mod's name in Penumbra: the card's title, with the chosen file when the mod offers several. It always says
    // "tattoo", which is what files an installed mod under Tattoos (ModCatalog.ClassifyMod).
    internal static string ModName(string title, string? label)
    {
        const string suffix = " (tattoo)";
        var name = label is null ? Clean(title) : $"{Clean(title)} - {Clean(label)}";
        var tagged = name.Contains("tattoo", StringComparison.OrdinalIgnoreCase);
        var room = ModPackage.MaxModNameLength - (tagged ? 0 : suffix.Length);
        if (name.Length > room)
            name = name[..room].TrimEnd();
        return tagged ? name : name + suffix;

        // One space wherever the text has control characters or runs of spaces.
        static string Clean(string text)
            => string.Join(' ', new string([.. text.Select(character => char.IsControl(character) ? ' ' : character)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    // Where to read a skin texture from: the file on the character, unless that file is a built pack's texture, which
    // has the skin it was laid over kept beside it (WritePack). A kept game path is checked like any other; a kept file
    // is one more untrusted texture for Penumbra to decode.
    internal static string SkinUnder(string actualPath)
    {
        try
        {
            if (!Path.IsPathFullyQualified(actualPath) || Path.GetDirectoryName(actualPath) is not { } folder
                || !Path.GetFileName(folder).Equals("textures", StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(folder) is not { } mod)
                return actualPath;
            var kept = Path.Combine(mod, "base", Path.GetFileName(actualPath));
            if (File.Exists(kept))
                return kept;
            var named = new FileInfo(Path.ChangeExtension(kept, ".txt"));
            if (named.Exists && named.Length <= 300 && File.ReadAllText(named.FullName).Trim() is var gamePath && IsTexturePath(gamePath))
                return gamePath;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        return actualPath;
    }

    // Whether the body skin on the actor (its textures' files, PenumbraPreview.BodySkinTextures) is no longer the skin the
    // pack in packFolder was laid over: some texture comes neither from this pack nor from another built pack, whose kept
    // skin goes back to a build too. That happens after a race or body change that draws skin files the pack does not
    // redirect, or a body or tattoo mod previewed above it. A body mod below the pack stays covered by it and is missed.
    internal static bool SkinChanged(string packFolder, IEnumerable<string> actualPaths)
    {
        var prefix = Path.TrimEndingDirectorySeparator(packFolder) + Path.DirectorySeparatorChar;
        return actualPaths.Any(path => !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && SkinUnder(path) == path);
    }

    // Body textures are powers of two on both sides; a creator's preview picture almost never is.
    internal static bool IsTextureSize(int width, int height)
        => width is >= MinSide and <= MaxSide && height is >= MinSide and <= MaxSide
            && int.IsPow2(width) && int.IsPow2(height);

    // A game path a pack may redirect: a character texture, in the lower-case form Penumbra reports.
    internal static bool IsTexturePath(string path)
        => path.Length is > 10 and <= 260 && path.StartsWith("chara/", StringComparison.Ordinal) && path.EndsWith(".tex", StringComparison.Ordinal)
            && !path.Contains("..", StringComparison.Ordinal) && !path.Contains("//", StringComparison.Ordinal)
            && path.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '/' or '.' or '-');

    // The size a texture file declares, or null when it is unreadable or not the format its extension says (Penumbra
    // picks its decoder by extension).
    internal static (int Width, int Height)? ReadSize(string path)
    {
        var header = new byte[128];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            return ReadSize(header.AsSpan(0, length), Path.GetExtension(path).ToLowerInvariant());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static (int Width, int Height)? ReadSize(ReadOnlySpan<byte> header, string extension)
    {
        switch (extension)
        {
            case ".png" when header.Length >= 24 && header[..8].SequenceEqual(PngSignature) && header[12..16].SequenceEqual("IHDR"u8):
                return Size(BinaryPrimitives.ReadUInt32BigEndian(header[16..]), BinaryPrimitives.ReadUInt32BigEndian(header[20..]));
            // After the magic: the header's size (124), flags, height, width; caps2 at 112 marks cube maps and volumes.
            case ".dds" when header.Length >= 128 && header[..4].SequenceEqual("DDS "u8) && BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == 124
                && (BinaryPrimitives.ReadUInt32LittleEndian(header[112..]) & 0x00200200) == 0:
                return Size(BinaryPrimitives.ReadUInt32LittleEndian(header[16..]), BinaryPrimitives.ReadUInt32LittleEndian(header[12..]));
            case ".tex" when header.Length >= HeaderBytes && (BinaryPrimitives.ReadUInt32LittleEndian(header) & Texture2D) != 0
                && BinaryPrimitives.ReadUInt16LittleEndian(header[12..]) <= 1:
                return Size(BinaryPrimitives.ReadUInt16LittleEndian(header[8..]), BinaryPrimitives.ReadUInt16LittleEndian(header[10..]));
            default:
                return null;
        }
    }

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static (int, int)? Size(uint width, uint height)
        => width is > 0 and <= ushort.MaxValue && height is > 0 and <= ushort.MaxValue ? ((int)width, (int)height) : null;

    // An uncompressed 32-bit .tex as Penumbra writes it, or null for anything else or anything over MaxSide.
    internal static Image? ReadRgbaTex(string path)
    {
        var info = new FileInfo(path);
        // Penumbra was asked for no mipmaps; twice the largest picture leaves room if it wrote them anyway.
        if (!info.Exists || info.Length < HeaderBytes || info.Length > HeaderBytes + 2L * MaxSide * MaxSide * 4)
            return null;
        return ParseRgbaTex(File.ReadAllBytes(path));
    }

    internal static Image? ParseRgbaTex(byte[] data)
    {
        if (data.Length < HeaderBytes)
            return null;
        var header = data.AsSpan(0, HeaderBytes);
        var format = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]), height = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
        if ((BinaryPrimitives.ReadUInt32LittleEndian(header) & Texture2D) == 0 || format is not (Bgra or Bgrx)
            || width is < 1 or > MaxSide || height is < 1 or > MaxSide
            || BinaryPrimitives.ReadUInt32LittleEndian(header[28..]) != HeaderBytes || data.Length - HeaderBytes < (long)width * height * 4)
            return null;
        return new Image(data, HeaderBytes, width, height, format == Bgra);
    }

    // The bytes of an uncompressed .tex without mipmaps, from pixels stored blue, green, red, alpha. Sorcha's own packs
    // hold Penumbra's output; this one feeds the self-check and the texture live test.
    internal static byte[] RgbaTex(ReadOnlySpan<byte> bgra, int width, int height)
    {
        var data = new byte[HeaderBytes + bgra.Length];
        var header = data.AsSpan(0, HeaderBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(header, Texture2D);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], Bgra);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], (ushort)height);
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..], 1);
        header[14] = 1;
        // LodOffset 0, 1, 2 as Penumbra writes them, then the one surface right after the header.
        BinaryPrimitives.WriteUInt32LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(header[28..], HeaderBytes);
        bgra.CopyTo(data.AsSpan(HeaderBytes));
        return data;
    }

    // An overlay leaves most of the skin showing: at least 2% of its pixels are (nearly) transparent. A whole skin
    // texture has none, or uses its alpha for something else across the body.
    internal static bool IsOverlay(Image image)
    {
        if (!image.HasAlpha)
            return false;
        // Every seventh pixel of a real texture; every pixel of a tiny one.
        var step = image.Width * image.Height > 4096 ? 7 : 1;
        int seen = 0, clear = 0;
        for (var index = image.Offset + 3; index < image.Offset + image.Width * image.Height * 4; index += 4 * step)
        {
            seen++;
            if (image.Data[index] < 16)
                clear++;
        }
        return clear * 50 >= seen;
    }

    // The skin with the tattoo on it, as red, green, blue, alpha bytes for Penumbra. Each side is the larger of the
    // two pictures' (a 2048 x 2048 tattoo on the game's 1024 x 2048 skin gives 2048 x 2048: both stay as sharp as they
    // were, and the body's texture coordinates do not depend on the picture's shape). An overlay is blended over the
    // skin, which keeps its own alpha; a whole texture replaces every channel.
    // Inked counts the pixels the tattoo changes visibly (every pixel of a whole texture).
    internal static (byte[] Rgba, int Width, int Height, long Inked) Compose(Image skin, Image tattoo, bool overlay)
    {
        int width = Math.Max(skin.Width, tattoo.Width), height = Math.Max(skin.Height, tattoo.Height);
        var output = new byte[width * height * 4];
        var inked = overlay ? 0L : (long)width * height;
        Parallel.For(0, height, y =>
        {
            Span<float> over = stackalloc float[4];
            Span<float> under = stackalloc float[4];
            var v = (y + 0.5) / height;
            var index = y * width * 4;
            var marked = 0;
            for (var x = 0; x < width; x++, index += 4)
            {
                var u = (x + 0.5) / width;
                // The overlay's colours are weighted by their alpha while they are resized, so the colour of fully
                // transparent pixels (often white or black) does not bleed into the tattoo's edges.
                Sample(tattoo, u, v, premultiply: overlay, over);
                if (!overlay)
                {
                    output[index] = ToByte(over[0]);
                    output[index + 1] = ToByte(over[1]);
                    output[index + 2] = ToByte(over[2]);
                    output[index + 3] = ToByte(over[3] * 255f);
                    continue;
                }
                Sample(skin, u, v, premultiply: false, under);
                if (over[3] >= 0.1f)
                    marked++;
                var keep = 1f - over[3];
                output[index] = ToByte(over[0] + under[0] * keep);
                output[index + 1] = ToByte(over[1] + under[1] * keep);
                output[index + 2] = ToByte(over[2] + under[2] * keep);
                output[index + 3] = ToByte(under[3] * 255f);
            }
            if (marked > 0)
                Interlocked.Add(ref inked, marked);
        });
        return (output, width, height, inked);
    }

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value), 0f, 255f);

    // The picture's colour at (u, v) in 0..1, between its four nearest pixels: red, green and blue in 0..255 (times
    // alpha when premultiply is set) and alpha in 0..1.
    private static void Sample(Image image, double u, double v, bool premultiply, Span<float> rgba)
    {
        var fx = Math.Clamp(u * image.Width - 0.5, 0, image.Width - 1);
        var fy = Math.Clamp(v * image.Height - 0.5, 0, image.Height - 1);
        int x0 = (int)fx, y0 = (int)fy;
        int x1 = Math.Min(x0 + 1, image.Width - 1), y1 = Math.Min(y0 + 1, image.Height - 1);
        float wx = (float)(fx - x0), wy = (float)(fy - y0);
        rgba.Clear();
        Add(image, x0, y0, (1f - wx) * (1f - wy), premultiply, rgba);
        Add(image, x1, y0, wx * (1f - wy), premultiply, rgba);
        Add(image, x0, y1, (1f - wx) * wy, premultiply, rgba);
        Add(image, x1, y1, wx * wy, premultiply, rgba);
    }

    private static void Add(Image image, int x, int y, float weight, bool premultiply, Span<float> rgba)
    {
        if (weight <= 0f)
            return;
        var index = image.Offset + (y * image.Width + x) * 4;
        var alpha = image.HasAlpha ? image.Data[index + 3] / 255f : 1f;
        var colour = premultiply ? weight * alpha : weight;
        rgba[0] += image.Data[index + 2] * colour;
        rgba[1] += image.Data[index + 1] * colour;
        rgba[2] += image.Data[index] * colour;
        rgba[3] += alpha * weight;
    }

    // A Penumbra modpack whose only content is the textures: each game path redirected to its file. The layout is the
    // one Penumbra itself exported before 1.7.1 (meta.json and default_mod.json), which every importer since reads.
    // Skin is where each texture's skin was read from, kept in the pack for SkinUnder: a file is copied as it is, the
    // game's own file is named.
    internal static void WritePack(string packPath, string modName, string description, string website, IReadOnlyList<(string Path, string Skin, IReadOnlyList<string> GamePaths)> files)
    {
        var redirects = files.SelectMany((file, index) => file.GamePaths.Select(gamePath => (GamePath: gamePath, Target: $"textures\\{index}.tex"))).ToArray();
        if (redirects.Length == 0 || redirects.Any(redirect => !IsTexturePath(redirect.GamePath)) || redirects.DistinctBy(redirect => redirect.GamePath).Count() != redirects.Length)
            throw new InvalidDataException(NoSkin);
        Directory.CreateDirectory(Path.GetDirectoryName(packPath)!);
        var partial = packPath + ".part";
        try
        {
            File.Delete(partial);
            using (var archive = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                WriteJson(archive, "meta.json", new
                {
                    FileVersion = 3,
                    Name = modName,
                    Author = "Sorcha",
                    Description = description,
                    Version = "1.0",
                    Website = website,
                    ModTags = new[] { "tattoo" },
                });
                WriteJson(archive, "default_mod.json", new
                {
                    Name = string.Empty,
                    Description = string.Empty,
                    Files = redirects.ToDictionary(redirect => redirect.GamePath, redirect => redirect.Target),
                    FileSwaps = new Dictionary<string, string>(),
                    Manipulations = Array.Empty<object>(),
                });
                for (var index = 0; index < files.Count; index++)
                {
                    archive.CreateEntryFromFile(files[index].Path, $"textures/{index}.tex", CompressionLevel.Fastest);
                    var skin = files[index].Skin;
                    if (!Path.IsPathFullyQualified(skin))
                    {
                        if (IsTexturePath(skin))
                        {
                            using var writer = new StreamWriter(archive.CreateEntry($"base/{index}.txt").Open(), new UTF8Encoding(false));
                            writer.Write(skin);
                        }
                    }
                    else if (new FileInfo(skin) is { Exists: true, Length: <= ModPackage.MaxTextureBytes })
                    {
                        archive.CreateEntryFromFile(skin, $"base/{index}.tex", CompressionLevel.Fastest);
                    }
                }
            }
            File.Move(partial, packPath, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }

    private static void WriteJson(ZipArchive archive, string entry, object value)
    {
        using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
        writer.Write(JsonSerializer.Serialize(value));
    }

#if DEBUG
    public static void SelfCheck()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 8, 0, 0, 0, 4, 0];
        var dds = new byte[128];
        "DDS "u8.CopyTo(dds);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(12), 1024);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(16), 2048);
        var cube = (byte[])dds.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(cube.AsSpan(112), 0x200);
        var tex = RgbaTex(new byte[16], 2, 2);
        if (ReadSize(png, ".png") != (2048, 1024) || ReadSize(dds, ".dds") != (2048, 1024) || ReadSize(tex, ".tex") != (2, 2)
            || ReadSize(png, ".dds") is not null || ReadSize(dds, ".png") is not null || ReadSize(cube, ".dds") is not null
            || ReadSize(png.AsSpan(0, 20), ".png") is not null || ReadSize(png, ".jpg") is not null)
            throw new InvalidOperationException("A texture's declared size must be read from its own format only.");
        if (!IsTextureSize(2048, 1024) || IsTextureSize(1920, 1080) || IsTextureSize(8192, 8192) || IsTextureSize(128, 128) || IsTextureSize(0, 1024))
            throw new InvalidOperationException("Only texture-sized pictures may be placed on the skin.");
        if (!IsTexturePath("chara/human/c1301/obj/body/b0001/texture/--c1301b0001_d.tex") || !IsTexturePath("chara/bibo/midlander_d.tex")
            || IsTexturePath("chara/../x.tex") || IsTexturePath("C:/mods/x.tex") || IsTexturePath("chara/human/x.mtrl") || IsTexturePath("chara/Human/x_d.tex")
            || IsTexturePath("ui/icon/000000/000001.tex"))
            throw new InvalidOperationException("Only a character texture's game path may be redirected.");
        if (ModName("Whorl of Death [tattoo for tbse]", null) != "Whorl of Death [tattoo for tbse]" || ModName(" Oni\nBlooms ", "TBSE top") != "Oni Blooms - TBSE top (tattoo)"
            || ModName(new string('a', 300), null).Length != ModPackage.MaxModNameLength || !ModName(new string('a', 300), null).EndsWith(" (tattoo)", StringComparison.Ordinal))
            throw new InvalidOperationException("A built tattoo's mod name must be clean, bounded and say tattoo.");

        // Skin: one colour with alpha 200. Tattoo: one opaque red pixel, the rest transparent white.
        var skinPixels = new byte[16];
        var tattooPixels = new byte[16];
        for (var index = 0; index < 16; index += 4)
        {
            (skinPixels[index], skinPixels[index + 1], skinPixels[index + 2], skinPixels[index + 3]) = (10, 20, 30, 200);
            (tattooPixels[index], tattooPixels[index + 1], tattooPixels[index + 2], tattooPixels[index + 3]) = (255, 255, 255, 0);
        }
        (tattooPixels[0], tattooPixels[1], tattooPixels[2], tattooPixels[3]) = (0, 0, 255, 255);
        var skin = ParseRgbaTex(RgbaTex(skinPixels, 2, 2));
        var tattoo = ParseRgbaTex(RgbaTex(tattooPixels, 2, 2));
        if (skin is null || tattoo is null || !IsOverlay(tattoo) || IsOverlay(skin) || ParseRgbaTex(new byte[80]) is not null
            || ParseRgbaTex(RgbaTex(skinPixels, 2, 2)[..90]) is not null)
            throw new InvalidOperationException("An uncompressed texture must be read back, and a short or foreign one refused.");
        var laid = Compose(skin, tattoo, overlay: true);
        var whole = Compose(skin, tattoo, overlay: false);
        if (laid.Width != 2 || !laid.Rgba.AsSpan(0, 4).SequenceEqual<byte>([255, 0, 0, 200]) || !laid.Rgba.AsSpan(4, 4).SequenceEqual<byte>([30, 20, 10, 200])
            || !whole.Rgba.AsSpan(0, 8).SequenceEqual<byte>([255, 0, 0, 255, 255, 255, 255, 0]))
            throw new InvalidOperationException("An overlay must cover the skin only where it is opaque, and a whole texture must replace it.");
        var wide = ParseRgbaTex(RgbaTex(new byte[8 * 2 * 4], 8, 2))!;
        var tall = ParseRgbaTex(RgbaTex(new byte[2 * 4 * 4], 2, 4))!;
        if (laid.Inked != 1 || whole.Inked != 4 || Compose(tall, wide, overlay: true) is not (_, 8, 4, 0) || Compose(wide, tall, overlay: false) is not (_, 8, 4, 32))
            throw new InvalidOperationException("The result must be as large as the larger picture on each side.");

        var folder = Path.Combine(Path.GetTempPath(), "sorcha-selfcheck-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var texture = Path.Combine(folder, "a.tex");
            File.WriteAllBytes(texture, tex);
            var pack = Path.Combine(folder, "pack.pmp");
            const string gamePath = "chara/human/c1301/obj/body/b0001/texture/--c1301b0001_d.tex";
            WritePack(pack, "Test (tattoo)", "d", "https://www.xivmodarchive.com/modid/1", [(texture, texture, [gamePath, "chara/tbse/skin_d.tex"]), (texture, gamePath, ["chara/bibo/midlander_d.tex"])]);
            using (var archive = ZipFile.OpenRead(pack))
            {
                using var reader = new StreamReader(archive.GetEntry("default_mod.json")!.Open());
                var files = JsonDocument.Parse(reader.ReadToEnd()).RootElement.GetProperty("Files");
                if (files.GetProperty(gamePath).GetString() != "textures\\0.tex" || files.GetProperty("chara/tbse/skin_d.tex").GetString() != "textures\\0.tex"
                    || files.GetProperty("chara/bibo/midlander_d.tex").GetString() != "textures\\1.tex" || archive.GetEntry("textures/0.tex")?.Length != tex.Length)
                    throw new InvalidOperationException("A tattoo pack must redirect the skin texture to its file.");
                // Installed, the pack is a folder: the next tattoo must find the kept skin from the texture's path.
                archive.ExtractToDirectory(Path.Combine(folder, "mod"));
            }
            var installed = Path.Combine(folder, "mod", "textures");
            File.WriteAllText(Path.Combine(folder, "mod", "base", "2.txt"), "C:/x.tex");
            if (SkinUnder(Path.Combine(installed, "0.tex")) != Path.Combine(folder, "mod", "base", "0.tex") || SkinUnder(Path.Combine(installed, "1.tex")) != gamePath
                || SkinUnder(Path.Combine(installed, "2.tex")) != Path.Combine(installed, "2.tex") || SkinUnder(texture) != texture || SkinUnder(gamePath) != gamePath)
                throw new InvalidOperationException("The next tattoo must be laid over the skin a built pack kept, and over nothing a pack merely names.");
            var packFolder = Path.Combine(folder, "mod");
            if (SkinChanged(packFolder, [Path.Combine(installed, "0.tex")]) || !SkinChanged(packFolder, [Path.Combine(installed, "0.tex"), gamePath])
                || !SkinChanged(packFolder, [texture]) || SkinChanged(Path.Combine(folder, "other"), [Path.Combine(installed, "0.tex")])
                || SkinChanged(packFolder, []))
                throw new InvalidOperationException("A pack's skin has changed only when the actor shows a skin texture from neither it nor another built pack.");
            if (ModPackage.Inspect(pack) is not { Kind: PackageKind.Penumbra, ModName: "Test (tattoo)" })
                throw new InvalidOperationException("A tattoo pack must be a Penumbra package.");
            var refused = false;
            try
            {
                WritePack(Path.Combine(folder, "bad.pmp"), "Bad", "d", string.Empty, [(texture, texture, ["C:/x.tex"])]);
            }
            catch (InvalidDataException)
            {
                refused = true;
            }
            if (!refused || File.Exists(Path.Combine(folder, "bad.pmp")))
                throw new InvalidOperationException("A pack must refuse a path that is not a character texture.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
#endif
}

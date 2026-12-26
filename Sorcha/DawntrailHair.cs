using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Sorcha;

// Hair, ear, tail and hair accessory mods made before Dawntrail (game patch 7.0) draw flat and grey today: their
// hair.shpk materials carry Endwalker's shader constants, and their normal and mask textures pack their channels the old
// way. TexTools updates such files when it imports a mod, which XIV Mod Archive's "DT+ Compatible via TexTools" mark relies
// on; Penumbra imports them as they are. So Sorcha does what TexTools does for these, as it does for gear (DawntrailGear):
// DawntrailPlan finds the files, DawntrailUpgrade writes them and SorchaWindow.TryoutUpdate.cs installs them. This is the
// pure part, after TexTools' xivModdingFramework (EndwalkerUpgrade.UpdateEndwalkerHairMaterial and
// TextureHelpers.CreateHairMaps):
// - A material needs it when its shader is hair.shpk and it holds both Endwalker constants OldConstant1 and OldConstant2
//   (DoesMtrlNeedDawntrailUpdate). Skin materials (skin.shpk) stay as they are, as TexTools leaves them.
// - Its shader constants and additional data become those of a base game Dawntrail hair material (SampleMaterial), with
//   its own alpha threshold kept; its textures, samplers, shader keys and flags stay.
// - Its mask (g_SamplerMask) becomes: red = old green (specular power), green = inverted old red lifted to 10..255
//   (roughness; the new shader breaks at 0), blue = 49 (subsurface thickness), alpha = old red (albedo). Its normal map
//   (g_SamplerNormal) gets the old mask's alpha (highlight colour) in blue. Sides are rounded up to powers of two.
// Not done: hair textures shipped without their material under Endwalker's file names (TexTools' "unclaimed" hair
// textures), eye masks and skin texture renames.
internal static class DawntrailHair
{
    public const string ShaderName = "hair.shpk";
    // The base game material TexTools takes Dawntrail's hair constants from (EndwalkerUpgrade._SampleHair).
    public const string SampleMaterial = "chara/human/c0801/obj/hair/h0115/material/v0001/mt_c0801h0115_hir_a.mtrl";
    private const uint OldConstant1 = 0x36080AD0;
    private const uint OldConstant2 = 0x992869AB;
    private const uint AlphaThreshold = 0x29AC0223;
    private const uint NormalSampler = 0x0C5EC1F1;
    private const uint MaskSampler = 0x8A4E82B6;
    // Penumbra's MtrlFile.Texture.DX11: the game loads the file name with "--" in front.
    internal const ushort Dx11Flag = 0x8000;
    private const int HeaderBytes = 16;

    internal readonly record struct Constant(uint Id, ushort Offset, ushort Size);

    // A material file as Penumbra's MtrlFile lays it out (Penumbra.GameData 1.7), kept as the byte runs an update copies:
    // Head is everything between the 16-byte header and the additional data (texture, UV and colour set entries, then the
    // string table with its padding). TexturePaths are lower case, with the "--" a DX11 texture adds.
    internal sealed record Material(uint Version, ushort DataSetSize, ushort StringTableSize, ushort ShaderNameOffset, byte TextureCount,
        byte UvSetCount, byte ColorSetCount, byte[] Head, byte[] Additional, byte[] DataSet, uint Flags, byte[] Keys, Constant[] Constants,
        byte[] Samplers, byte[] Values, string Shader, string?[] TexturePaths);

    public static Material? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderBytes)
            return null;
        var version = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var dataSetSize = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        var stringTableSize = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        var shaderNameOffset = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
        byte textures = data[12], uvSets = data[13], colorSets = data[14], additional = data[15];
        var stringsStart = HeaderBytes + 4 * (textures + uvSets + colorSets);
        var stringsEnd = stringsStart + stringTableSize;
        var dataSetStart = stringsEnd + additional;
        var shaderStart = dataSetStart + dataSetSize;
        if (shaderStart + 12 > data.Length)
            return null;
        var valuesSize = BinaryPrimitives.ReadUInt16LittleEndian(data[shaderStart..]);
        var keyCount = BinaryPrimitives.ReadUInt16LittleEndian(data[(shaderStart + 2)..]);
        var constantCount = BinaryPrimitives.ReadUInt16LittleEndian(data[(shaderStart + 4)..]);
        var samplerCount = BinaryPrimitives.ReadUInt16LittleEndian(data[(shaderStart + 6)..]);
        var keysStart = shaderStart + 12;
        var constantsStart = keysStart + 8 * keyCount;
        var samplersStart = constantsStart + 8 * constantCount;
        var valuesStart = samplersStart + 12 * samplerCount;
        if (valuesStart + valuesSize > data.Length)
            return null;

        var strings = data[stringsStart..stringsEnd];
        if (Text(strings, shaderNameOffset) is not { } shader)
            return null;
        var paths = new string?[textures];
        for (var index = 0; index < textures; index++)
        {
            var entry = data[(HeaderBytes + 4 * index)..];
            var path = Text(strings, BinaryPrimitives.ReadUInt16LittleEndian(entry))?.ToLowerInvariant();
            if (path is not null && (BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]) & Dx11Flag) != 0)
                path = path.Insert(path.LastIndexOf('/') + 1, "--");
            paths[index] = path;
        }
        var constants = new Constant[constantCount];
        for (var index = 0; index < constantCount; index++)
        {
            var entry = data[(constantsStart + 8 * index)..];
            constants[index] = new Constant(BinaryPrimitives.ReadUInt32LittleEndian(entry), BinaryPrimitives.ReadUInt16LittleEndian(entry[4..]),
                BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]));
        }
        return new Material(version, dataSetSize, stringTableSize, shaderNameOffset, textures, uvSets, colorSets,
            data[HeaderBytes..stringsEnd].ToArray(), data[stringsEnd..dataSetStart].ToArray(), data[dataSetStart..shaderStart].ToArray(),
            BinaryPrimitives.ReadUInt32LittleEndian(data[(shaderStart + 8)..]), data[keysStart..constantsStart].ToArray(), constants,
            data[samplersStart..valuesStart].ToArray(), data[valuesStart..(valuesStart + valuesSize)].ToArray(), shader, paths);

        // A zero-terminated ASCII string of the table, or null when it runs out of it.
        static string? Text(ReadOnlySpan<byte> table, int offset)
        {
            if (offset >= table.Length)
                return null;
            var length = table[offset..].IndexOf((byte)0);
            return length < 0 ? null : Encoding.ASCII.GetString(table.Slice(offset, length));
        }
    }

    // The file's bytes, or null when they no longer fit the header's 16-bit file size.
    public static byte[]? Write(Material material)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(material.Version);
            writer.Write((ushort)0);
            writer.Write(material.DataSetSize);
            writer.Write(material.StringTableSize);
            writer.Write(material.ShaderNameOffset);
            writer.Write(material.TextureCount);
            writer.Write(material.UvSetCount);
            writer.Write(material.ColorSetCount);
            writer.Write((byte)material.Additional.Length);
            writer.Write(material.Head);
            writer.Write(material.Additional);
            writer.Write(material.DataSet);
            writer.Write((ushort)material.Values.Length);
            writer.Write((ushort)(material.Keys.Length / 8));
            writer.Write((ushort)material.Constants.Length);
            writer.Write((ushort)(material.Samplers.Length / 12));
            writer.Write(material.Flags);
            writer.Write(material.Keys);
            foreach (var constant in material.Constants)
            {
                writer.Write(constant.Id);
                writer.Write(constant.Offset);
                writer.Write(constant.Size);
            }
            writer.Write(material.Samplers);
            writer.Write(material.Values);
        }
        if (stream.Length > ushort.MaxValue)
            return null;
        var bytes = stream.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), (ushort)bytes.Length);
        return bytes;
    }

    // A hair material that still carries Endwalker's constants.
    public static bool NeedsUpdate(Material material)
        => material.Shader == ShaderName && material.DataSetSize == 0
            && material.Constants.Any(constant => constant.Id == OldConstant1) && material.Constants.Any(constant => constant.Id == OldConstant2);

    // The game paths of the material's normal map and mask, or null for a sampler it lacks.
    public static (string? Normal, string? Mask) TexturesOf(Material material)
    {
        string? normal = null, mask = null;
        for (var offset = 0; offset + 12 <= material.Samplers.Length; offset += 12)
        {
            var id = BinaryPrimitives.ReadUInt32LittleEndian(material.Samplers.AsSpan(offset));
            var texture = material.Samplers[offset + 8];
            var path = texture < material.TexturePaths.Length ? material.TexturePaths[texture] : null;
            if (id == NormalSampler)
                normal = path;
            else if (id == MaskSampler)
                mask = path;
        }
        return (normal, mask);
    }

    // The index of the material's normal map among its textures, or null when it has none.
    public static int? NormalIndex(Material material)
    {
        for (var offset = 0; offset + 12 <= material.Samplers.Length; offset += 12)
            if (BinaryPrimitives.ReadUInt32LittleEndian(material.Samplers.AsSpan(offset)) == NormalSampler)
                return material.Samplers[offset + 8];
        return null;
    }

    // The Dawntrail version of an old hair material, with sample's constants (SampleMaterial's bytes), or null when
    // either file is not what it should be.
    public static byte[]? Update(byte[] old, byte[] sample)
    {
        if (Parse(old) is not { } material || !NeedsUpdate(material)
            || Parse(sample) is not { Shader: ShaderName, DataSetSize: 0 } dawntrail || NeedsUpdate(dawntrail))
            return null;
        var values = (byte[])dawntrail.Values.Clone();
        if (Find(material, AlphaThreshold) is { } kept && Find(dawntrail, AlphaThreshold) is { } target && kept.Size == target.Size
            && kept.Offset + kept.Size <= material.Values.Length && target.Offset + target.Size <= values.Length)
            material.Values.AsSpan(kept.Offset, kept.Size).CopyTo(values.AsSpan(target.Offset));
        return Write(material with { Additional = dawntrail.Additional, Constants = dawntrail.Constants, Values = values });

        static Constant? Find(Material material, uint id)
            => material.Constants.Any(constant => constant.Id == id) ? material.Constants.First(constant => constant.Id == id) : null;
    }

    // An old mask's Dawntrail pixels, as red, green, blue, alpha bytes for Penumbra.
    public static (byte[] Rgba, int Width, int Height) Mask(TattooBuilder.Image mask)
    {
        var (width, height) = (PowerOfTwo(mask.Width), PowerOfTwo(mask.Height));
        var rgba = Resample(mask, width, height);
        for (var index = 0; index < rgba.Length; index += 4)
        {
            var (red, green) = (rgba[index], rgba[index + 1]);
            rgba[index] = green;
            // TexTools' RemapByte(255 - red, 0, 255, 10, 255).
            rgba[index + 1] = (byte)Math.Clamp(Math.Round((255 - red) * 245 / 255.0 + 10), 0, 255);
            rgba[index + 2] = 49;
            rgba[index + 3] = red;
        }
        return (rgba, width, height);
    }

    // An old normal map's Dawntrail pixels: its own, with the old mask's alpha (stretched to its size) in blue.
    public static (byte[] Rgba, int Width, int Height) Normal(TattooBuilder.Image normal, TattooBuilder.Image mask)
    {
        var (width, height) = (PowerOfTwo(normal.Width), PowerOfTwo(normal.Height));
        var rgba = Resample(normal, width, height);
        var alpha = Resample(mask, width, height);
        for (var index = 2; index < rgba.Length; index += 4)
            rgba[index] = alpha[index + 1];
        return (rgba, width, height);
    }

    internal static int PowerOfTwo(int side) => (int)BitOperations.RoundUpToPowerOf2((uint)side);

    // The picture as red, green, blue, alpha bytes at width x height, between its four nearest pixels when the size
    // changes. A picture without alpha reads as opaque.
    internal static byte[] Resample(TattooBuilder.Image image, int width, int height)
    {
        var rgba = new byte[width * height * 4];
        var same = width == image.Width && height == image.Height;
        for (var y = 0; y < height; y++)
        {
            var fy = Math.Clamp((y + 0.5) * image.Height / height - 0.5, 0, image.Height - 1);
            int y0 = (int)fy, y1 = Math.Min(y0 + 1, image.Height - 1);
            var wy = fy - y0;
            for (var x = 0; x < width; x++)
            {
                var output = (y * width + x) * 4;
                if (same)
                {
                    var input = image.Offset + output;
                    (rgba[output], rgba[output + 1], rgba[output + 2]) = (image.Data[input + 2], image.Data[input + 1], image.Data[input]);
                    rgba[output + 3] = image.HasAlpha ? image.Data[input + 3] : (byte)255;
                    continue;
                }
                var fx = Math.Clamp((x + 0.5) * image.Width / width - 0.5, 0, image.Width - 1);
                int x0 = (int)fx, x1 = Math.Min(x0 + 1, image.Width - 1);
                var wx = fx - x0;
                // Blue, green, red, alpha in the picture; red, green, blue, alpha out.
                for (var channel = 0; channel < 4; channel++)
                {
                    var source = channel == 3 ? 3 : 2 - channel;
                    if (channel == 3 && !image.HasAlpha)
                    {
                        rgba[output + 3] = 255;
                        continue;
                    }
                    double At(int px, int py) => image.Data[image.Offset + (py * image.Width + px) * 4 + source];
                    var value = (At(x0, y0) * (1 - wx) + At(x1, y0) * wx) * (1 - wy) + (At(x0, y1) * (1 - wx) + At(x1, y1) * wx) * wy;
                    rgba[output + channel] = (byte)Math.Clamp(Math.Round(value), 0, 255);
                }
            }
        }
        return rgba;
    }

    // A material file with the given parts, for the self-checks and the live test's generated mod.
    internal static byte[] Build(string shader, (string Path, ushort Flags)[] textures, (uint Id, float[] Values)[] constants, (uint Id, byte Texture)[] samplers,
        byte[] additional, uint flags = 0x1D, byte[]? dataSet = null)
    {
        var table = new MemoryStream();
        var head = new MemoryStream();
        foreach (var (path, textureFlags) in textures)
        {
            head.Write(BitConverter.GetBytes((ushort)table.Length));
            head.Write(BitConverter.GetBytes(textureFlags));
            table.Write(Encoding.ASCII.GetBytes(path + "\0"));
        }
        var shaderOffset = (ushort)table.Length;
        table.Write(Encoding.ASCII.GetBytes(shader + "\0"));
        while (table.Length % 4 != 0)
            table.WriteByte(0);
        head.Write(table.ToArray());
        var values = new MemoryStream();
        var entries = constants.Select(constant =>
        {
            var entry = new Constant(constant.Id, (ushort)values.Length, (ushort)(constant.Values.Length * 4));
            foreach (var value in constant.Values)
                values.Write(BitConverter.GetBytes(value));
            return entry;
        }).ToArray();
        var samplerBytes = samplers.SelectMany(sampler => BitConverter.GetBytes(sampler.Id).Concat(BitConverter.GetBytes(0x000F8340u)).Concat(new byte[] { sampler.Texture, 0, 0, 0 })).ToArray();
        return Write(new Material(0x01030000, (ushort)(dataSet?.Length ?? 0), (ushort)table.Length, shaderOffset, (byte)textures.Length, 0, 0, head.ToArray(), additional, dataSet ?? [], flags, [],
            entries, samplerBytes, values.ToArray(), shader, []))!;
    }

    // The constants an Endwalker hair material holds (Floofy Varied Viera Tails' mt_c1801z0001_a.mtrl).
    internal static (uint Id, float[] Values)[] EndwalkerConstants =>
    [
        (AlphaThreshold, [0.75f]), (0x2C2A34DD, [1.4f, 1.4f, 1.4f]), (OldConstant1, [1f]), (OldConstant2, [4f]),
        (0x575ABFB2, [0.25f]), (0xB500BB24, [0f]), (0x15B70E35, [0.35f]), (0xB5545FBB, [0.5f]),
    ];

    internal static (uint Id, byte Texture)[] HairSamplers => [(NormalSampler, 0), (MaskSampler, 1)];

#if DEBUG
    public static void SelfCheck()
    {
        const string normalPath = "chara/human/c1801/obj/zear/z0003/texture/c1801z0003_etc_n.tex";
        const string maskPath = "chara/human/c1801/obj/zear/z0003/texture/c1801z0003_etc_s.tex";
        var old = Build(ShaderName, [(normalPath, 0), (maskPath, 0)], EndwalkerConstants, HairSamplers, [0, 0, 0, 0]);
        // A Dawntrail hair material: other constants, another alpha threshold, its own additional data.
        var sample = Build(ShaderName, [("chara/a_norm.tex", 0), ("chara/a_mask.tex", 0)], [(AlphaThreshold, [0.5f]), (0x24826489, [1f, 2f]), (0x3632401A, [3f])],
            HairSamplers, [0x04, 0, 0, 0]);
        var skin = Build("skin.shpk", [(normalPath, 0)], EndwalkerConstants, [(NormalSampler, 0)], []);
        if (Parse(old) is not { } material || !NeedsUpdate(material) || Parse(sample) is not { } dawntrail || NeedsUpdate(dawntrail)
            || Parse(skin) is not { } skinMaterial || NeedsUpdate(skinMaterial) || !Write(material)!.SequenceEqual(old)
            || TexturesOf(material) != (normalPath, maskPath) || Parse(old.AsSpan(0, old.Length - 1)) is not null || Parse(new byte[8]) is not null)
            throw new InvalidOperationException("Only a hair material with Endwalker's constants needs an update, and a material must read back as it was.");
        var dx11 = Parse(Build(ShaderName, [("Chara/X/c1801z0003_etc_n.tex", Dx11Flag)], EndwalkerConstants, [(NormalSampler, 0)], []))!;
        if (TexturesOf(dx11) != ("chara/x/--c1801z0003_etc_n.tex", null))
            throw new InvalidOperationException("A DX11 texture's game path must carry the \"--\" the game adds.");

        if (Update(old, sample) is not { } updated || Parse(updated) is not { } result || NeedsUpdate(result)
            || !result.Constants.SequenceEqual(dawntrail.Constants) || !result.Additional.SequenceEqual(dawntrail.Additional)
            || BitConverter.ToSingle(result.Values, result.Constants[0].Offset) != 0.75f || BitConverter.ToSingle(result.Values, result.Constants[2].Offset) != 3f
            || TexturesOf(result) != (normalPath, maskPath) || result.Flags != material.Flags || !result.Head.SequenceEqual(material.Head)
            || Update(updated, sample) is not null || Update(old, old) is not null || Update(skin, sample) is not null)
            throw new InvalidOperationException("An update must take the Dawntrail constants and keep the material's own alpha threshold, textures and flags.");

        // Mask pixels (blue, green, red, alpha): red 0 and 255, green 100, alpha 7 and 200.
        var mask = TattooBuilder.ParseRgbaTex(TattooBuilder.RgbaTex([9, 100, 0, 7, 9, 100, 255, 200], 2, 1))!;
        var normal = TattooBuilder.ParseRgbaTex(TattooBuilder.RgbaTex([0, 128, 128, 255, 0, 128, 128, 255, 0, 128, 128, 255], 3, 1))!;
        var (maskRgba, maskWidth, _) = Mask(mask);
        var (normalRgba, normalWidth, _) = Normal(normal, mask);
        if (maskWidth != 2 || !maskRgba.SequenceEqual<byte>([100, 255, 49, 0, 100, 10, 49, 255])
            || normalWidth != 4 || normalRgba[0] != 128 || normalRgba[1] != 128 || normalRgba[2] != 7 || normalRgba[14] != 200 || normalRgba[3] != 255)
            throw new InvalidOperationException("Hair maps must be repacked the way TexTools does, at power-of-two sizes.");
    }
#endif
}

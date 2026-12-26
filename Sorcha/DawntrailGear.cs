using System.Buffers.Binary;

namespace Sorcha;

// Clothing and accessory mods made before Dawntrail (game patch 7.0) whose materials nobody updated draw in black and
// white blocks. Endwalker's character.shpk read the row of a material's colour table from its normal map's alpha;
// Dawntrail reads it from a texture of its own, the index map, which such a mod does not ship. Penumbra 1.7.2.1 imports
// these files as they are, so Sorcha does what TexTools does on import (DawntrailPlan finds the files, DawntrailUpgrade
// writes them). This is the pure part, after TexTools' xivModdingFramework (EndwalkerUpgrade.UpdateEndwalkerColorset,
// TextureHelpers.CreateIndexTexture and UpgradeGearMask):
// - A material needs it when its shader is character.shpk and its colour table is Endwalker's, 16 rows of 16 halfs.
// - Its shader becomes characterlegacy.shpk, which lights a surface as Endwalker did. Its table grows to 32 rows of 32
//   halfs with the old rows first, its dye table to four bytes a row, and it names an index map beside its normal map.
// - The index map holds, for each pixel of the normal map's alpha, the pair of rows in red and the blend between them in
//   green.
// - Its mask (g_SamplerMask) swaps red and blue, unless a shader key says it holds specular colours. A material with a
//   specular texture beside its diffuse one reads that texture as its mask, in the shader's compatibility mode.
// Not done: old tables on other shaders (characterglass.shpk).
internal static class DawntrailGear
{
    public const string OldShader = "character.shpk";
    public const string Shader = "characterlegacy.shpk";
    internal const uint IndexSampler = 0x565F8FD8;
    private const uint NormalSampler = 0x0C5EC1F1;
    private const uint MaskSampler = 0x8A4E82B6;
    private const uint DiffuseSampler = 0x115306BE;
    private const uint SpecularSampler = 0x2B99E025;
    private const uint IndexSettings = 0x000F8340;
    // What the mask holds, with the two values that make it specular colours.
    private const uint MaskKey = 0xC8BD1DEF;
    private const uint MaskIsSpecular = 0xA02F4828;
    private const uint MaskIsSpecularCompatible = 0x198D11CD;
    private const uint ColourKey = 0xB616DC5A;
    private const uint ColourCompatible = 0x600EF9DF;
    // The table and, when the piece can be dyed, two or four bytes a row after it.
    private const int OldRows = 16, OldRowBytes = 32, OldTable = OldRows * OldRowBytes, OldDyes = OldRows * 2;
    private const int Rows = 32, RowBytes = 64, Table = Rows * RowBytes, Dyes = Rows * 4;

    public static bool NeedsUpdate(DawntrailHair.Material material)
        => material.Shader == OldShader && material.DataSetSize is OldTable or (OldTable + OldDyes)
            && TextureOf(material, NormalSampler) is not null && TextureOf(material, IndexSampler) is null;

    // The game path of the texture a sampler reads, or null when the material lacks it.
    public static string? TextureOf(DawntrailHair.Material material, uint sampler)
        => SamplerOffset(material, sampler) is { } offset && material.Samplers[offset + 8] is var texture && texture < material.TexturePaths.Length
            ? material.TexturePaths[texture]
            : null;

    // Whether the material's mask holds specular colours, which stay as they are.
    public static bool MaskHoldsSpecular(DawntrailHair.Material material)
    {
        for (var offset = 0; offset + 8 <= material.Keys.Length; offset += 8)
            if (BinaryPrimitives.ReadUInt32LittleEndian(material.Keys.AsSpan(offset)) == MaskKey
                && BinaryPrimitives.ReadUInt32LittleEndian(material.Keys.AsSpan(offset + 4)) is MaskIsSpecular or MaskIsSpecularCompatible)
                return true;
        return false;
    }

    // Where the index map of a normal map goes, as TexTools names it, so another tool's update of the same mod matches.
    public static string IndexPath(string normal)
        => normal.Contains("_n.tex", StringComparison.Ordinal) ? normal.Replace("_n.tex", "_id.tex", StringComparison.Ordinal)
            : normal.Replace(".tex", "_id.tex", StringComparison.Ordinal);

    // The Dawntrail version of an old gear material, reading its rows from the index map at indexPath, or null when it is
    // not one or cannot be written back.
    public static byte[]? Update(byte[] old, string indexPath)
    {
        if (DawntrailHair.Parse(old) is not { } material || !NeedsUpdate(material))
            return null;
        // A texture flagged for DirectX 11 is named by the file the game loads, without the flag.
        var paths = new Dictionary<int, string>();
        for (var texture = 0; texture < material.TextureCount; texture++)
            if ((BinaryPrimitives.ReadUInt16LittleEndian(material.Head.AsSpan(4 * texture + 2)) & DawntrailHair.Dx11Flag) != 0 && material.TexturePaths[texture] is { } path)
                paths[texture] = path;
        if (SkinFit.Rename(material, paths, Shader, indexPath) is not { } renamed)
            return null;

        var dyed = material.DataSetSize > OldTable;
        var samplers = (byte[])material.Samplers.Clone();
        var keys = material.Keys;
        if (SamplerOffset(material, SpecularSampler) is { } specular && SamplerOffset(material, DiffuseSampler) is not null)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(samplers.AsSpan(specular), MaskSampler);
            keys = WithKey(WithKey(keys, MaskKey, MaskIsSpecularCompatible), ColourKey, ColourCompatible);
        }
        // The index map tiles the way the normal map does.
        var tiling = BinaryPrimitives.ReadUInt32LittleEndian(samplers.AsSpan(SamplerOffset(material, NormalSampler)!.Value + 4)) & 0xF;
        var index = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(index, IndexSampler);
        BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(4), IndexSettings & ~0xFu | tiling);
        index[8] = material.TextureCount;
        return DawntrailHair.Write(renamed with
        {
            // The table's size and whether a dye table follows it, as Dawntrail's own materials say them.
            Additional = [(byte)(dyed ? 0x3C : 0x34), 0x05, 0, 0],
            DataSetSize = (ushort)(dyed ? Table + Dyes : Table),
            DataSet = dyed ? [.. NewTable(material.DataSet), .. NewDyes(material.DataSet.AsSpan(OldTable, OldDyes))] : NewTable(material.DataSet),
            Keys = keys,
            Samplers = [.. samplers, .. index],
        });
    }

    // An old normal map's index map, as red, green, blue, alpha bytes for Penumbra: 17 steps of alpha blend two rows, and
    // the 16 steps after them belong to the nearer row. Rows are never blended by resizing, so a pixel takes the nearest.
    public static (byte[] Rgba, int Width, int Height) Index(TattooBuilder.Image normal)
    {
        var (width, height) = (DawntrailHair.PowerOfTwo(normal.Width), DawntrailHair.PowerOfTwo(normal.Height));
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var line = (int)((long)y * normal.Height / height) * normal.Width;
            for (var x = 0; x < width; x++)
            {
                var alpha = normal.HasAlpha ? normal.Data[normal.Offset + (line + (int)((long)x * normal.Width / width)) * 4 + 3] : byte.MaxValue;
                int row = alpha / 17, blend = alpha % 34;
                if (blend > 17)
                    (row, blend) = blend < 26 ? (row, 17) : (row + 1, 0);
                var output = (y * width + x) * 4;
                // Four past the pair's own value, so compression cannot push it into the pair below.
                rgba[output] = (byte)(row / 2 * 17 + 4);
                rgba[output + 1] = (byte)(255 - Math.Round(blend / 17f * 255f));
                rgba[output + 3] = 255;
            }
        }
        return (rgba, width, height);
    }

    // An old mask's Dawntrail pixels, as red, green, blue, alpha bytes for Penumbra: specular strength in red, occlusion
    // in blue.
    public static (byte[] Rgba, int Width, int Height) Mask(TattooBuilder.Image mask)
    {
        var (width, height) = (DawntrailHair.PowerOfTwo(mask.Width), DawntrailHair.PowerOfTwo(mask.Height));
        var rgba = DawntrailHair.Resample(mask, width, height);
        for (var pixel = 0; pixel < rgba.Length; pixel += 4)
            (rgba[pixel], rgba[pixel + 2]) = (rgba[pixel + 2], rgba[pixel]);
        return (rgba, width, height);
    }

    // 32 rows of 32 halfs: every row starts as the plain white one TexTools adds, and the first 16 take the old rows.
    private static byte[] NewTable(ReadOnlySpan<byte> old)
    {
        var table = new byte[Table];
        for (var row = 0; row < Rows; row++)
        {
            var output = table.AsSpan(row * RowBytes, RowBytes);
            for (var half = 0; half < 8; half++)
                BinaryPrimitives.WriteHalfLittleEndian(output[(2 * half)..], Half.One);
            // Tile strength, then the tile's scale across and along.
            BinaryPrimitives.WriteHalfLittleEndian(output[(2 * 26)..], Half.One);
            BinaryPrimitives.WriteHalfLittleEndian(output[(2 * 28)..], (Half)16);
            BinaryPrimitives.WriteHalfLittleEndian(output[(2 * 31)..], (Half)16);
            if (row >= OldRows)
                continue;
            var input = old.Slice(row * OldRowBytes, OldRowBytes);
            // Diffuse, specular and emissive colours keep their place; gloss and specular strength trade theirs; the tile
            // and its scale move to the end of the row.
            Copy(input, 0, output, 0, 3);
            Copy(input, 7, output, 3, 1);
            Copy(input, 4, output, 4, 3);
            Copy(input, 3, output, 7, 1);
            Copy(input, 8, output, 8, 3);
            Copy(input, 11, output, 25, 1);
            Copy(input, 12, output, 28, 4);
        }
        return table;

        static void Copy(ReadOnlySpan<byte> input, int from, Span<byte> output, int to, int halfs)
            => input.Slice(2 * from, 2 * halfs).CopyTo(output[(2 * to)..]);
    }

    // Each old row's two bytes hold five flags and the dye template's number; four bytes hold the number in the upper two.
    private static byte[] NewDyes(ReadOnlySpan<byte> old)
    {
        var dyes = new byte[Dyes];
        for (var row = 0; row < OldRows; row++)
        {
            var dye = BinaryPrimitives.ReadUInt16LittleEndian(old[(2 * row)..]);
            BinaryPrimitives.WriteUInt32LittleEndian(dyes.AsSpan(4 * row), (uint)(dye >> 5) << 16 | (uint)(dye & 0x1F));
        }
        return dyes;
    }

    private static int? SamplerOffset(DawntrailHair.Material material, uint sampler)
    {
        for (var offset = 0; offset + 12 <= material.Samplers.Length; offset += 12)
            if (BinaryPrimitives.ReadUInt32LittleEndian(material.Samplers.AsSpan(offset)) == sampler)
                return offset;
        return null;
    }

    private static byte[] WithKey(byte[] keys, uint id, uint value)
    {
        var written = (byte[])keys.Clone();
        var offset = 0;
        while (offset + 8 <= written.Length && BinaryPrimitives.ReadUInt32LittleEndian(written.AsSpan(offset)) != id)
            offset += 8;
        if (offset + 8 > written.Length)
            Array.Resize(ref written, offset + 8);
        BinaryPrimitives.WriteUInt32LittleEndian(written.AsSpan(offset), id);
        BinaryPrimitives.WriteUInt32LittleEndian(written.AsSpan(offset + 4), value);
        return written;
    }

    // A dyeable old gear material with a normal map and a mask, for the self-checks and the live test's generated mod. Row
    // 15 is black and dyed by template 200, every other row white.
    internal static byte[] BuildOld(string normal, string mask, ushort normalFlags = 0)
    {
        var data = new byte[OldTable + OldDyes];
        for (var row = 0; row < OldRows; row++)
        {
            for (var half = 0; half < 16; half++)
                BinaryPrimitives.WriteHalfLittleEndian(data.AsSpan(row * OldRowBytes + 2 * half), row == 15 && half < 3 ? Half.Zero : half == 7 ? (Half)0.5f : Half.One);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(OldTable + 2 * 15), 200 << 5 | 0x0B);
        return DawntrailHair.Build(OldShader, [(normal, normalFlags), (mask, 0)], [(0x29AC0223, [0.5f])], [(NormalSampler, 0), (MaskSampler, 1)], [0x0C, 0, 0, 0], dataSet: data);
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string normal = "chara/equipment/e0139/texture/v01_c0201e0139_top_n.tex";
        const string mask = "chara/equipment/e0139/texture/v01_c0201e0139_top_m.tex";
        const string index = "chara/equipment/e0139/texture/v01_c0201e0139_top_id.tex";
        if (IndexPath(normal) != index || IndexPath("chara/a/normal.tex") != "chara/a/normal_id.tex")
            throw new InvalidOperationException("An index map must be named the way TexTools names it.");

        var old = BuildOld(normal, mask);
        if (DawntrailHair.Parse(old) is not { } material || !NeedsUpdate(material) || DawntrailHair.NeedsUpdate(material) || MaskHoldsSpecular(material)
            || Update(old, index) is not { } updated || DawntrailHair.Parse(updated) is not { } result || NeedsUpdate(result) || Update(updated, index) is not null)
            throw new InvalidOperationException("Only a gear material with Endwalker's colour table needs an update, and only once.");
        if (result.Shader != Shader || TextureOf(result, NormalSampler) != normal || TextureOf(result, MaskSampler) != mask || TextureOf(result, IndexSampler) != index
            || result.DataSetSize != 2176 || !result.Additional.SequenceEqual<byte>([0x3C, 0x05, 0, 0]) || result.Flags != material.Flags
            || !result.Constants.SequenceEqual(material.Constants) || !result.Values.SequenceEqual(material.Values))
            throw new InvalidOperationException("An updated gear material must name its index map and keep its textures, constants and flags.");
        float At(int row, int half) => (float)BinaryPrimitives.ReadHalfLittleEndian(result.DataSet.AsSpan(row * RowBytes + 2 * half));
        if (At(15, 0) != 0 || At(14, 0) != 1 || At(15, 3) != 0.5f || At(15, 7) != 1 || At(15, 25) != 1 || At(15, 26) != 1 || At(15, 28) != 1 || At(16, 28) != 16
            || BinaryPrimitives.ReadUInt32LittleEndian(result.DataSet.AsSpan(Table + 4 * 15)) != (200u << 16 | 0x0B))
            throw new InvalidOperationException("Old colour and dye rows must keep their colours at Dawntrail's places.");

        // A texture flagged for DirectX 11 keeps the name the game loads; a specular texture beside a diffuse one becomes
        // the mask, in the shader's compatibility mode.
        var flagged = DawntrailHair.Parse(Update(BuildOld(normal, mask, DawntrailHair.Dx11Flag), index)!)!;
        var coloured = DawntrailHair.Parse(DawntrailHair.Build(OldShader, [(normal, 0), ("chara/a_d.tex", 0), ("chara/a_s.tex", 0)], [],
            [(NormalSampler, 0), (DiffuseSampler, 1), (SpecularSampler, 2)], [4, 0, 0, 0], dataSet: new byte[OldTable]))!;
        var compatible = DawntrailHair.Parse(Update(DawntrailHair.Write(coloured)!, index)!)!;
        if (TextureOf(flagged, NormalSampler) != "chara/equipment/e0139/texture/--v01_c0201e0139_top_n.tex"
            || (BinaryPrimitives.ReadUInt16LittleEndian(flagged.Head.AsSpan(2)) & DawntrailHair.Dx11Flag) != 0
            || compatible.DataSetSize != 2048 || compatible.Additional[0] != 0x34 || TextureOf(compatible, MaskSampler) != "chara/a_s.tex"
            || !MaskHoldsSpecular(compatible) || compatible.Keys.Length != 16)
            throw new InvalidOperationException("Flagged names and specular textures must be carried over the way TexTools does.");

        // Alpha 0, 17 and 255 are rows 0, 1 and 15; 24 stays with row 1 and 30 goes on to row 2; 42 is halfway in pair 1.
        var (pixels, width, _) = Index(TattooBuilder.ParseRgbaTex(TattooBuilder.RgbaTex(
            [0, 0, 0, 0, 0, 0, 0, 17, 0, 0, 0, 255, 0, 0, 0, 24, 0, 0, 0, 30, 0, 0, 0, 42, 0, 0, 0, 34, 0, 0, 0, 51], 8, 1))!);
        if (width != 8 || !pixels.Chunk(4).Select(pixel => (pixel[0], pixel[1])).SequenceEqual<(byte, byte)>(
                [(4, 255), (4, 0), (123, 0), (4, 0), (21, 255), (21, 135), (21, 255), (21, 0)]))
            throw new InvalidOperationException("An index map must name the rows the old normal map's alpha did.");
        var (swapped, _, _) = Mask(TattooBuilder.ParseRgbaTex(TattooBuilder.RgbaTex([9, 100, 30, 7], 1, 1))!);
        if (!swapped.SequenceEqual<byte>([9, 100, 30, 7]))
            throw new InvalidOperationException("An old gear mask must trade its red and blue.");
    }
#endif
}

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Sorcha;

// Fit to my body for a tattoo or skin mod, its pure part (the flow is SorchaWindow.SkinFit.cs). A body skin mod draws the
// skin through one material whose game path names its UV layout (Layout), and a tattoo made for that body ships its own
// material and textures. On another body it shows wrong in one of two ways:
// - Same layout, other files: its material asks for a texture its own body mod ships and the character's does not (a
//   Bibo+ material's chara/bibo_raen_mask.tex, shipped by Rue+, on Tight&Firm, which keeps its mask elsewhere). The game
//   draws the skin without it. The fit's material names, for each such texture, the one the character's own skin
//   material uses in the same sampler.
// - Another layout: it replaces the material of a layout the character's body never loads (Bibo+'s _bibo on a Gen3
//   body's _b), so nothing of it shows. The fit puts its material at the character's material path, its own textures
//   carried into the character's layout by Sorcha Refit (ProteusRefit.ConvertSkinTexture) and every other texture
//   pointed at the character's own.
// The fit mod holds that material and the carried textures, so as a layer over the original it changes only where the
// skin's material and textures come from; the original's options still choose its textures.
internal static class SkinFit
{
    // A skin fit's mod version, told apart from a clothing fit's Proteus stamp (BodyFit.Stamp): a skin fit is made again
    // only when the player switches it on again.
    public const string Stamp = "Sorcha skin fit 1";
    public const string SkinShader = "skin.shpk";
    private const string TextureFolder = "chara/sorcha/skinfit/";
    private const int MaxMaterialBytes = ushort.MaxValue;

    // Each body material suffix, the layout Sorcha Refit names it by and the label a player knows it by. The same three
    // the Proteus fork's UVRemapService.InferBodyType names; Eve's own _eve material draws with its own shader package and
    // is left out.
    private static readonly (string Suffix, string Layout, string Label)[] Layouts =
        [("_bibo", "bibo", "Bibo+"), ("_b", "gen3", "Gen3"), ("_a", "gen2", "Vanilla")];

    // One texture of the material the fit changes: Index in the material, GamePath it names now. Source is the mod's file
    // there, carried into the character's layout; Own is the game path the character's own skin material names in the
    // same sampler, named instead.
    internal sealed record Texture(int Index, string GamePath, string? Source, string? Own);

    // MaterialFile is the tattoo's material as Penumbra serves it (a file of the mod), MaterialGamePath the path the
    // character's body loads its skin material from, From and To the layouts (Sorcha Refit's names).
    internal sealed record Plan(string MaterialFile, string MaterialGamePath, string From, string To, Texture[] Textures)
    {
        public bool Converts => From != To;
    }

    // The layout of a body skin material by its game path, else null.
    public static string? Layout(string materialGamePath)
        => Entry(materialGamePath) is { } entry ? entry.Layout : null;

    public static string Label(string layout) => Layouts.FirstOrDefault(entry => entry.Layout == layout).Label ?? layout;

    // The same body material for the other layouts: where a tattoo made for another body puts its material.
    public static IEnumerable<string> Siblings(string materialGamePath)
    {
        if (Entry(materialGamePath) is not { } own)
            yield break;
        var stem = materialGamePath[..^(own.Suffix.Length + ".mtrl".Length)];
        foreach (var other in Layouts.Where(entry => entry.Layout != own.Layout))
            yield return $"{stem}{other.Suffix}.mtrl";
    }

    private static (string Suffix, string Layout, string Label)? Entry(string materialGamePath)
    {
        if (!materialGamePath.Contains("/obj/body/", StringComparison.OrdinalIgnoreCase) || !materialGamePath.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase))
            return null;
        var stem = materialGamePath[..^".mtrl".Length];
        foreach (var entry in Layouts)
        {
            if (stem.EndsWith(entry.Suffix, StringComparison.OrdinalIgnoreCase))
                return entry;
        }
        return null;
    }

    // "Love womb tattoo (Bibo+ on Gen3 skin)": BodyFit.FittedTo reads it as a fit of the tattoo, so the stack shows the two
    // as one row and the card's switch takes it off.
    public static string ModName(string modName, Plan plan) => $"{modName.Trim()} ({Label(plan.From)} on {Label(plan.To)} skin)";

    // Whether what a fit's name says it fits onto ("Gen3 skin") names a skin fit.
    public static bool IsOnto(string onto)
        => Layouts.Any(entry => onto == $"{entry.Label} skin");

    // Whether a file Penumbra serves is in the mod folder.
    public static bool IsIn(string? file, string modFolder)
    {
        if (file is null || !Path.IsPathFullyQualified(file))
            return false;
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modFolder)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(file).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    // The textures a skin material names, each with the sampler that reads it.
    public static IEnumerable<(uint Sampler, int Index, string Path)> Textures(DawntrailHair.Material material)
    {
        for (var offset = 0; offset + 12 <= material.Samplers.Length; offset += 12)
        {
            var index = material.Samplers[offset + 8];
            if (index < material.TexturePaths.Length && material.TexturePaths[index] is { Length: > 0 } path)
                yield return (BinaryPrimitives.ReadUInt32LittleEndian(material.Samplers.AsSpan(offset)), index, path);
        }
    }

    // The character's own skin material's textures by sampler.
    public static IReadOnlyDictionary<uint, string> Samplers(DawntrailHair.Material material)
    {
        var samplers = new Dictionary<uint, string>();
        foreach (var (sampler, _, path) in Textures(material))
            samplers.TryAdd(sampler, path);
        return samplers;
    }

    // What a fit of the tattoo's material (its bytes, served from materialFile in modFolder) changes for a character whose
    // body loads its skin material from materialGamePath with own's textures, else null when it would change nothing.
    // served gives the file Penumbra serves the actor for a game path (a full path, another game path, or the path itself
    // when nothing changes it; null when Penumbra cannot say), and gameHas whether the game ships a path.
    public static Plan? PlanFor(string materialFile, ReadOnlySpan<byte> material, string modFolder, string materialGamePath, string from, string to,
        IReadOnlyDictionary<uint, string> own, Func<string, string?> served, Func<string, bool> gameHas)
    {
        if (DawntrailHair.Parse(material) is not { Shader: SkinShader } parsed)
            return null;
        var converts = from != to;
        var textures = new List<Texture>();
        foreach (var (sampler, index, path) in Textures(parsed))
        {
            if (textures.Any(texture => texture.Index == index) || served(path) is not { } file)
                continue;
            if (converts && IsIn(file, modFolder))
            {
                textures.Add(new(index, path, Path.GetFullPath(file), null));
                continue;
            }
            // Across layouts every texture not the mod's own is the other body's, drawn for its layout; within one, only
            // a texture nothing serves is replaced.
            var missing = string.Equals(file, path, StringComparison.OrdinalIgnoreCase) && !gameHas(path);
            if ((converts || missing) && own.TryGetValue(sampler, out var ownPath) && !string.Equals(ownPath, path, StringComparison.OrdinalIgnoreCase))
                textures.Add(new(index, path, null, ownPath));
        }
        // Across layouts the material itself is what the fit moves, even when no texture changes.
        return textures.Count > 0 || converts ? new(materialFile, materialGamePath, from, to, [.. textures]) : null;
    }

    // Where the fit's carried texture of a material index goes: under Sorcha's own folder, named after the fit, so two
    // fits never share one.
    public static string TexturePath(string fitName, int index)
        => $"{TextureFolder}{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fitName)))[..12]}/{index}.tex";

    // The material with the given textures (index -> game path) named instead, else null when it cannot be read or
    // written back.
    public static byte[]? WithTextures(ReadOnlySpan<byte> data, IReadOnlyDictionary<int, string> paths)
        => DawntrailHair.Parse(data) is { } material && Rename(material, paths) is { } renamed ? DawntrailHair.Write(renamed) : null;

    // The material with the given textures named instead, another shader package when given, and one more texture after
    // its own when given (no sampler reads it yet); null when its names cannot be read. Its string table is laid out again
    // the way Penumbra's MtrlFile writes one: texture, UV set and colour set names, then the shader package's, each once,
    // padded to four bytes. TexturePaths stay as they were read.
    public static DawntrailHair.Material? Rename(DawntrailHair.Material material, IReadOnlyDictionary<int, string> paths, string? shader = null, string? added = null)
    {
        var entries = 4 * (material.TextureCount + material.UvSetCount + material.ColorSetCount);
        var head = material.Head;
        if (head.Length < entries || added is not null && material.TextureCount == byte.MaxValue)
            return null;
        var table = head.AsSpan(entries);
        var names = new List<(string Text, ushort Second)>();
        for (var entry = 0; entry < entries / 4; entry++)
        {
            var second = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(4 * entry + 2));
            string text;
            if (entry < material.TextureCount && paths.TryGetValue(entry, out var path))
            {
                // A named path is the file the game loads, so the flag that makes it load a "--" name goes.
                text = path;
                second &= unchecked((ushort)~DawntrailHair.Dx11Flag);
            }
            else if (Text(table, BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(4 * entry))) is { } kept)
            {
                text = kept;
            }
            else
            {
                return null;
            }
            names.Add((text, second));
        }
        if (added is not null)
            names.Insert(material.TextureCount, (added, 0));
        var pool = new MemoryStream();
        var placed = new Dictionary<string, ushort>(StringComparer.Ordinal);
        var written = new byte[4 * names.Count];
        for (var entry = 0; entry < names.Count; entry++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(written.AsSpan(4 * entry), Place(names[entry].Text));
            BinaryPrimitives.WriteUInt16LittleEndian(written.AsSpan(4 * entry + 2), names[entry].Second);
        }
        shader ??= material.Shader;
        var shaderOffset = Place(shader);
        while (pool.Length % 4 != 0)
            pool.WriteByte(0);
        if (pool.Length > ushort.MaxValue)
            return null;
        return material with
        {
            Head = [.. written, .. pool.ToArray()],
            StringTableSize = (ushort)pool.Length,
            ShaderNameOffset = shaderOffset,
            Shader = shader,
            TextureCount = (byte)(material.TextureCount + (added is null ? 0 : 1)),
        };

        ushort Place(string text)
        {
            if (!placed.TryGetValue(text, out var offset))
            {
                offset = placed[text] = (ushort)pool.Length;
                pool.Write(Encoding.ASCII.GetBytes(text + "\0"));
            }
            return offset;
        }

        static string? Text(ReadOnlySpan<byte> strings, int offset)
        {
            if (offset >= strings.Length)
                return null;
            var length = strings[offset..].IndexOf((byte)0);
            return length < 0 ? null : Encoding.ASCII.GetString(strings.Slice(offset, length));
        }
    }

    // Red, green, blue, alpha bytes of an uncompressed .tex as Penumbra writes it (stored blue, green, red, alpha).
    public static byte[] Rgba(TattooBuilder.Image image)
    {
        var pixels = image.Width * image.Height;
        var rgba = new byte[pixels * 4];
        var source = image.Data.AsSpan(image.Offset, pixels * 4);
        for (var pixel = 0; pixel < pixels * 4; pixel += 4)
        {
            rgba[pixel] = source[pixel + 2];
            rgba[pixel + 1] = source[pixel + 1];
            rgba[pixel + 2] = source[pixel];
            rgba[pixel + 3] = image.HasAlpha ? source[pixel + 3] : (byte)255;
        }
        return rgba;
    }

    // The fit mod: the material at the character's material path and the carried textures at theirs (TexturePath).
    public static void WritePack(string packPath, string modName, string description, string materialGamePath, byte[] material,
        IReadOnlyList<(string GamePath, string File)> textures, IReadOnlyList<string> notes)
    {
        if (Layout(materialGamePath) is null || material.Length is 0 or > MaxMaterialBytes
            || textures.Any(texture => !texture.GamePath.StartsWith(TextureFolder, StringComparison.Ordinal) || !TattooBuilder.IsTexturePath(texture.GamePath))
            || textures.DistinctBy(texture => texture.GamePath, StringComparer.Ordinal).Count() != textures.Count)
            throw new InvalidDataException("The fitted skin could not be saved as a mod.");
        BodyFit.WriteFiles(packPath, modName, description, Stamp, notes,
        [
            (materialGamePath.ToLowerInvariant(), "materials/0.mtrl", stream => stream.Write(material)),
            .. textures.Select((texture, index) => (texture.GamePath, $"textures/{index}.tex", (Action<Stream>)(stream =>
            {
                using var file = File.OpenRead(texture.File);
                file.CopyTo(stream);
            }))),
        ]);
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string bibo = "chara/human/c1401/obj/body/b0001/material/v0001/mt_c1401b0001_bibo.mtrl";
        const string gen3 = "chara/human/c1401/obj/body/b0001/material/v0001/mt_c1401b0001_b.mtrl";
        if (Layout(bibo) != "bibo" || Layout(gen3) != "gen3" || Layout("chara/equipment/e0001/material/v0001/mt_c0201e0001_top_a.mtrl") is not null
            || !Siblings(gen3).SequenceEqual([bibo, "chara/human/c1401/obj/body/b0001/material/v0001/mt_c1401b0001_a.mtrl"])
            || Label("gen2") != "Vanilla" || !IsOnto("Gen3 skin") || IsOnto("RueXB+ Small"))
            throw new InvalidOperationException("Skin layouts must follow the body material's suffix.");

        const uint diffuse = 0x115306BE, normal = 0x0C5EC1F1, mask = 0x8A4E82B6;
        var tattoo = DawntrailHair.Build(SkinShader, [("chara/bibo_raen_base.tex", 0), ("chara/bibo_raen_norm.tex", 0), ("chara/bibo_raen_mask.tex", 0)],
            [(0x38A64362, [0.4f, 0.1f, 0.25f])], [(diffuse, 0), (normal, 1), (mask, 2)], []);
        var folder = Path.Combine(Path.GetTempPath(), "Love womb tattoo");
        var mod = new Dictionary<string, string>
        {
            ["chara/bibo_raen_base.tex"] = Path.Combine(folder, "base.tex"),
            ["chara/bibo_raen_norm.tex"] = Path.Combine(folder, "norm.tex"),
        };
        var own = new Dictionary<uint, string> { [diffuse] = "chara/bibo/raen_d.tex", [normal] = "chara/bibo/raen_n.tex", [mask] = "chara/bibo/raen_m.tex" };
        string? Served(string path) => mod.GetValueOrDefault(path) ?? path;

        // Same layout: only the mask nothing serves is pointed at the character's own.
        if (PlanFor(Path.Combine(folder, "m.mtrl"), tattoo, folder, bibo, "bibo", "bibo", own, Served, _ => false) is not { Converts: false } same
            || same.Textures.Length != 1 || same.Textures[0] != new Texture(2, "chara/bibo_raen_mask.tex", null, "chara/bibo/raen_m.tex"))
            throw new InvalidOperationException("A missing skin texture must be pointed at the character's own.");
        mod["chara/bibo_raen_mask.tex"] = Path.Combine(folder, "mask.tex");
        if (PlanFor(Path.Combine(folder, "m.mtrl"), tattoo, folder, bibo, "bibo", "bibo", own, Served, _ => false) is not null)
            throw new InvalidOperationException("A tattoo whose textures all load needs no fit.");

        // Across layouts: the mod's own textures are carried, any other is the character's own.
        mod.Remove("chara/bibo_raen_mask.tex");
        if (PlanFor(Path.Combine(folder, "m.mtrl"), tattoo, folder, gen3, "bibo", "gen3", own, Served, path => path == "chara/bibo_raen_mask.tex") is not { Converts: true } across
            || !across.Textures.Select(texture => (texture.Index, texture.Source is not null, texture.Own)).SequenceEqual([(0, true, null), (1, true, null), (2, false, "chara/bibo/raen_m.tex")]))
            throw new InvalidOperationException("A tattoo for another layout must carry its own textures and name the character's for the rest.");

        // The rewritten material names the new paths, keeps its shader, constants and samplers, and parses again.
        var path0 = TexturePath("Love womb tattoo (Bibo+ on Gen3 skin)", 0);
        if (WithTextures(tattoo, new Dictionary<int, string> { [0] = path0, [2] = "chara/bibo/raen_m.tex" }) is not { } rewritten
            || DawntrailHair.Parse(rewritten) is not { } read || DawntrailHair.Parse(tattoo) is not { } before
            || !read.TexturePaths.SequenceEqual([path0, "chara/bibo_raen_norm.tex", "chara/bibo/raen_m.tex"]) || read.Shader != SkinShader
            || !read.Samplers.SequenceEqual(before.Samplers) || !read.Values.SequenceEqual(before.Values) || read.StringTableSize % 4 != 0
            || !TattooBuilder.IsTexturePath(path0) || path0 != TexturePath("Love womb tattoo (Bibo+ on Gen3 skin)", 0))
            throw new InvalidOperationException("A fitted skin material must name its new textures and keep the rest.");

        var image = new TattooBuilder.Image([0, 0, 1, 2, 3, 4], 2, 1, 1, true);
        if (!Rgba(image).SequenceEqual(new byte[] { 3, 2, 1, 4 }) || !Rgba(image with { HasAlpha = false }).SequenceEqual(new byte[] { 3, 2, 1, 255 }))
            throw new InvalidOperationException("Penumbra's stored blue, green, red, alpha must be read as red, green, blue, alpha.");
    }
#endif
}

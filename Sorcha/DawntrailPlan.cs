using System.Text.Json.Nodes;

namespace Sorcha;

// Which files of an installed mod made before Dawntrail change, and how: its hair materials (DawntrailHair) and gear
// materials (DawntrailGear) with the textures they read. Files are named by their path in the mod's folder, lower case
// with '/' (PathOf). Pure; DawntrailUpgrade reads and writes the files.
internal static class DawntrailPlan
{
    private const int MaxDepth = 32;

    // Materials: each material to rewrite, with the game path of the index map a gear material will read (null for hair).
    // Masks: each mask to repack, and whether it is gear's. Normals: each hair normal map with the mask whose alpha it
    // takes. Indexes: each index map to add to the mod, with the normal map it is made from; the options that serve it are
    // already written into the mod's meta.json (PlanFor).
    internal sealed record Plan(IReadOnlyDictionary<string, string?> Materials, IReadOnlyList<(string File, bool Gear)> Masks,
        IReadOnlyDictionary<string, string> Normals, IReadOnlyDictionary<string, string> Indexes);

    // The mod's own files, and the game's: whether each has a path, and a small file's bytes or null.
    internal sealed record Files(Func<string, bool> Has, Func<string, byte[]?> Read, Func<string, bool> GameHas, Func<string, byte[]?> GameRead);

    // An option with files: the object in meta.json, and the same as game path to file.
    private sealed record Scope(JsonObject Json, Dictionary<string, string> Paths);

    private enum Role
    {
        HairMask,
        HairNormal,
        GearMask,
    }

    // What to update, from the mod's meta.json (Penumbra's mod file version 4: DefaultData.Files and every option's
    // Files, game path to file). An index map is added to meta.json beside its normal map in every option serving that one.
    // Each texture gets one role, so no file is repacked twice.
    // A hair material's textures are looked up in the option holding it, then the default option, then the first option
    // that has them; every other option that replaces one of its textures adds its own files. A mask's new pixels depend on
    // it alone; a normal map takes the alpha of the first mask it is paired with (Floppiest Viera Ears' male and female
    // ears share one normal map over two masks).
    // A gear material whose index map neither the mod nor the game would serve stays as it is: a texture the game cannot
    // find may keep a piece from being drawn.
    public static Plan PlanFor(JsonNode? meta, Files files)
    {
        var scopes = new List<Scope>();
        Scope? defaults = null;
        if (meta is JsonObject root)
        {
            Collect(root["DefaultData"], scopes, 0);
            defaults = scopes.FirstOrDefault();
            Collect(root["Groups"], scopes, 0);
        }

        var materials = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        var masks = new List<(string File, bool Gear)>();
        var normals = new Dictionary<string, string>(StringComparer.Ordinal);
        var indexes = new Dictionary<string, string>(StringComparer.Ordinal);
        var roles = new Dictionary<string, Role>(StringComparer.Ordinal);
        var parsed = new Dictionary<string, DawntrailHair.Material?>(StringComparer.Ordinal);
        foreach (var scope in scopes)
        {
            // Copied, since planning a gear material adds its index map to the options.
            foreach (var (gamePath, file) in scope.Paths.ToArray())
            {
                if (!gamePath.EndsWith(".mtrl", StringComparison.Ordinal))
                    continue;
                if (!parsed.TryGetValue(file, out var material))
                    parsed[file] = material = files.Read(file) is { } bytes ? DawntrailHair.Parse(bytes) : null;
                if (material is null)
                    continue;
                if (DawntrailHair.NeedsUpdate(material))
                    PlanHair(material, file, scope);
                else if (DawntrailGear.NeedsUpdate(material) && !materials.ContainsKey(file))
                    PlanGear(material, file, gamePath);
            }
        }
        return new Plan(materials, masks, normals, indexes);

        void PlanHair(DawntrailHair.Material material, string file, Scope scope)
        {
            materials[file] = null;
            if (DawntrailHair.TexturesOf(material) is not ({ } normal, { } mask))
                return;
            foreach (var option in scopes.Where(other => other != scope && (other.Paths.ContainsKey(normal) || other.Paths.ContainsKey(mask))).Prepend(scope))
            {
                if (Find(mask, option, scope) is not { } maskFile)
                    continue;
                if (roles.TryAdd(maskFile, Role.HairMask))
                    masks.Add((maskFile, false));
                if (roles[maskFile] == Role.HairMask && Find(normal, option, scope) is { } normalFile && roles.TryAdd(normalFile, Role.HairNormal))
                    normals[normalFile] = maskFile;
            }
        }

        string? Find(string gamePath, Scope option, Scope holder)
            => option.Paths.GetValueOrDefault(gamePath) ?? holder.Paths.GetValueOrDefault(gamePath) ?? defaults?.Paths.GetValueOrDefault(gamePath)
                ?? scopes.Select(other => other.Paths.GetValueOrDefault(gamePath)).FirstOrDefault(file => file is not null);

        void PlanGear(DawntrailHair.Material material, string file, string gamePath)
        {
            var (normal, mask) = DawntrailHair.TexturesOf(material);
            var index = DawntrailGear.IndexPath(normal!);
            foreach (var option in scopes)
            {
                if (option.Paths.ContainsKey(index) || !option.Paths.TryGetValue(normal!, out var normalFile) || !files.Has(normalFile))
                    continue;
                var indexFile = IndexFile(normalFile);
                option.Paths[index] = indexFile;
                option.Json[index] = indexFile.Replace('/', '\\');
            }
            if (!scopes.Any(option => option.Paths.ContainsKey(index)) && !files.GameHas(index))
            {
                // A recoloured game piece reads the game's textures: its index map is the one the game's own material names.
                if (files.GameRead(gamePath) is not { } game || DawntrailHair.Parse(game) is not { } own
                    || DawntrailGear.TextureOf(own, DawntrailGear.IndexSampler) is not { } ownIndex || !files.GameHas(ownIndex))
                    return;
                index = ownIndex;
            }
            materials[file] = index;
            if (mask is null || DawntrailGear.MaskHoldsSpecular(material))
                return;
            foreach (var option in scopes)
                if (option.Paths.TryGetValue(mask, out var maskFile) && roles.TryAdd(maskFile, Role.GearMask))
                    masks.Add((maskFile, true));
        }

        // The index map made from a normal map, once however many options serve it, beside it under a free name.
        string IndexFile(string normalFile)
        {
            if (indexes.FirstOrDefault(made => made.Value == normalFile).Key is { } known)
                return known;
            var name = DawntrailGear.IndexPath(normalFile);
            var free = name;
            for (var number = 2; files.Has(free) || indexes.ContainsKey(free); number++)
                free = $"{Path.ChangeExtension(name, null)}{number}.tex";
            indexes[free] = normalFile;
            return free;
        }
    }

    // Every object under node with a Files object (an option, or Combining's containers) is one scope.
    private static void Collect(JsonNode? node, List<Scope> scopes, int depth)
    {
        if (depth > MaxDepth)
            return;
        if (node is JsonArray array)
        {
            foreach (var item in array)
                Collect(item, scopes, depth + 1);
            return;
        }
        if (node is not JsonObject element)
            return;
        if (element["Files"] is JsonObject files)
        {
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (gamePath, file) in files)
            {
                if (file is JsonValue value && value.TryGetValue(out string? path))
                    paths.TryAdd(PathOf(gamePath), PathOf(path));
            }
            scopes.Add(new(files, paths));
        }
        foreach (var (name, child) in element)
        {
            if (name != "Files")
                Collect(child, scopes, depth + 1);
        }
    }

    // A game path or a file of the mod as plans hold them: lower case, '/' separators.
    public static string PathOf(string path) => path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

#if DEBUG
    public static void SelfCheck()
    {
        const string normal = "chara/human/c1801/obj/zear/z0003/texture/c1801z0003_etc_n.tex";
        const string mask = "chara/human/c1801/obj/zear/z0003/texture/c1801z0003_etc_s.tex";
        var old = DawntrailHair.Build(DawntrailHair.ShaderName, [(normal, 0), (mask, 0)], DawntrailHair.EndwalkerConstants, DawntrailHair.HairSamplers, [0, 0, 0, 0]);
        var skin = DawntrailHair.Build("skin.shpk", [(normal, 0)], DawntrailHair.EndwalkerConstants, [(0x0C5EC1F1, 0)], []);
        var vanilla = DawntrailHair.Build(DawntrailHair.ShaderName, [("chara/elsewhere_n.tex", 0), ("chara/elsewhere_s.tex", 0)], DawntrailHair.EndwalkerConstants, DawntrailHair.HairSamplers, []);
        // Floppiest Viera Ears' layout, trimmed: the female option ships its own mask but borrows the male option's normal
        // map; each sex has its own mask at the same game path. A skin material and a vanilla-texture material besides.
        var meta = JsonNode.Parse($$"""
            {
              "FileVersion": 4,
              "DefaultData": { "Files": { "chara/human/c1801/obj/zear/z0003/material/mt_c1801z0003_fac_a.mtrl": "skin.mtrl" } },
              "Groups": [
                { "Name": "Male Viera", "Options": [ { "Name": "Just Ears", "Files": {
                  "chara/human/c1701/obj/zear/z0002/material/mt_c1701z0002_a.mtrl": "Male Viera\\Just Ears\\a.mtrl",
                  "{{normal}}": "Male Viera\\Just Ears\\etc_n.tex",
                  "{{mask}}": "Male Viera\\Just Ears\\etc_s.tex" } } ] },
                { "Name": "Female Viera", "Options": [ { "Name": "Just Ears", "Files": {
                  "chara/human/c1801/obj/zear/z0003/material/mt_c1801z0003_a.mtrl": "female viera\\just ears\\a.mtrl",
                  "{{mask}}": "Female Viera\\Just Ears\\etc_s.tex",
                  "chara/human/c1801/obj/zear/z0004/material/mt_c1801z0004_a.mtrl": "female viera\\vanilla.mtrl" } } ] }
              ]
            }
            """)!;
        var untouched = meta.ToJsonString();
        var hair = PlanFor(meta, new(_ => true, file => file switch
        {
            "skin.mtrl" => skin,
            "male viera/just ears/a.mtrl" or "female viera/just ears/a.mtrl" => old,
            "female viera/vanilla.mtrl" => vanilla,
            _ => null,
        }, _ => false, _ => null));
        if (!hair.Materials.Keys.SequenceEqual(["female viera/just ears/a.mtrl", "female viera/vanilla.mtrl", "male viera/just ears/a.mtrl"])
            || hair.Materials.Values.Any(index => index is not null) || hair.Indexes.Count != 0 || meta.ToJsonString() != untouched
            || !hair.Masks.SequenceEqual([("male viera/just ears/etc_s.tex", false), ("female viera/just ears/etc_s.tex", false)])
            || hair.Normals.Count != 1 || hair.Normals["male viera/just ears/etc_n.tex"] != "male viera/just ears/etc_s.tex")
            throw new InvalidOperationException("An update must cover every old hair material and each of its options' textures once.");

        // A top whose two sizes share one material and normal map, another whose two colours each bring their own normal
        // map, a recolour of a game piece that reads the game's textures, and one whose textures are nowhere.
        const string piece = "chara/equipment/e0139", top = $"{piece}/texture/v01_c0201e0139_top", colour = $"{piece}/texture/v01_c0201e0139_dwn";
        const string recoloured = "chara/equipment/e0200/material/v0001/mt_c0201e0200_top_a.mtrl";
        meta = JsonNode.Parse($$"""
            {
              "DefaultData": { "Files": { "{{recoloured}}": "recolour.mtrl", "chara/equipment/e0201/material/v0001/mt_c0201e0201_top_a.mtrl": "lost.mtrl" } },
              "Groups": [ { "Options": [
                { "Files": { "{{piece}}/material/v0001/mt_c0201e0139_top_a.mtrl": "Top\\a.mtrl", "{{top}}_n.tex": "Top\\n.tex", "{{top}}_m.tex": "Top\\m.tex" } },
                { "Files": { "{{piece}}/material/v0001/mt_c0201e0139_top_a.mtrl": "Top\\a.mtrl", "{{top}}_n.tex": "Top\\n.tex", "{{top}}_m.tex": "Top\\m.tex" } } ] },
                { "Options": [ { "Files": { "{{piece}}/material/v0001/mt_c0201e0139_dwn_a.mtrl": "dwn.mtrl", "{{colour}}_n.tex": "red_n.tex" } },
                { "Files": { "{{colour}}_n.tex": "Blue_n.tex" } } ] } ]
            }
            """)!;
        const string gameIndex = "chara/equipment/e0200/texture/v01_c0201e0200_top_id.tex";
        var gear = PlanFor(meta, new(file => file is "top/n.tex" or "top/m.tex" or "red_n.tex" or "blue_n.tex" or "blue_id.tex", file => file switch
        {
            "top/a.mtrl" => DawntrailGear.BuildOld($"{top}_n.tex", $"{top}_m.tex"),
            "dwn.mtrl" => DawntrailGear.BuildOld($"{colour}_n.tex", $"{colour}_m.tex"),
            "recolour.mtrl" => DawntrailGear.BuildOld("chara/old/recolour_n.tex", "chara/old/recolour_m.tex"),
            "lost.mtrl" => DawntrailGear.BuildOld("chara/old/lost_n.tex", "chara/old/lost_m.tex"),
            _ => null,
        }, path => path == gameIndex, path => path == recoloured ? DawntrailHair.Build(DawntrailGear.Shader, [(gameIndex, 0)], [], [(DawntrailGear.IndexSampler, 0)], []) : null));
        var options = meta["Groups"]!.AsArray().SelectMany(group => group!["Options"]!.AsArray()).Select(option => option!["Files"]!.AsObject()).ToArray();
        if (gear.Materials.Count != 3 || gear.Materials["top/a.mtrl"] != $"{top}_id.tex" || gear.Materials["dwn.mtrl"] != $"{colour}_id.tex" || gear.Materials["recolour.mtrl"] != gameIndex
            || !gear.Masks.SequenceEqual([("top/m.tex", true)]) || gear.Normals.Count != 0)
            throw new InvalidOperationException("An update must cover every old gear material it can give an index map, and no other.");
        // blue_id.tex is another file of this mod, so blue's gets a number.
        if (gear.Indexes.Count != 3 || gear.Indexes["red_id.tex"] != "red_n.tex"
            || gear.Indexes["top/n_id.tex"] != "top/n.tex" || gear.Indexes["blue_id2.tex"] != "blue_n.tex"
            || !options.Select((option, number) => option[$"{(number < 2 ? top : colour)}_id.tex"]?.GetValue<string>())
                .SequenceEqual(["top\\n_id.tex", "top\\n_id.tex", "red_id.tex", "blue_id2.tex"]))
            throw new InvalidOperationException("Every option that serves a normal map must serve the index map made from it, made once.");
        if (PlanFor(JsonNode.Parse("""{ "FileVersion": 4, "Groups": [] }"""), new(_ => true, _ => old, _ => true, _ => null)).Materials.Count != 0
            || PathOf("A\\B/C.TEX") != "a/b/c.tex")
            throw new InvalidOperationException("A mod without files has nothing to update.");
    }
#endif
}

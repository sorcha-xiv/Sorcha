using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace Sorcha;

// Mods that only recolor another mod, such as a sweater recolor that replaces only textures another sweater mod's
// materials name, never the game's. Neither Penumbra's mod format nor XIV Mod Archive records what a mod needs, and
// descriptions name it in free text, so the files decide. A mod whose replaced files are all textures
// (ModFiles.OnlyTextures), at least one of which the game does not have, is a recolor: those textures load only where
// another mod's material names them. Its bases are the installed mods whose .mtrl files name one of them. A body's skin
// textures are shared paths ("chara/bibo_raen_base.tex") that skins and tattoos replace for that body, and that a whole
// skin with its own materials names too: on a path a body mod's material names, only body mods are bases, so such a
// skin competes with the others and is never kept under them. A material keeps its texture paths as plain
// zero-terminated ASCII, so finding them needs no parsing of the format.
// The other way round: a mod that replaces gear models and no gear material, whose models name a gear material that
// neither the game nor the mod has, needs the mod it reshapes, which holds that material ("model only, download the
// original"). Its bases are the installed mods replacing that material in any material set. A model keeps its material
// names ("/mt_c0201e6072_top_b.mtrl") in its string block near the start of the file, as zero-terminated ASCII too.
// When the game has every material such a mod's models name, the files cannot tell it from a mod that reshapes the game's
// own gear, and it shows with the game's textures. It then needs another mod only if its description says so
// (ModFiles.NeedsOriginal), and its bases are the installed mods replacing the most of those materials.
// Both kinds share one map, so the studio keeps either over its base and offers the base the same way
// (SorchaWindow.Requirements.cs).
internal static partial class ModRequirements
{
    private const long MaxMaterialBytes = 1024 * 1024;
    private const int MaxMaterialsPerMod = 4096;
    // A model's string block follows its header and one 136-byte vertex declaration per mesh, well inside this.
    private const int ModelHeadBytes = 512 * 1024;
    private const int MaxModelsPerMod = 64;
    // The material sets looked for in the game's files: an item's materials sit in its variant's set, v0001 for most.
    private const int GameMaterialSets = 10;
    private static readonly EnumerationOptions MaterialSearch = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
    };

    // Mod directory -> the directories of the installed mods it needs (empty when none is installed). gameHas answers
    // whether the game itself has a file; materialTextures lists the texture paths a mod's materials name, and is asked
    // only when some mod is a recolor; modelMaterials lists the material names a mod's models hold, and is asked only for
    // a mod that replaces gear models and no gear material. isBody tells a body mod by its directory.
    public static Dictionary<string, string[]> Find(
        IReadOnlyCollection<KeyValuePair<string, ModFiles>> mods,
        Func<string, bool> gameHas,
        Func<string, IEnumerable<string>> materialTextures,
        Func<string, IEnumerable<string>> modelMaterials,
        Func<string, bool> isBody)
    {
        var found = FindRecolors(mods, gameHas, materialTextures, isBody);
        foreach (var (directory, bases) in FindModelOnly(mods, gameHas, modelMaterials, isBody))
            found[directory] = bases;
        return found;
    }

    private static Dictionary<string, string[]> FindModelOnly(
        IReadOnlyCollection<KeyValuePair<string, ModFiles>> mods,
        Func<string, bool> gameHas,
        Func<string, IEnumerable<string>> modelMaterials,
        Func<string, bool> isBody)
    {
        var needing = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var saidOnly = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (directory, files) in mods)
        {
            if (files.GearModels.Length == 0 || files.GearMaterials.Length > 0)
                continue;
            var named = modelMaterials(directory).Select(GearMaterialOfName).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var missing = named.Where(key => !Enumerable.Range(1, GameMaterialSets).Any(set => gameHas(InSet(key, set)))).ToHashSet(StringComparer.Ordinal);
            if (missing.Count > 0)
                needing[directory] = missing;
            else if (named.Count > 0 && files.NeedsOriginal && !isBody(directory))
                saidOnly[directory] = named;
        }
        if (needing.Count == 0 && saidOnly.Count == 0)
            return new(StringComparer.OrdinalIgnoreCase);

        var heldBy = mods
            .SelectMany(pair => pair.Value.GearMaterials.Select(GearMaterialKey).OfType<string>().Select(key => (Key: key, Directory: pair.Key)))
            .ToLookup(pair => pair.Key, pair => pair.Directory, StringComparer.Ordinal);
        var found = needing.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.SelectMany(key => heldBy[key])
                .Where(directory => !directory.Equals(pair.Key, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            StringComparer.OrdinalIgnoreCase);
        foreach (var (directory, named) in saidOnly)
        {
            // Another mod of one of its game items (gloves the outfit borrows, say) holds fewer of them than the original.
            var holders = named.SelectMany(key => heldBy[key].Distinct(StringComparer.OrdinalIgnoreCase))
                .GroupBy(holder => holder, StringComparer.OrdinalIgnoreCase)
                .Select(group => (Directory: group.Key, Held: group.Count()))
                .ToArray();
            found[directory] = [.. holders.Where(holder => holder.Held == holders.Max(other => other.Held))
                .Select(holder => holder.Directory).Order(StringComparer.OrdinalIgnoreCase)];
        }
        return found;
    }

    // A gear material without its set ("chara/equipment/e6072/material/mt_c0201e6072_top_b.mtrl"), from a material name
    // a model holds; null for any other material (a skin material comes with the body mod, not with gear).
    internal static string? GearMaterialOfName(string name)
    {
        if (GearMaterialName().Match(name.Replace('\\', '/').ToLowerInvariant()) is not { Success: true } match)
            return GearMaterialKey(name.Replace('\\', '/').ToLowerInvariant());
        var folder = match.Groups["kind"].Value == "e" ? "equipment" : "accessory";
        return $"chara/{folder}/{match.Groups["kind"].Value}{match.Groups["set"].Value}/material/{match.Groups["file"].Value}";
    }

    // A gear material's game path without its set, else null.
    internal static string? GearMaterialKey(string path)
        => GearMaterialPath().Match(path) is { Success: true } match ? match.Groups["folder"].Value + match.Groups["file"].Value : null;

    private static string InSet(string key, int set)
    {
        var slash = key.LastIndexOf('/');
        return $"{key[..(slash + 1)]}v{set:D4}/{key[(slash + 1)..]}";
    }

    [GeneratedRegex(@"^/?(?<file>mt_c\d{4}(?<kind>[ea])(?<set>\d{4})_[a-z]{3}[^/]*\.mtrl)$", RegexOptions.CultureInvariant)]
    private static partial Regex GearMaterialName();

    [GeneratedRegex(@"^(?<folder>chara/(?:equipment/e\d{4}|accessory/a\d{4})/material/)v\d{4}/(?<file>[^/]+\.mtrl)$", RegexOptions.CultureInvariant)]
    private static partial Regex GearMaterialPath();

    private static Dictionary<string, string[]> FindRecolors(
        IReadOnlyCollection<KeyValuePair<string, ModFiles>> mods,
        Func<string, bool> gameHas,
        Func<string, IEnumerable<string>> materialTextures,
        Func<string, bool> isBody)
    {
        var recolored = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (directory, files) in mods)
        {
            var missing = files.OnlyTextures.Where(path => !gameHas(path)).ToHashSet(StringComparer.Ordinal);
            if (missing.Count > 0)
                recolored[directory] = missing;
        }
        if (recolored.Count == 0)
            return new(StringComparer.OrdinalIgnoreCase);

        var wanted = recolored.Values.SelectMany(paths => paths).ToHashSet(StringComparer.Ordinal);
        var namedBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (directory, _) in mods)
            foreach (var path in materialTextures(directory).Where(wanted.Contains).Distinct(StringComparer.Ordinal))
            {
                if (!namedBy.TryGetValue(path, out var directories))
                    namedBy[path] = directories = [];
                directories.Add(directory);
            }
        foreach (var directories in namedBy.Values)
        {
            if (directories.Any(isBody))
                directories.RemoveAll(directory => !isBody(directory));
        }

        return recolored.ToDictionary(
            pair => pair.Key,
            pair => pair.Value
                .SelectMany(path => namedBy.GetValueOrDefault(path) ?? [])
                .Where(directory => !directory.Equals(pair.Key, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    // The texture paths named by the materials in a mod's folder, bounded in count and size. The folder comes from
    // Penumbra, its files from the mod's creator: links are skipped and an unreadable file names nothing.
    public static List<string> ReadMaterialTextures(string modFolder)
    {
        var found = new List<string>();
        try
        {
            var root = new DirectoryInfo(modFolder);
            if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0)
                return found;
            foreach (var file in root.EnumerateFiles("*.mtrl", MaterialSearch).Take(MaxMaterialsPerMod))
                if (file.Length <= MaxMaterialBytes)
                    found.AddRange(MaterialTextures(File.ReadAllBytes(file.FullName)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
        }
        return found;
    }

    // The material names held by the models in a mod's folder, read like ReadMaterialTextures, from the start of each.
    public static List<string> ReadModelMaterials(string modFolder)
    {
        var found = new List<string>();
        try
        {
            var root = new DirectoryInfo(modFolder);
            if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0)
                return found;
            var head = new byte[ModelHeadBytes];
            foreach (var file in root.EnumerateFiles("*.mdl", MaterialSearch).Take(MaxModelsPerMod))
            {
                using var stream = file.OpenRead();
                var length = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
                found.AddRange(Strings(head.AsSpan(0, length).ToArray(), ".mtrl"));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
        }
        return found;
    }

    // Every zero-terminated run of printable ASCII that ends in .tex and has a folder, as a game path.
    public static IEnumerable<string> MaterialTextures(byte[] material) => Strings(material, ".tex");

    // Every zero-terminated run of printable ASCII that ends in the extension and has a folder (a model's material
    // names start with one), lower case with forward slashes.
    private static IEnumerable<string> Strings(byte[] material, string extension)
    {
        var start = 0;
        for (var index = 0; index <= material.Length; index++)
        {
            if (index < material.Length && material[index] is >= 0x20 and <= 0x7E)
                continue;
            var length = index - start;
            if (length is > 5 and <= 260 && (index == material.Length || material[index] == 0))
            {
                var text = Encoding.ASCII.GetString(material, start, length).Replace('\\', '/').ToLowerInvariant();
                if (text.EndsWith(extension, StringComparison.Ordinal) && text.Contains('/'))
                    yield return text;
            }
            start = index + 1;
        }
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string sweater = "chara/equipment/e0891/turtleneck_sweater_d.tex";
        const string vanilla = "chara/equipment/e6057/texture/v01_c0101e6057_top_base.tex";
        // A material's string block: shader name, texture paths, junk bytes between them.
        var material = Encoding.ASCII.GetBytes($"\u0001\u0002skin.shpk\0{sweater.ToUpperInvariant()}\0{vanilla}\0\u0003mt_x.mtrl\0Chara\\Equipment\\e0891\\second_n.tex");
        var named = MaterialTextures(material).ToArray();
        if (!named.SequenceEqual([sweater, vanilla, "chara/equipment/e0891/second_n.tex"]))
            throw new InvalidOperationException("Material texture reading failed.");

        KeyValuePair<string, ModFiles>[] mods =
        [
            new("Crimmas", ModFiles.None with { OnlyTextures = [sweater, vanilla] }),
            new("Lonely", ModFiles.None with { OnlyTextures = ["chara/nowhere/lonely_d.tex"] }),
            new("Tattoo", ModFiles.None with { OnlyTextures = [vanilla] }),
            new("Yawn", ModFiles.None with { Reshaped = ["e0891"] }),
            new("Other", ModFiles.None),
        ];
        var materials = new Dictionary<string, string[]>
        {
            ["Yawn"] = [sweater, vanilla],
            ["Other"] = [vanilla],
            ["Crimmas"] = [sweater],
        };
        var found = Find(mods, path => path == vanilla, directory => materials.GetValueOrDefault(directory) ?? [], _ => [], _ => false);
        if (found.Count != 2 || !found["crimmas"].SequenceEqual(["Yawn"]) || found["Lonely"].Length != 0 || found.ContainsKey("Tattoo"))
            throw new InvalidOperationException("Recolor requirement matching failed.");

        // Love womb tattoo: a whole Bibo+ skin whose material names the shared skin textures that Sinful Nun's tattoo
        // replaces alone and Rue+'s material names too. Rue+ is the tattoo's base; Love womb only competes with it.
        const string raenBase = "chara/bibo_raen_base.tex";
        var skins = Find([new("Sinful Nun", ModFiles.None with { OnlyTextures = [raenBase] }), new("Rue+", ModFiles.None), new("Love womb", ModFiles.None)],
            _ => false, directory => directory == "Sinful Nun" ? [] : [raenBase], _ => [], directory => directory == "Rue+");
        var noBody = Find([new("Sinful Nun", ModFiles.None with { OnlyTextures = [raenBase] }), new("Love womb", ModFiles.None)],
            _ => false, directory => directory == "Sinful Nun" ? [] : [raenBase], _ => [], _ => false);
        if (!skins["Sinful Nun"].SequenceEqual(["Rue+"]) || !noBody["Sinful Nun"].SequenceEqual(["Love womb"]))
            throw new InvalidOperationException("On a body's skin texture, only body mods may be a recolor's bases.");

        var asked = false;
        if (Find([mods[2], mods[3]], _ => true, _ => { asked = true; return []; }, _ => { asked = true; return []; }, _ => false).Count != 0 || asked)
            throw new InvalidOperationException("Materials and models must be read only when a mod may need another.");

        // Koneko's Spring Ribbon Rue+ YAS: one female top model naming the original's "b" material and a skin material;
        // the game has only the "a" one. Its original replaces "b" in set 2, another mod only the male "b".
        var model = Encoding.ASCII.GetBytes("D\u0000\u0005\u0000/mt_c0201b0001_bibo.mtrl\0/mt_c0201e6072_top_b.mtrl\0j_kosi\0\u0001");
        var names = Strings(model, ".mtrl").ToArray();
        if (!names.SequenceEqual(["/mt_c0201b0001_bibo.mtrl", "/mt_c0201e6072_top_b.mtrl"])
            || GearMaterialOfName(names[0]) is not null
            || GearMaterialOfName(names[1]) != "chara/equipment/e6072/material/mt_c0201e6072_top_b.mtrl"
            || GearMaterialOfName("/mt_c0101a0034_rir_a.mtrl") != "chara/accessory/a0034/material/mt_c0101a0034_rir_a.mtrl"
            || GearMaterialOfName("chara/equipment/e0727/material/v0003/mt_c0101e0727_top_a.mtrl") != "chara/equipment/e0727/material/mt_c0101e0727_top_a.mtrl")
            throw new InvalidOperationException("A model's gear material names must become set-less material paths.");
        KeyValuePair<string, ModFiles>[] gear =
        [
            new("Koneko YAS", ModFiles.None with { GearModels = ["chara/equipment/e6072/model/c0201e6072_top.mdl"] }),
            new("Koneko", ModFiles.None with { GearModels = ["chara/equipment/e6072/model/c0201e6072_top.mdl"],
                GearMaterials = ["chara/equipment/e6072/material/v0002/mt_c0201e6072_top_b.mtrl"] }),
            new("Trauma", ModFiles.None with { GearMaterials = ["chara/equipment/e6072/material/v0001/mt_c0101e6072_top_b.mtrl"] }),
            new("Refit", ModFiles.None with { GearModels = ["chara/equipment/e6072/model/c0201e6072_top.mdl"] }),
        ];
        var gameFiles = new HashSet<string> { "chara/equipment/e6072/material/v0001/mt_c0201e6072_top_a.mtrl" };
        string[] Named(string directory) => directory switch
        {
            "Koneko YAS" => [.. names],
            "Refit" => ["/mt_c0201e6072_top_a.mtrl"],
            _ => throw new InvalidOperationException("Only a mod with models and no gear material may have its models read."),
        };
        var needs = Find(gear, gameFiles.Contains, _ => [], Named, _ => false);
        if (needs.Count != 1 || !needs["koneko yas"].SequenceEqual(["Koneko"])
            || !Find([gear[0]], gameFiles.Contains, _ => [], Named, _ => false)["Koneko YAS"].SequenceEqual(Array.Empty<string>()))
            throw new InvalidOperationException("A model-only mod must need the installed mods holding the gear materials the game lacks.");

        // Jessie for Bimbo+: the game has both materials its models name, and its description says it needs the original.
        const string dress = "chara/equipment/e6032/material/v0001/mt_c0201e6032_top_a.mtrl";
        const string gloves = "chara/equipment/e6039/material/v0001/mt_c0201e6039_glv_a.mtrl";
        var upscale = ModFiles.None with { GearModels = ["chara/equipment/e6032/model/c0201e6032_top.mdl"], NeedsOriginal = true };
        KeyValuePair<string, ModFiles>[] said =
        [
            new("Jessie Bimbo+", upscale),
            new("Jessie", ModFiles.None with { GearMaterials = [dress, gloves] }),
            new("Sadist", ModFiles.None with { GearMaterials = [gloves, gloves.Replace("v0001", "v0002", StringComparison.Ordinal)] }),
            new("Reshape", upscale with { NeedsOriginal = false }),
            new("Body", upscale),
        ];
        var saidNeeds = Find(said, _ => true, _ => [], _ => ["/mt_c0201e6032_top_a.mtrl", "/mt_c0201e6039_glv_a.mtrl"], directory => directory == "Body");
        if (saidNeeds.Count != 1 || !saidNeeds["Jessie Bimbo+"].SequenceEqual(["Jessie"])
            || Find([said[0]], _ => true, _ => [], _ => ["/mt_c0201e6032_top_a.mtrl"], _ => false)["Jessie Bimbo+"].Length != 0)
            throw new InvalidOperationException("A model-only mod that says it needs its original must need the mod holding the most of its materials.");
        if (ReadMaterialTextures(Path.Combine(Path.GetTempPath(), "sorcha-missing-mod-" + Guid.NewGuid())).Count != 0)
            throw new InvalidOperationException("A missing mod folder must name no textures.");
    }
#endif
}

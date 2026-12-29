using System.Text.Json;
using System.Text.RegularExpressions;
using Glamourer.Api.Enums;

namespace Sorcha;

// What an installed mod's meta.json replaces: the models it reshapes, and, when every file it replaces is a texture,
// those textures' game paths (lower case, forward slashes), which ModRequirements checks for a mod that only recolors
// another mod. A mod that replaces a model, a material or any other file, or swaps files, has none. Defaults names, per
// option group, the options Penumbra turns on when Sorcha sends no choice for that group (its DefaultSettings: an index
// for a single-choice group, a bit mask for the others), so the details panel shows the real option instead of
// "default". PoseLoops are the idle pose loops it replaces or swaps in any option (EmoteMotions.Poses), as game paths.
// Materials are the gear material sets whose materials it replaces, as MaterialKey gives them ("e0194_dwn/4").
// Layout is where its animation (.pap) and timeline (.tmb) files sit, else its effects, by default and per option
// (AnimationLayout), from which the studio's partner gets its files (PenumbraPreview.Partner.cs). GearModels and GearMaterials are the gear .mdl
// and .mtrl game paths it replaces, from which ModRequirements finds a model-only mod and the mods holding its
// materials. Originals are the Heliosphere mods its description links to, apart from its own page (Website), which is
// where a model-only mod names the mod it needs, and NeedsOriginal whether the description says it needs one
// (SaysNeedsOriginal). RequiredPage is the XIV Mod Archive id of the one mod its description calls required, else empty
// (XmaSearch.OnlyRequiredId). CoverFlags are the game flags it sets for pieces of the slots that can hide others (Eqp
// manipulations of the Head, Body, Hands and Legs slots, by slot and model set, in any option; GearCover reads which
// other slots they let draw). FirstModels are the
// choices that turn on its first gear models when its defaults turn on none (FirstOptions; null reads as none).
// Models are the options that hold its gear models (null reads as unknown).
// CrashingFiles are its animation files that would crash the game (PropSlots), as full paths (null reads as none).
// Website is the page meta.json names as the mod's own (untrusted text, never opened as is; empty when none).
internal sealed record ModFiles(string[] Reshaped, string[] OnlyTextures, IReadOnlyDictionary<string, string[]> Defaults, string[] PoseLoops,
    string[] Materials, AnimationLayout Layout, string[] GearModels, string[] GearMaterials, HeliosphereLink[] Originals,
    IReadOnlyDictionary<(ApiEquipSlot Slot, int Set), ulong>? CoverFlags = null, IReadOnlyDictionary<string, string[]>? FirstModels = null, string Website = "",
    ModelOptions? Models = null, IReadOnlySet<string>? CrashingFiles = null, bool NeedsOriginal = false,
    string RequiredPage = "")
{
    public static readonly ModFiles None = new([], [], new Dictionary<string, string[]>(), [], [], AnimationLayout.None, [], [], []);
}

// Where a mod's gear models are: in its default files (ByDefault), and by group in the options that hold one. OverDefault are
// the groups whose every model replaces one of the default files': the piece shows without them, as one body's or size's.
internal sealed record ModelOptions(bool ByDefault, (string Group, int Priority, string[] Options)[] Groups, string[] OverDefault)
{
    // The names of the options that hold a gear model, each group's first.
    public IEnumerable<string> Names => Groups.SelectMany(group => group.Options.Prepend(group.Group));

    // Names, for the options that are on.
    public IEnumerable<string> NamesOn(IReadOnlyDictionary<string, List<string>> chosen)
        => Groups.Select(group => (group.Group, On: group.Options.Where(option => chosen.TryGetValue(group.Group, out var on) && on.Contains(option, StringComparer.Ordinal)).ToArray()))
            .Where(group => group.On.Length > 0).SelectMany(group => group.On.Prepend(group.Group));

    // The chosen options whose model the game draws, after their group's name since a pack can repeat its options in each
    // group ("EXQB Nipples Barbell"), else null. Penumbra lets the group of the highest priority win, a later one of equals.
    public string? Drawn(IReadOnlyDictionary<string, List<string>> chosen)
        => Groups.Select(group => (group.Group, group.Priority, On: group.Options.Where(option => chosen.TryGetValue(group.Group, out var on) && on.Contains(option, StringComparer.Ordinal)).ToArray()))
            .Where(group => group.On.Length > 0).Reverse().OrderByDescending(group => group.Priority).FirstOrDefault() is { Group: { } name, On: { } drawn } ? $"{name} {string.Join(", ", drawn)}" : null;
}

// The models an installed mod reshapes: the gear folders ("e6116", "a0034") and hairstyle folders ("h0164") whose model
// or material files it replaces, and the ear models it replaces, by model race ("c1801z0003", EarShapes). Penumbra's
// changed items name everything a mod touches, even through one borrowed texture, so they over-report what a preview
// should put on:
// - a coat mod replaces one jacket but also lists a second one whose textures it reuses; only the first shows the coat.
// - a shirt mod lists other shirts and necklaces it borrows textures from; previewing a necklace for it would only
//   change the player's neck piece.
// - a hair mod replaces one hairstyle but lists others for borrowed textures, which would leave its hairstyle unknown
//   and the preview showing the player's own hair.
// AppearancePlan.PreviewableEquipment and Hairstyle below use these instead. Penumbra's API does not list a mod's files,
// so they are read from its meta.json, where Penumbra keeps them since its mod file version 4 (it migrates older mods
// on load): DefaultData.Files and every option's Files, keyed by game path. PenumbraPreview.ReshapedBy owns the reads.
internal static partial class ReshapedModels
{
    private const long MaxMetaBytes = 4 * 1024 * 1024;
    private static readonly JsonDocumentOptions MetaOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    // The model folder an item's ModelMain points to: its set id in the low 16 bits, under chara/equipment for body gear
    // and chara/accessory for jewellery. Weapons use other paths and get none.
    public static string? Folder(ApiEquipSlot slot, ulong modelMain)
    {
        var set = modelMain & 0xFFFF;
        return slot switch
        {
            ApiEquipSlot.Head or ApiEquipSlot.Body or ApiEquipSlot.Hands or ApiEquipSlot.Legs or ApiEquipSlot.Feet => $"e{set:D4}",
            ApiEquipSlot.Ears or ApiEquipSlot.Neck or ApiEquipSlot.Wrists or ApiEquipSlot.RFinger or ApiEquipSlot.LFinger => $"a{set:D4}",
            _ => null,
        };
    }

    // A gear model's slot in its file names (mt_c0201e0194_dwn_a.mtrl is a leg material), or null for weapons.
    public static string? SlotSuffix(ApiEquipSlot slot)
        => slot switch
        {
            ApiEquipSlot.Head => "met",
            ApiEquipSlot.Body => "top",
            ApiEquipSlot.Hands => "glv",
            ApiEquipSlot.Legs => "dwn",
            ApiEquipSlot.Feet => "sho",
            ApiEquipSlot.Ears => "ear",
            ApiEquipSlot.Neck => "nek",
            ApiEquipSlot.Wrists => "wrs",
            ApiEquipSlot.RFinger => "rir",
            ApiEquipSlot.LFinger => "ril",
            _ => null,
        };

    // A material set of one slot of a gear model, as ModFiles.Materials holds it: "e0194_dwn/4" is
    // chara/equipment/e0194/material/v0004/ for the legs. Without a set, the prefix every set of that slot starts with.
    public static string MaterialKey(string folder, string suffix, int? set = null) => $"{folder}_{suffix}/{set}";

    // The one hairstyle a mod reshapes, or null when it reshapes none or several (one per race's own number); the
    // caller then keeps what Penumbra's changed items say. A hair folder's number is the hairstyle.
    public static int? Hairstyle(IReadOnlyCollection<string> reshaped)
        => reshaped.Where(folder => folder[0] == 'h').Take(2).ToArray() is [var only] ? int.Parse(only[1..]) : null;

    // The ear shapes a mod reshapes for one model race (raceSexId 1801: female Viera), lowest first. Ear model 3 of a race
    // is ear shape 3 among the character's options. Only models count: Floppiest Viera Ears replaces female ear 3 and male
    // ear 2, and also keeps tail textures under female ear 2's folder, which it does not reshape.
    public static int[] EarShapes(IReadOnlyCollection<string> reshaped, int raceSexId)
    {
        var prefix = $"c{raceSexId:D4}z";
        return [.. reshaped.Where(folder => folder.StartsWith(prefix, StringComparison.Ordinal)).Select(folder => int.Parse(folder[prefix.Length..])).Order()];
    }

    // modFolder: the mod's own folder in Penumbra's library. An unreadable or oversized meta.json reshapes nothing,
    // which leaves every listed item and hairstyle to choose from.
    public static ModFiles Read(string modFolder)
        => ReadMeta(modFolder, FromMeta) is { } files ? files with { CrashingFiles = PropSlots.BrokenFiles(files.Layout, modFolder) } : ModFiles.None;

    // Where a mod's look files sit (AnimationLayout.ReadLook), read on demand: kept for every mod, whole file lists would
    // cost far more than the rest of ModFiles.
    public static AnimationLayout ReadLook(string modFolder) => ReadMeta(modFolder, AnimationLayout.ReadLook) ?? AnimationLayout.None;

    private static T? ReadMeta<T>(string modFolder, Func<JsonElement, T> read) where T : class
    {
        try
        {
            var meta = new FileInfo(Path.Combine(modFolder, "meta.json"));
            if (!meta.Exists || meta.Length > MaxMetaBytes || (meta.Attributes & FileAttributes.ReparsePoint) != 0)
                return null;
            using var stream = meta.OpenRead();
            using var document = JsonDocument.Parse(stream, MetaOptions);
            return read(document.RootElement);
        }
        // InvalidOperationException: a value of another type than its name says.
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static ModFiles FromMeta(JsonElement root)
    {
        var folders = new SortedSet<string>(StringComparer.Ordinal);
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        var poseLoops = new SortedSet<string>(StringComparer.Ordinal);
        var materials = new SortedSet<string>(StringComparer.Ordinal);
        var gearModels = new SortedSet<string>(StringComparer.Ordinal);
        var gearMaterials = new SortedSet<string>(StringComparer.Ordinal);
        var coverFlags = new Dictionary<(ApiEquipSlot Slot, int Set), ulong>();
        var onlyTextures = true;
        Collect(root, new Found(folders, paths, poseLoops, materials, gearModels, gearMaterials, coverFlags), ref onlyTextures);
        var defaults = Defaults(root);
        var (byDefault, groups, overDefault) = ModelGroups(root);
        return new([.. folders], onlyTextures ? [.. paths] : [], defaults, [.. poseLoops], [.. materials], AnimationLayout.Read(root),
            [.. gearModels], [.. gearMaterials], Originals(root), coverFlags,
            FirstOptions.Of(byDefault, groups.Select(group => group.Group), defaults), Website(root), new(byDefault, [.. groups
                .Select(group => (group.Group.Name, group.Priority, group.Group.Options.Where(option => option.Has).Select(option => option.Name).ToArray()))
                .Where(group => group.Item3.Length > 0)], overDefault), NeedsOriginal: SaysNeedsOriginal(Description(root)),
            RequiredPage: XmaSearch.OnlyRequiredId(Description(root), XmaSearch.ModIdOf(Website(root))));
    }

    private static string Website(JsonElement root)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Website", out var website) && website.ValueKind == JsonValueKind.String
            ? website.GetString()! : string.Empty;

    // Whether the default files hold a gear model, each option group with its options that do, and ModelOptions.OverDefault,
    // for FirstOptions and ModelOptions. Body-variant outfits put each body's model in an option of a group that starts on None (Rising Star, XMA
    // 167327: its top and legs groups both do), so their preview showed the game's own gear.
    private static (bool ByDefault, List<(FirstOptions.Group Group, int Priority)> Groups, string[] OverDefault) ModelGroups(JsonElement root)
    {
        var groups = new List<(FirstOptions.Group, int)>();
        var overDefault = new List<string>();
        if (root.ValueKind != JsonValueKind.Object)
            return (false, groups, []);
        var byDefault = root.TryGetProperty("DefaultData", out var data) ? GearModelsIn(data) : [];
        if (root.TryGetProperty("Groups", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var group in list.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object
                    || !group.TryGetProperty("Name", out var name) || name.ValueKind != JsonValueKind.String
                    || !group.TryGetProperty("Options", out var options) || options.ValueKind != JsonValueKind.Array)
                    continue;
                var single = group.TryGetProperty("Type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "Single";
                var priority = group.TryGetProperty("Priority", out var value) && value.TryGetInt32(out var number) ? number : 0;
                var models = options.EnumerateArray().Select(option => (Name: OptionName(option), Models: GearModelsIn(option))).ToArray();
                groups.Add((new(name.GetString()!, single, [.. models.Select(option => (option.Name, option.Models.Count > 0))]), priority));
                if (byDefault.Count > 0 && models.SelectMany(option => option.Models).ToArray() is { Length: > 0 } held && held.All(byDefault.Contains))
                    overDefault.Add(name.GetString()!);
            }
        }
        return (byDefault.Count > 0, groups, [.. overDefault]);
    }

    // The gear models a container's files or swaps replace.
    private static HashSet<string> GearModelsIn(JsonElement container)
    {
        var models = new HashSet<string>(StringComparer.Ordinal);
        if (container.ValueKind != JsonValueKind.Object)
            return models;
        foreach (var property in container.EnumerateObject())
        {
            if (property.Name is not ("Files" or "FileSwaps") || property.Value.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var file in property.Value.EnumerateObject())
                if (file.Name.Replace('\\', '/').ToLowerInvariant() is var path && GearFile().Match(path) is { Success: true } gear && gear.Groups["kind"].Value == "model")
                    models.Add(path);
        }
        return models;
    }

    private static string OptionName(JsonElement option)
        => option.ValueKind == JsonValueKind.Object && option.TryGetProperty("Name", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString() ?? string.Empty
            : string.Empty;

    private static string Description(JsonElement root)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Description", out var description) && description.ValueKind == JsonValueKind.String
            ? description.GetString()! : string.Empty;

    private static HeliosphereLink[] Originals(JsonElement root)
    {
        var own = Website(root) is { Length: > 0 } website ? HeliosphereLink.Parse(website) : null;
        return [.. HeliosphereLink.InText(Description(root)).Where(link => link != own)];
    }

    // Whether a sentence of the description says the mod needs the one it is made from: "This is a model only upscale",
    // "The original file is required", "Requires original mod". One that says it does not need it counts for nothing.
    internal static bool SaysNeedsOriginal(string description)
        => description.Split(['.', '!', '\n']).Any(sentence => NeedsOriginalText().IsMatch(sentence) && !NotText().IsMatch(sentence));

    [GeneratedRegex(@"\bmodels?[\s-]+only\b|\boriginal\b.*\b(?:required|needed|necessary)\b|\b(?:requires?|required|needs?|install|download)\b.*\boriginal\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NeedsOriginalText();

    [GeneratedRegex(@"\b(?:not|no|without)\b|n['\u2019]t\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotText();

    // Penumbra writes DefaultSettings only when it is not 0 (GroupSerialization.FillGroup), so a missing one is the first
    // option of a single-choice group and none of the others'.
    private static Dictionary<string, string[]> Defaults(JsonElement root)
    {
        var defaults = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return defaults;
        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object
                || !group.TryGetProperty("Name", out var name) || name.ValueKind != JsonValueKind.String
                || !group.TryGetProperty("Options", out var options) || options.ValueKind != JsonValueKind.Array)
                continue;
            var names = options.EnumerateArray().Select(OptionName).ToArray();
            var setting = group.TryGetProperty("DefaultSettings", out var value) && value.TryGetUInt64(out var number) ? number : 0UL;
            var single = group.TryGetProperty("Type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "Single";
            defaults[name.GetString()!] = single
                ? names.Length == 0 ? [] : [names[setting < (ulong)names.Length ? (int)setting : 0]]
                : names.Where((_, index) => index < 64 && (setting & (1UL << index)) != 0).ToArray();
        }
        return defaults;
    }

    // What Collect gathers from a mod's files, by kind.
    private sealed record Found(SortedSet<string> Folders, SortedSet<string> Textures, SortedSet<string> PoseLoops, SortedSet<string> Materials,
        SortedSet<string> GearModels, SortedSet<string> GearMaterials, Dictionary<(ApiEquipSlot Slot, int Set), ulong> CoverFlags);

    // Penumbra's name for a slot whose pieces can hide others; null for the rest (GearCover.CoveredBy names no other cover).
    private static ApiEquipSlot? CoverSlot(string? name)
        => name switch
        {
            "Head" => ApiEquipSlot.Head,
            "Body" => ApiEquipSlot.Body,
            "Hands" => ApiEquipSlot.Hands,
            "Legs" => ApiEquipSlot.Legs,
            _ => null,
        };

    private static void Collect(JsonElement element, Found found, ref bool onlyTextures)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                Collect(item, found, ref onlyTextures);
            return;
        }
        if (element.ValueKind != JsonValueKind.Object)
            return;
        // { "Type": "Eqp", "Manipulation": { "SetId": 6096, "Slot": "Body", "Entry": 16139 } }
        if (element.TryGetProperty("Type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "Eqp"
            && element.TryGetProperty("Manipulation", out var eqp) && eqp.ValueKind == JsonValueKind.Object
            && eqp.TryGetProperty("Slot", out var slot) && slot.ValueKind == JsonValueKind.String && CoverSlot(slot.GetString()) is { } cover
            && eqp.TryGetProperty("SetId", out var set) && set.TryGetInt32(out var setId)
            && eqp.TryGetProperty("Entry", out var entry) && entry.TryGetUInt64(out var flags))
            found.CoverFlags[(cover, setId)] = flags;

        foreach (var property in element.EnumerateObject())
        {
            if (property.Name is "Files" or "FileSwaps" && property.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var file in property.Value.EnumerateObject())
                {
                    var path = file.Name.Replace('\\', '/').ToLowerInvariant();
                    if (ModelPath().Match(path) is { Success: true } match)
                        found.Folders.Add(match.Groups["folder"].Value);
                    if (EarModel().Match(path) is { Success: true } ear)
                        found.Folders.Add($"c{ear.Groups["race"].Value}z{ear.Groups["ear"].Value}");
                    if (MaterialPath().Match(path) is { Success: true } material)
                        found.Materials.Add(MaterialKey(material.Groups["folder"].Value, material.Groups["slot"].Value, int.Parse(material.Groups["set"].Value)));
                    if (GearFile().Match(path) is { Success: true } gear)
                        (gear.Groups["kind"].Value == "model" ? found.GearModels : found.GearMaterials).Add(path);
                    if (PoseLoopPath().IsMatch(path))
                        found.PoseLoops.Add(path);
                    // A swap shows another game file, which is no recolor.
                    if (property.Name == "FileSwaps" || !path.EndsWith(".tex", StringComparison.Ordinal))
                        onlyTextures = false;
                    else
                        found.Textures.Add(path);
                }
            }
            else
            {
                Collect(property.Value, found, ref onlyTextures);
            }
        }
    }

    [GeneratedRegex(@"^chara/(?:equipment/(?<folder>e\d{4})|accessory/(?<folder>a\d{4})|human/c\d{4}/obj/hair/(?<folder>h\d{4}))/(?:model|material)/",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ModelPath();

    [GeneratedRegex(@"^chara/human/c(?<race>\d{4})/obj/zear/z(?<ear>\d{4})/model/[^/]+\.mdl$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EarModel();

    // A gear material: its model folder, its material set (the v folder) and the slot in its file name.
    [GeneratedRegex(@"^chara/(?:equipment/(?<folder>e\d{4})|accessory/(?<folder>a\d{4}))/material/v(?<set>\d{4})/mt_c\d{4}[ea]\d{4}_(?<slot>[a-z]{3})[_.]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MaterialPath();

    // A gear model or material file (a mod may also ship a material of another set's folder, or one with any name).
    [GeneratedRegex(@"^chara/(?:equipment/e\d{4}|accessory/a\d{4})/(?<kind>model|material)/(?:v\d{4}/)?[^/]+\.(?:mdl|mtrl)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GearFile();

    // A race's idle pose loop: standing (pose01_loop) or its chair, ground or doze variant (s_, j_, l_).
    [GeneratedRegex(@"^chara/human/c\d{4}/animation/a0001/bt_common/emote/(?:[sjl]_)?pose\d{2}_loop\.pap$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PoseLoopPath();

#if DEBUG
    public static void SelfCheck()
    {
        // Bladerunner Coat's and Sampo's meta.json, trimmed: reshaped models and materials, and borrowed textures.
        const string meta = """
            {
              "FileVersion": 4,
              "DefaultData": { "Files": { "chara/accessory/a0034/material/v0001/mt_c0101a0034_rir_a.mtrl": "x" } },
              "Groups": [
                { "Name": "Base", "Options": [ { "Name": "Base model", "Files": {
                  "chara/equipment/e0727/texture/v03_c0201e0727_top_n.tex": "base\\a.tex",
                  "chara/equipment/e6116/model/c0101e6116_top.mdl": "base\\b.mdl",
                  "Chara\\Equipment\\E6116\\Material\\v0001\\mt_c0201e6116_top_a.mtrl": "base\\c.mtrl",
                  "chara/weapon/w0101/obj/body/b0001/model/w0101b0001.mdl": "base\\d.mdl"
                } } ] },
                { "Name": "Hair", "Options": [ { "Name": "chara/equipment/e0001/model/x.mdl", "Files": {
                  "chara/human/c0701/obj/hair/h0003/texture/--c0701h0003_hir_n.tex": "e.tex",
                  "chara/human/c1301/obj/hair/h0164/model/c1301h0164_hir.mdl": "f.mdl"
                } } ] }
              ]
            }
            """;
        using var document = JsonDocument.Parse(meta, MetaOptions);
        var files = FromMeta(document.RootElement);
        var reshaped = files.Reshaped;
        // Neither group names a type or a default: Penumbra reads them as checkbox groups with nothing on.
        if (!reshaped.SequenceEqual(["a0034", "e6116", "h0164"]) || files.OnlyTextures.Length != 0 || Hairstyle(reshaped) != 164
            || !files.Materials.SequenceEqual(["a0034_rir/1", "e6116_top/1"])
            || !files.GearModels.SequenceEqual(["chara/equipment/e6116/model/c0101e6116_top.mdl"])
            || !files.GearMaterials.SequenceEqual(["chara/accessory/a0034/material/v0001/mt_c0101a0034_rir_a.mtrl", "chara/equipment/e6116/material/v0001/mt_c0201e6116_top_a.mtrl"])
            || files.Originals.Length != 0
            || files.Defaults["Base"].Length != 0 || files.Defaults["Hair"].Length != 0
            || Hairstyle(["e6116"]) is not null || Hairstyle(["h0004", "h0157"]) is not null)
            throw new InvalidOperationException("Reshaped-model reading failed.");
        // One mod's meta.json with a number where a word belongs must not end the read of every other mod.
        var folder = Directory.CreateTempSubdirectory("sorcha-meta-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "meta.json"), "{ \"Groups\": [ { \"Name\": \"Base\", \"Type\": 5, \"Priority\": \"x\", \"Options\": [ { \"Name\": 5 } ] } ] }");
            _ = Read(folder);
            _ = ReadLook(folder);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        // Floppiest Viera Ears' meta.json, trimmed: female ear 3's and male ear 2's models, tail textures under female ear 2.
        using var ears = JsonDocument.Parse("""
            { "Groups": [ { "Options": [ { "Files": {
              "chara/human/c1801/obj/zear/z0003/model/c1801z0003_zer.mdl": "a.mdl",
              "chara/human/c1801/obj/zear/z0003/material/mt_c1801z0003_a.mtrl": "a.mtrl",
              "chara/human/c1801/obj/zear/z0002/texture/viera-tail-3_n.tex": "n.tex",
              "chara/human/c1701/obj/zear/z0002/model/c1701z0002_zer.mdl": "b.mdl" } } ] } ] }
            """, MetaOptions);
        var earModels = FromMeta(ears.RootElement).Reshaped;
        if (!earModels.SequenceEqual(["c1701z0002", "c1801z0003"]) || !EarShapes(earModels, 1801).SequenceEqual([3]) || !EarShapes(earModels, 1701).SequenceEqual([2])
            || EarShapes(earModels, 601).Length != 0 || Hairstyle(earModels) is not null)
            throw new InvalidOperationException("An ear mod's reshaped ear models must be read by model race, models only.");
        // xICanFixThatx Panties, trimmed: one leg model for every variant, materials for the Coeurl Tanga's set (v0004) only.
        using var tanga = JsonDocument.Parse("""
            { "Groups": [ { "Options": [ { "Files": {
              "chara/equipment/e0194/material/v0004/mt_c0201e0194_dwn_a.mtrl": "a.mtrl",
              "chara/equipment/e0194/material/v0004/mt_c0201e0194_dwn_b.mtrl": "b.mtrl",
              "chara/equipment/e0194/model/c0201e0194_dwn.mdl": "c.mdl" } } ] } ] }
            """, MetaOptions);
        if (!FromMeta(tanga.RootElement).Materials.SequenceEqual(["e0194_dwn/4"]) || MaterialKey("e0194", "dwn") != "e0194_dwn/"
            || SlotSuffix(ApiEquipSlot.Legs) != "dwn" || SlotSuffix(ApiEquipSlot.MainHand) is not null)
            throw new InvalidOperationException("Gear material set reading failed.");
        if (Folder(ApiEquipSlot.Body, 0x0001_17E4) != "e6116" || Folder(ApiEquipSlot.RFinger, 34) != "a0034"
            || Folder(ApiEquipSlot.MainHand, 0x0001_0001_0065) is not null)
            throw new InvalidOperationException("Item model folders failed.");
        // Koneko's Spring Ribbon Rue+ YAS's meta.json, trimmed: its own page as Website, the original in its description.
        using var modelOnly = JsonDocument.Parse("""
            { "Description": "Model only, download the original: https://heliosphere.app/mod/m56exewres66v770qpdq1ywm2w",
              "Website": "https://heliosphere.app/mod/7k4254b7k16a3cjvfe3k3b5hqg",
              "Groups": [ { "Options": [ { "Files": { "chara/equipment/e6072/model/c0201e6072_top.mdl": "a.mdl" } } ] } ] }
            """, MetaOptions);
        using var ownPage = JsonDocument.Parse("""{ "Description": "https://heliosphere.app/mod/7k4254b7k16a3cjvfe3k3b5hqg", "Website": "https://heliosphere.app/mod/7k4254b7k16a3cjvfe3k3b5hqg" }""", MetaOptions);
        if (FromMeta(modelOnly.RootElement) is not { GearModels: ["chara/equipment/e6072/model/c0201e6072_top.mdl"], GearMaterials: [], Originals: [var original], NeedsOriginal: true }
            || original.PageUrl != "https://heliosphere.app/mod/m56exewres66v770qpdq1ywm2w"
            || FromMeta(ownPage.RootElement).Originals.Length != 0)
            throw new InvalidOperationException("A model-only mod's models and the original its description links must be read, without its own page.");
        if (!SaysNeedsOriginal("Thanks!\nThis is a model only upscale. You will need to update and install the original mod on a lower priority than this upscale:")
            || !SaysNeedsOriginal("This is the Rue Upscale for Frilly bikini! The original file is required")
            || !SaysNeedsOriginal("Original mod by Dia. Edit by Cerberus.\nRequires original mod: https://xivmodarchive.com/modid/151115")
            || SaysNeedsOriginal("Original mod by Dia. Requires YAS.") || SaysNeedsOriginal("The original is not required.")
            || SaysNeedsOriginal("You don't need the original") || SaysNeedsOriginal(string.Empty))
            throw new InvalidOperationException("A description must say the original is needed, in one sentence that denies nothing.");
        if (!ReferenceEquals(Read(Path.Combine(Path.GetTempPath(), "sorcha-missing-mod-" + Guid.NewGuid())), ModFiles.None))
            throw new InvalidOperationException("A mod without meta.json must reshape nothing.");

        // Happy Crimmas Sweaters' meta.json, trimmed: a manipulation and textures only, an empty swap list.
        const string recolor = """
            {
              "DefaultData": { "Manipulations": [ { "Type": "Eqp" } ], "FileSwaps": {} },
              "Groups": [ { "Options": [
                { "Files": { "chara/equipment/e0891/turtleneck_sweater_d.tex": "a.tex", "Chara\\Equipment\\e6057\\texture\\V01_c0101e6057_top_b_d.tex": "a.tex" } },
                { "Files": { "chara/equipment/e0891/turtleneck_sweater_d.tex": "b.tex" } } ] } ]
            }
            """;
        using var recolorDocument = JsonDocument.Parse(recolor, MetaOptions);
        using var swapDocument = JsonDocument.Parse("""{ "Files": { "a/b_d.tex": "x" }, "FileSwaps": { "a/c_d.tex": "a/d_d.tex" } }""", MetaOptions);
        if (!FromMeta(recolorDocument.RootElement).OnlyTextures.SequenceEqual(["chara/equipment/e0891/turtleneck_sweater_d.tex", "chara/equipment/e6057/texture/v01_c0101e6057_top_b_d.tex"])
            || FromMeta(swapDocument.RootElement).OnlyTextures.Length != 0)
            throw new InvalidOperationException("Texture-only mod reading failed.");

        // [Felis] Arkesia's Glory's manipulations, trimmed: a chest set's flags (bracelets and necklace shown) and a feet
        // one. Jessie 2.0's gloves turn off the bracelet and ring bits the game's own set 6039 has.
        using var flagsDocument = JsonDocument.Parse("""
            { "Groups": [ { "Options": [ { "Manipulations": [
              { "Type": "Eqp", "Manipulation": { "SetId": 6096, "Slot": "Body", "Entry": 16139 } },
              { "Type": "Eqp", "Manipulation": { "SetId": 6096, "Slot": "Feet", "Entry": 64424509440 } },
              { "Type": "Eqp", "Manipulation": { "SetId": 6039, "Slot": "Hands", "Entry": 251658240 } } ] } ] } ] }
            """, MetaOptions);
        if (FromMeta(flagsDocument.RootElement).CoverFlags is not { Count: 2 } covers || covers[(ApiEquipSlot.Body, 6096)] != 16139
            || !covers.TryGetValue((ApiEquipSlot.Hands, 6039), out var gloves) || !GearCover.Hides(ApiEquipSlot.Hands, gloves, ApiEquipSlot.RFinger)
            || FromMeta(recolorDocument.RootElement).CoverFlags is not { Count: 0 })
            throw new InvalidOperationException("A mod's flags must be read for every slot whose pieces can hide others, and no other.");

        // [Yawn] Cropped Turtleneck's groups, trimmed, plus a checkbox group with options 1 and 3 on (mask 0b1010).
        const string options = """
            { "Groups": [
              { "Name": "Required - Textures", "Type": "Single", "Options": [ { "Name": "I LOVE TURTLENECK" } ] },
              { "Name": "Body", "Type": "Single", "DefaultSettings": 1, "Options": [ { "Name": "No Install" }, { "Name": "Tbse" } ] },
              { "Name": "Extras", "Type": "Multi", "DefaultSettings": 10, "Options": [ { "Name": "A" }, { "Name": "B" }, { "Name": "C" }, { "Name": "D" } ] },
              { "Name": "Broken", "Type": "Single", "DefaultSettings": 9, "Options": [ { "Name": "Only" } ] }
            ] }
            """;
        using var optionsDocument = JsonDocument.Parse(options, MetaOptions);
        var defaults = FromMeta(optionsDocument.RootElement).Defaults;
        if (!defaults["Required - Textures"].SequenceEqual(["I LOVE TURTLENECK"]) || !defaults["Body"].SequenceEqual(["Tbse"])
            || !defaults["Extras"].SequenceEqual(["B", "D"]) || !defaults["Broken"].SequenceEqual(["Only"]))
            throw new InvalidOperationException("Option default reading failed.");

        // Rising Star's groups, trimmed: top and legs start on None, a material group is on by default. Its first body's
        // models go on; a top already chosen, or a model in the default files, leaves the defaults alone.
        const string bodies = """
            { "Groups": [
              { "Name": "Top", "Type": "Single", "Options": [ { "Name": "None" },
                { "Name": "Large", "Files": { "chara/equipment/e0470/model/c0201e0470_top.mdl": "a.mdl" } },
                { "Name": "Small", "Files": { "chara/equipment/e0470/model/c0201e0470_top.mdl": "b.mdl" } } ] },
              { "Name": "Legs", "Type": "Single", "Options": [ { "Name": "None" },
                { "Name": "Rue", "FileSwaps": { "Chara\\Equipment\\e0470\\Model\\c0201e0470_dwn.mdl": "x.mdl" } } ] },
              { "Name": "Dress texture", "Type": "Single", "Options": [
                { "Name": "Latex", "Files": { "chara/equipment/e0470/material/v0002/mt_c0201e0470_top_dress.mtrl": "c.mtrl" } } ] }
            ] }
            """;
        using var bodiesDocument = JsonDocument.Parse(bodies, MetaOptions);
        using var chosenDocument = JsonDocument.Parse("""
            { "Groups": [
              { "Name": "Top", "Type": "Single", "DefaultSettings": 1, "Options": [ { "Name": "None" },
                { "Name": "Large", "Files": { "chara/equipment/e0470/model/c0201e0470_top.mdl": "a.mdl" } } ] },
              { "Name": "Legs", "Type": "Single", "Options": [ { "Name": "None" },
                { "Name": "Rue", "Files": { "chara/equipment/e0470/model/c0201e0470_dwn.mdl": "x.mdl" } } ] } ] }
            """, MetaOptions);
        using var defaultModelDocument = JsonDocument.Parse("""
            { "DefaultData": { "Files": { "chara/equipment/e0470/model/c0201e0470_glv.mdl": "g.mdl" } },
              "Groups": [ { "Name": "Top", "Type": "Single", "Options": [ { "Name": "None" },
                { "Name": "Large", "Files": { "chara/equipment/e0470/model/c0201e0470_top.mdl": "a.mdl" } } ] },
                { "Name": "Gloves", "Type": "Single", "Options": [ { "Name": "-" },
                { "Name": "Long", "Files": { "chara/equipment/e0470/model/c0201e0470_glv.mdl": "l.mdl" } } ] } ] }
            """, MetaOptions);
        if (FromMeta(bodiesDocument.RootElement).FirstModels is not { Count: 2 } firstModels
            || !firstModels["Top"].SequenceEqual(["Large"]) || !firstModels["Legs"].SequenceEqual(["Rue"])
            || FromMeta(chosenDocument.RootElement).FirstModels is not { Count: 0 }
            || FromMeta(defaultModelDocument.RootElement).FirstModels is not { Count: 0 }
            || FromMeta(optionsDocument.RootElement).FirstModels is not { Count: 0 })
            throw new InvalidOperationException("A mod whose defaults turn on none of its gear models must get its first ones on.");

        // [TWV] Pierce Me Pretty's groups, trimmed: every nipple shape's group has the same barbells, and Small's wins.
        using var piercingsDocument = JsonDocument.Parse("""
            { "Groups": [
              { "Name": "Metal", "Type": "Single", "Priority": 7, "Options": [ { "Name": "Gold" } ] },
              { "Name": "Puffy", "Type": "Single", "Options": [ { "Name": "Omit" },
                { "Name": "Barbell", "Files": { "chara/accessory/a0012/model/c0201a0012_rir.mdl": "p.mdl" } } ] },
              { "Name": "Small", "Type": "Single", "Priority": 5, "Options": [ { "Name": "Omit" },
                { "Name": "Barbell", "Files": { "chara/accessory/a0012/model/c0201a0012_rir.mdl": "s.mdl" } },
                { "Name": "Heart Ring", "Files": { "chara/accessory/a0012/model/c0201a0012_rir.mdl": "h.mdl" } } ] } ] }
            """, MetaOptions);
        static Dictionary<string, List<string>> Chosen(string puffy, string small) => new() { ["Metal"] = ["Gold"], ["Puffy"] = [puffy], ["Small"] = [small] };
        if (FromMeta(piercingsDocument.RootElement).Models is not { ByDefault: false, Groups.Length: 2 } models
            || models.Drawn(Chosen("Barbell", "Heart Ring")) != "Small Heart Ring" || models.Drawn(Chosen("Barbell", "Omit")) != "Puffy Barbell"
            || models.Drawn(Chosen("Omit", "Omit")) is not null || !models.Names.SequenceEqual(["Puffy", "Barbell", "Small", "Barbell", "Heart Ring"])
            || !models.NamesOn(Chosen("Omit", "Heart Ring")).SequenceEqual(["Small", "Heart Ring"]) || FromMeta(defaultModelDocument.RootElement).Models is not { ByDefault: true, Groups.Length: 2, OverDefault: ["Gloves"] }
            || models.OverDefault.Length != 0)
            throw new InvalidOperationException("The option whose gear model shows must be read from the chosen group of the highest priority.");

        // [Cyr] Lucia Idle's files, trimmed (its pose01_start plays the loop too), plus a swapped chair pose and a dance.
        const string idle = """
            { "DefaultData": {
                "Files": {
                  "chara/human/c1801/animation/a0001/bt_common/emote/pose01_loop.pap": "a.pap",
                  "chara/human/c1801/animation/a0001/bt_common/emote/pose01_start.pap": "a.pap",
                  "chara/human/c0101/animation/a0001/bt_common/emote/harvestdance_loop.pap": "b.pap"
                },
                "FileSwaps": { "Chara\\Human\\C0101\\Animation\\a0001\\bt_common\\emote\\s_pose02_loop.pap": "x.pap" } } }
            """;
        using var idleDocument = JsonDocument.Parse(idle, MetaOptions);
        var idleFiles = FromMeta(idleDocument.RootElement);
        if (!idleFiles.PoseLoops.SequenceEqual([
                "chara/human/c0101/animation/a0001/bt_common/emote/s_pose02_loop.pap",
                "chara/human/c1801/animation/a0001/bt_common/emote/pose01_loop.pap"]))
            throw new InvalidOperationException("Idle pose reading failed.");
        // The three files and the swap are the partner's too (AnimationLayout has its own SelfCheck).
        if (idleFiles.Layout.Default.Count != 3 || idleFiles.Layout.DefaultSwaps.Count != 1)
            throw new InvalidOperationException("The animation layout was not read with the mod's files.");
    }
#endif
}

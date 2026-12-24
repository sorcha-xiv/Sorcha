using Glamourer.Api.Enums;

namespace Sorcha;

// Two layers (stack indices) that change at least one of the same items. The winner sits higher in the stack,
// so Penumbra gives it the higher priority and its files take precedence wherever both mods replace a file.
internal sealed record LayerConflict(int Winner, int Loser, string[] SharedItems);

// Pure planning rules for the mod layer stack. Index 0 is the top layer: PenumbraPreview.ApplyLayers gives
// it the highest priority (TopLayerPriority), and each layer below it one less, so the order alone decides every conflict.
internal static class AppearancePlan
{
    // The new layer on top. A hair mod takes off every other hair mod, except a recolor of it or the hair it recolors
    // (requirements, as in RecolorsOverBases): a hair recolor counts as a hair mod and shows nothing without its hair.
    // A body mod's own package (BodyMods.OfTitle) takes off the packages of the other bodies of its gender: two bodies
    // replace the same files, so the one left above would keep showing. A package of the same body (its physics or
    // skeleton) and a body of the other gender stay. A body built on another (BodyMods.BodyMod.BuiltOn) keeps that body's
    // packages and goes right above its own package (BodyMods.IsOwnPackage), added on Penumbra's defaults when the stack
    // lacks it and the library has it.
    public static RecipeLayer[] WithLayer(
        IReadOnlyList<RecipeLayer> layers, RecipeLayer next, IReadOnlyList<ModChoice> mods, IReadOnlyDictionary<string, string[]> requirements)
    {
        var replacesHair = IsHair(next.ModDirectory);
        var body = BodyOf(next.ModDirectory);
        var builtOn = body is { BuiltOn.Length: > 0 } ? BodyMods.All.First(candidate => candidate.Label == body.BuiltOn) : null;
        RecipeLayer[] rest = [.. layers.Where(layer => !layer.ModDirectory.Equals(next.ModDirectory, StringComparison.OrdinalIgnoreCase)
            && !(replacesHair && IsHair(layer.ModDirectory)
                && !Recolors(layer.ModDirectory, next.ModDirectory) && !Recolors(next.ModDirectory, layer.ModDirectory))
            && !(body is not null && BodyOf(layer.ModDirectory) is { } other && other != body && other != builtOn && other.Gender == body.Gender))];
        if (builtOn is null || mods.FirstOrDefault(mod => (mod.Categories & ModCategory.Body) != 0
                && BodyMods.IsOwnPackage(ModCatalog.WithoutCreatorTags(mod.Name), builtOn)) is not { } baseMod)
            return [next, .. rest];
        var baseLayer = rest.FirstOrDefault(layer => layer.ModDirectory.Equals(baseMod.Directory, StringComparison.OrdinalIgnoreCase))
            ?? new RecipeLayer(baseMod.Directory, baseMod.Name, true, []);
        return [next, baseLayer, .. rest.Where(layer => !ReferenceEquals(layer, baseLayer))];

        bool IsHair(string directory)
            => mods.Any(mod => mod.Directory.Equals(directory, StringComparison.OrdinalIgnoreCase)
                && (mod.Categories & ModCategory.Hair) != 0);

        BodyMods.BodyMod? BodyOf(string directory)
            => mods.FirstOrDefault(mod => mod.Directory.Equals(directory, StringComparison.OrdinalIgnoreCase)) is { } mod
                && (mod.Categories & ModCategory.Body) != 0
                ? BodyMods.OfTitle(ModCatalog.WithoutCreatorTags(mod.Name))
                : null;

        bool Recolors(string recolor, string baseDirectory)
            => requirements.TryGetValue(recolor, out var bases) && bases.Contains(baseDirectory, StringComparer.OrdinalIgnoreCase);
    }

    // A recolor shows only over its base (ModRequirements): its textures load only through the base's materials, and a
    // base often ships the same textures itself, which would cover the recolor's. So no base ranks above a recolor of it:
    // a base previewed again (an option, a dye, a tryout) goes right under the lowest recolor of it instead of on top.
    // Recolors never move and every other layer keeps its order. requirements maps a recolor's directory to its bases'
    // (PenumbraPreview.Requirements).
    public static RecipeLayer[] RecolorsOverBases(IReadOnlyList<RecipeLayer> layers, IReadOnlyDictionary<string, string[]> requirements)
    {
        var order = layers.ToList();
        for (var index = 0; index < order.Count; index++)
        {
            var layer = order[index];
            if (requirements.ContainsKey(layer.ModDirectory))
                continue;
            var lowestRecolor = -1;
            for (var below = index + 1; below < order.Count; below++)
                if (requirements.TryGetValue(order[below].ModDirectory, out var bases)
                    && bases.Contains(layer.ModDirectory, StringComparer.OrdinalIgnoreCase))
                    lowestRecolor = below;
            if (lowestRecolor < 0)
                continue;
            // Removing it shifts the recolor up by one, so this index is right under it.
            order.RemoveAt(index);
            order.Insert(lowestRecolor, layer);
            index--;
        }
        return [.. order];
    }

    // The studio edits the worn look (PenumbraPreview.ActiveLayers), so a worn mod its stack no longer holds was taken
    // off there: ApplyLayers turns these off on the actor until the studio ends.
    public static RecipeLayer[] TakenOff(IReadOnlyList<RecipeLayer> stack, IReadOnlyList<RecipeLayer> worn)
        => [.. worn.Where(layer => !stack.Any(shown => shown.ModDirectory.Equals(layer.ModDirectory, StringComparison.OrdinalIgnoreCase)))];

    public static bool SameLayer(RecipeLayer left, RecipeLayer right)
        => left.ModDirectory.Equals(right.ModDirectory, StringComparison.OrdinalIgnoreCase)
            && left.Enabled == right.Enabled
            && left.Options.Count == right.Options.Count
            && left.Options.All(option => right.Options.TryGetValue(option.Key, out var values) && values.SequenceEqual(option.Value));

    // Whether two stacks hold the same mods in the same order and at least one mod's options differ. False for equal
    // stacks: applying one again asks for every layer to be set.
    public static bool OnlyOptionsDiffer(IReadOnlyList<RecipeLayer> from, IReadOnlyList<RecipeLayer> to)
        => from.Count == to.Count
            && from.Zip(to).All(pair => pair.First.ModDirectory.Equals(pair.Second.ModDirectory, StringComparison.OrdinalIgnoreCase)
                && pair.First.Enabled == pair.Second.Enabled)
            && !from.Zip(to).All(pair => SameLayer(pair.First, pair.Second));

    // Every pair of layers that Penumbra reports changing a common item, top layer first. Shared items are an
    // indicator, not a file-level diff: the winner overrides only the files both mods actually replace.
    // VisibleFiles is the file-level evidence: a lower layer with no files on screen is fully covered.
    public static LayerConflict[] Conflicts(IReadOnlyList<RecipeLayer> layers, IReadOnlyList<ModChoice> mods)
    {
        var items = layers
            .Select(layer => mods.FirstOrDefault(mod => mod.Directory.Equals(layer.ModDirectory, StringComparison.OrdinalIgnoreCase))?.AffectedItems ?? [])
            .ToArray();
        var conflicts = new List<LayerConflict>();
        for (var upper = 0; upper < layers.Count; upper++)
            for (var lower = upper + 1; lower < layers.Count; lower++)
            {
                var shared = items[upper].Intersect(items[lower], StringComparer.OrdinalIgnoreCase).ToArray();
                if (shared.Length > 0)
                    conflicts.Add(new LayerConflict(upper, lower, shared));
            }
        return [.. conflicts];
    }

    // How many of the actor's loaded files each layer supplies, by the mod folder each file lives in. Penumbra's
    // resource tree lists only the file that won each game path, so a layer with no files here shows nothing on
    // screen: higher layers replaced everything it changes, or it changes nothing the actor has loaded.
    // A null folder (a mod Penumbra no longer lists) counts zero.
    public static int[] VisibleFiles(IReadOnlyList<string?> layerFolders, IEnumerable<string> loadedFiles)
    {
        var prefixes = layerFolders
            .Select(folder => string.IsNullOrWhiteSpace(folder)
                ? null
                : Path.TrimEndingDirectorySeparator(folder.Replace('/', '\\')) + '\\')
            .ToArray();
        var counts = new int[prefixes.Length];
        foreach (var file in loadedFiles)
        {
            var path = file.Replace('/', '\\');
            for (var index = 0; index < prefixes.Length; index++)
                if (prefixes[index] is { } prefix && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    counts[index]++;
                    break;
                }
        }
        return counts;
    }

    // The items a mod's preview can put on: the ones whose model or material it reshapes when there are any, since the
    // others are listed only for textures it borrows (ReshapedModels), else every item Penumbra lists. Among the items
    // of one model and slot, when the mod replaces materials of only some of its material sets (materials, as
    // ReshapedModels.MaterialKey gives them), only the items wearing those sets (materialSet, GlamourerPreview.MaterialSet)
    // stay: on another variant the mod's model asks for materials that variant lacks and does not draw. A model and slot
    // none of whose items is known to wear such a set keeps them all.
    public static NativeItem[] PreviewableEquipment(IReadOnlyList<NativeItem> listed, IReadOnlyCollection<string> reshapedModels,
        IReadOnlyCollection<string>? materials = null, Func<NativeItem, int?>? materialSet = null)
    {
        var reshaped = listed.Where(item => item.ModelFolder is { } folder && reshapedModels.Contains(folder)).ToArray();
        NativeItem[] candidates = reshaped.Length > 0 ? reshaped : [.. listed];
        if (materials is not { Count: > 0 } || materialSet is null)
            return candidates;
        var fitting = candidates.Where(item => MaterialPrefix(item) is not { } prefix
            || !materials.Any(material => material.StartsWith(prefix, StringComparison.Ordinal))
            || materialSet(item) is { } set && materials.Contains(prefix + set)).ToArray();
        var fitted = fitting.Select(item => (item.ModelFolder, item.Slot)).ToHashSet();
        return [.. candidates.Where(item => fitting.Contains(item) || !fitted.Contains((item.ModelFolder, item.Slot)))];

        static string? MaterialPrefix(NativeItem item)
            => item.ModelFolder is { } folder && ReshapedModels.SlotSuffix(item.Slot) is { } suffix ? ReshapedModels.MaterialKey(folder, suffix) : null;
    }

    // One item for every slot the mod changes: the one already worn, else the first listed, so Preview always works,
    // even for a mod that changes several items of one slot. Slots the player keeps their own gear in (kept, a Gear
    // row's Keep your own) get none, so a preview can put on only the mod's boots.
    public static Dictionary<ApiEquipSlot, NativeItem> ChooseEquipment(IReadOnlyList<NativeItem> candidates, Func<NativeItem, bool> isEquipped,
        IReadOnlyCollection<ApiEquipSlot>? kept = null)
        => candidates.GroupBy(item => item.Slot)
            .Where(group => kept?.Contains(group.Key) != true)
            .ToDictionary(group => group.Key, group => group.FirstOrDefault(isEquipped) ?? group.First());

    private static readonly ApiEquipSlot[] ClothingSlots = [ApiEquipSlot.Body, ApiEquipSlot.Hands, ApiEquipSlot.Legs, ApiEquipSlot.Feet];

    // The slots Wear it alone empties (SorchaWindow.WearAlone.cs): the chest, hand, leg and foot slots the mod's gear does
    // not use and that are not already empty, for a mod with gear in one of them. worn gives a slot's item, null if unknown.
    public static ApiEquipSlot[] OtherClothing(IEnumerable<ApiEquipSlot> modSlots, Func<ApiEquipSlot, ulong?> worn)
    {
        var own = modSlots.ToHashSet();
        return ClothingSlots.Any(own.Contains)
            ? [.. ClothingSlots.Where(slot => !own.Contains(slot) && worn(slot) is { } id && id != GlamourerPreview.NothingFor(slot)!.Id)]
            : [];
    }

    // The mod whose items a recolor's preview puts on. A gear recolor takes its base's (SorchaWindow.Requirements.cs: its
    // own items are Penumbra's guess from texture paths). Any other recolor keeps its own: a skin or tattoo recolor's base
    // is a body mod, which may reshape the smallclothes and the Emperor's New gear; taking its items would put the
    // invisible pieces into the look and the outfit would not come back.
    public static ModChoice GearSource(ModChoice recolor, ModChoice? baseMod)
        => baseMod is not null && (recolor.Categories & ModCategory.Clothing) != 0 ? baseMod : recolor;

#if DEBUG
    public static void SelfCheck()
    {
        var first = new RecipeLayer("first", "First", true, []);
        var second = new RecipeLayer("second", "Second", true, []);
        var updated = first with { ModDirectory = "FIRST", Options = new() { ["Style"] = ["Alternate"] } };
        var none = new Dictionary<string, string[]>();
        var layers = WithLayer(WithLayer([first], second, [], none), updated, [], none);
        if (layers.Length != 2 || layers[0] != updated || layers[1] != second || first.Options.Count != 0)
            throw new InvalidOperationException("Appearance layer planning failed.");
        if (!OnlyOptionsDiffer([first, second], [updated, second]) || OnlyOptionsDiffer([first, second], [first, second])
            || OnlyOptionsDiffer([first, second], [second, updated]) || OnlyOptionsDiffer([first, second], [updated])
            || OnlyOptionsDiffer([first], [updated with { Enabled = false }]))
            throw new InvalidOperationException("Only the same mods in the same order with other options may change in place.");

        ModChoice[] hairMods = [new("first", "First", ModCategory.Hair, [], [], 184, null, []), new("second", "Second", ModCategory.Hair, [], [], 140, null, [])];
        var tattoo = new RecipeLayer("tattoo", "Tattoo", true, []);
        var replaced = WithLayer([first, tattoo], second, hairMods, none);
        if (!replaced.SequenceEqual([second, tattoo])
            || !WithLayer(replaced, updated, hairMods, none).SequenceEqual([updated, tattoo])
            || !WithLayer([first], tattoo, hairMods, none).SequenceEqual([tattoo, first]))
            throw new InvalidOperationException("Hair replacement planning failed.");
        // "second" recolors "first": either keeps the other, and a third hair takes both off.
        ModChoice[] hairWithRecolor = [.. hairMods, new("third", "Third", ModCategory.Hair, [], [], 150, null, [])];
        var hairRecolor = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { ["second"] = ["FIRST"] };
        var thirdHair = new RecipeLayer("third", "Third", true, []);
        if (!WithLayer([first, tattoo], second, hairWithRecolor, hairRecolor).SequenceEqual([second, first, tattoo])
            || !WithLayer([second, first], updated, hairWithRecolor, hairRecolor).SequenceEqual([updated, second])
            || !WithLayer([second, first, tattoo], thirdHair, hairWithRecolor, hairRecolor).SequenceEqual([thirdHair, tattoo]))
            throw new InvalidOperationException("Hair recolor planning failed.");

        ModChoice[] bodyMods =
        [
            new("Rue+", "Rue+", ModCategory.Body, [], [], null, null, []),
            new("RUEXB+", "RUEXB+", ModCategory.Body, [], [], null, null, []),
            new("rue physics", "[Elegy] Rue+ Physics", ModCategory.Body, [], [], null, null, []),
            new("TBSE", "TBSE", ModCategory.Body, [], [], null, null, []),
            new("yab", "Yet Another Body+", ModCategory.Body, [], [], null, null, []),
            new("sloppy", "[alee] Sloppy Fiend- Rue SML", ModCategory.Clothing, [], [], null, null, []),
        ];
        RecipeLayer Layer(string directory) => new(directory, directory, true, []);
        string[] Order(RecipeLayer[] stack) => [.. stack.Select(layer => layer.ModDirectory)];
        if (!Order(WithLayer([Layer("RUEXB+"), Layer("TBSE"), Layer("sloppy")], Layer("Rue+"), bodyMods, none)).SequenceEqual(["Rue+", "TBSE", "sloppy"])
            || !Order(WithLayer([Layer("Rue+")], Layer("rue physics"), bodyMods, none)).SequenceEqual(["rue physics", "Rue+"])
            || !Order(WithLayer([Layer("RUEXB+")], Layer("sloppy"), bodyMods, none)).SequenceEqual(["sloppy", "RUEXB+"])
            || !Order(WithLayer([Layer("yab"), Layer("TBSE")], Layer("Rue+"), bodyMods, none)).SequenceEqual(["Rue+", "TBSE"]))
            throw new InvalidOperationException("A body mod must take off the other bodies of its gender, and only those.");

        // RueXB+ is built on Rue+: it keeps Rue+ (with its options) and Rue+'s physics right under it, or adds Rue+ on
        // its defaults, and still takes off any other body.
        var rueWithOptions = new RecipeLayer("Rue+", "Rue+", true, new() { ["Viera Pubes"] = ["Off"] });
        var overRue = WithLayer([Layer("rue physics"), rueWithOptions, Layer("sloppy")], Layer("RUEXB+"), bodyMods, none);
        var added = WithLayer([Layer("yab"), Layer("TBSE")], Layer("RUEXB+"), bodyMods, none);
        if (!Order(overRue).SequenceEqual(["RUEXB+", "Rue+", "rue physics", "sloppy"]) || !ReferenceEquals(overRue[1], rueWithOptions)
            || !Order(added).SequenceEqual(["RUEXB+", "Rue+", "TBSE"]) || added[1].Options.Count != 0 || !added[1].Enabled
            || !Order(WithLayer([Layer("yab")], Layer("RUEXB+"), [.. bodyMods.Where(mod => mod.Directory != "Rue+")], none)).SequenceEqual(["RUEXB+"]))
            throw new InvalidOperationException("A body built on another must keep or add that body under it.");

        if (!TakenOff([updated], [second, first]).SequenceEqual([second]) || TakenOff([], [first]).Single() != first
            || TakenOff([second, first], [first]).Length != 0)
            throw new InvalidOperationException("Taken-off worn layer planning failed.");

        var recolor = new RecipeLayer("recolor", "Recolor", true, []);
        var sweater = new RecipeLayer("sweater", "Sweater", true, []);
        var other = new RecipeLayer("other", "Other", true, []);
        var secondRecolor = new RecipeLayer("recolor 2", "Recolor 2", true, []);
        var recolorOf = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { ["RECOLOR"] = ["Sweater"], ["recolor 2"] = ["sweater"] };
        if (!RecolorsOverBases([sweater, other, recolor, first], recolorOf).SequenceEqual([other, recolor, sweater, first])
            || !RecolorsOverBases([sweater, recolor, other], recolorOf).SequenceEqual([recolor, sweater, other])
            || !RecolorsOverBases([sweater, recolor, other, secondRecolor], recolorOf).SequenceEqual([recolor, other, secondRecolor, sweater])
            || !RecolorsOverBases([recolor, other, sweater], recolorOf).SequenceEqual([recolor, other, sweater])
            || !RecolorsOverBases([sweater, other], recolorOf).SequenceEqual([sweater, other])
            || !RecolorsOverBases([sweater, recolor], new Dictionary<string, string[]>()).SequenceEqual([sweater, recolor]))
            throw new InvalidOperationException("Recolor ordering failed.");
        ModChoice sweaterBase = new("sweater", "Sweater", ModCategory.Clothing | ModCategory.Chest, [], [1], null, null, []);
        ModChoice sweaterRecolor = new("recolor", "Recolor", ModCategory.Clothing | ModCategory.Chest, [], [2], null, null, []);
        ModChoice bodyBase = new("rue", "Rue+", ModCategory.Body | ModCategory.Clothing, [], [3], null, null, []);
        ModChoice skinRecolor = new("atlantic", "Atlantic", ModCategory.Other, [], [], null, null, []);
        if (GearSource(sweaterRecolor, sweaterBase) != sweaterBase || GearSource(sweaterRecolor, null) != sweaterRecolor
            || GearSource(skinRecolor, bodyBase) != skinRecolor)
            throw new InvalidOperationException("Only a gear recolor may put on its base's gear.");

        // Laced in Leather (chest, necklace, bracelet) over gloves, empty legs and boots of unknown id.
        ulong? Worn(ApiEquipSlot slot) => slot switch
        {
            ApiEquipSlot.Hands => 5,
            ApiEquipSlot.Legs => GlamourerPreview.NothingFor(ApiEquipSlot.Legs)!.Id,
            ApiEquipSlot.Body => 9,
            ApiEquipSlot.Feet => 7,
            _ => null,
        };
        if (!OtherClothing([ApiEquipSlot.Body, ApiEquipSlot.Neck, ApiEquipSlot.Wrists], Worn).SequenceEqual([ApiEquipSlot.Hands, ApiEquipSlot.Feet])
            || OtherClothing([ApiEquipSlot.Neck], Worn).Length != 0
            || !OtherClothing([ApiEquipSlot.Legs], slot => slot == ApiEquipSlot.Feet ? null : 3).SequenceEqual([ApiEquipSlot.Body, ApiEquipSlot.Hands]))
            throw new InvalidOperationException("Wear it alone must empty only the other worn clothing slots.");

        var third = new RecipeLayer("third", "Third", true, []);
        ModChoice[] overlapping =
        [
            new("first", "First", ModCategory.Body, ["Body", "Skin"], [], null, null, []),
            new("second", "Second", ModCategory.Tattoos, ["skin"], [], null, null, []),
            new("third", "Third", ModCategory.Hair, ["Hair"], [], null, null, []),
        ];
        var conflicts = Conflicts([second, third, first], overlapping);
        if (conflicts.Length != 1 || conflicts[0].Winner != 0 || conflicts[0].Loser != 2
            || !conflicts[0].SharedItems.SequenceEqual(["skin"])
            || Conflicts([first, new RecipeLayer("missing", "Missing", true, [])], overlapping).Length != 0)
            throw new InvalidOperationException("Layer conflict planning failed.");

        // "Mod" must not claim files of its sibling "Mod 2"; game paths and vanilla files belong to no layer.
        var visible = VisibleFiles(
            [@"C:\mods\Mod", @"C:/mods/Mod 2/", null],
            [@"C:\mods\Mod\chara\a.tex", @"c:\MODS\mod\chara\b.mdl", "C:/mods/Mod 2/chara/c.tex", "chara/human/c0101/d.tex", @"C:\mods\Mod 3\e.tex"]);
        if (!visible.SequenceEqual([2, 1, 0]) || VisibleFiles([], ["chara/x.tex"]).Length != 0)
            throw new InvalidOperationException("Visible-file attribution failed.");

        NativeItem[] equipment =
        [
            new(1, "Blade's Jerkin of Scouting", 1, ModCategory.Chest, ApiEquipSlot.Body, "e0727"),
            new(2, "Calfskin Rider's Jacket", 1, ModCategory.Chest, ApiEquipSlot.Body, "e6116"),
            new(3, "Slacks", 1, ModCategory.Legs, ApiEquipSlot.Legs, "e0003"),
        ];
        var unworn = ChooseEquipment(equipment, _ => false);
        var equipped = ChooseEquipment(equipment, item => item.Id == 2);
        if (unworn.Count != 2 || unworn[ApiEquipSlot.Body].Id != 1 || unworn[ApiEquipSlot.Legs].Id != 3
            || equipped.Count != 2 || equipped[ApiEquipSlot.Body].Id != 2
            || ChooseEquipment([], _ => false).Count != 0)
            throw new InvalidOperationException("Affected-equipment planning failed.");
        var legsOnly = ChooseEquipment(equipment, item => item.Id == 2, [ApiEquipSlot.Body]);
        if (legsOnly.Count != 1 || legsOnly[ApiEquipSlot.Legs].Id != 3 || ChooseEquipment(equipment, _ => false, []).Count != 2)
            throw new InvalidOperationException("A slot kept with the player's own gear must get none of the mod's.");
        // Bladerunner Coat: the borrowed-texture jerkin goes even while worn; Stigma: its borrowed-texture slot goes too.
        var coat = ChooseEquipment(PreviewableEquipment(equipment[..2], ["e6116"]), item => item.Id == 1);
        if (coat.Count != 1 || coat[ApiEquipSlot.Body].Id != 2
            || !PreviewableEquipment(equipment, ["e6116"]).Select(item => item.Id).SequenceEqual([2UL])
            || !PreviewableEquipment(equipment, ["e9999"]).SequenceEqual(equipment)
            || !PreviewableEquipment(equipment, []).SequenceEqual(equipment))
            throw new InvalidOperationException("Reshaped-equipment planning failed.");
        // xICanFixThatx Panties: e0194's leg variants 3 and 4 wear material sets 3 and 4; the mod has materials for set 4.
        NativeItem[] legs =
        [
            new(10, "Worn variant", 1, ModCategory.Legs, ApiEquipSlot.Legs, "e0194", Variant: 3),
            new(11, "Coeurl Tanga", 1, ModCategory.Legs, ApiEquipSlot.Legs, "e0194", Variant: 4),
            new(12, "Unknown set", 1, ModCategory.Legs, ApiEquipSlot.Legs, "e0194", Variant: 9),
            new(13, "Top", 1, ModCategory.Chest, ApiEquipSlot.Body, "e0194", Variant: 3),
        ];
        int? Set(NativeItem item) => item.Variant <= 5 ? item.Variant : null;
        var tanga = PreviewableEquipment(legs, ["e0194"], ["e0194_dwn/4"], Set);
        if (!tanga.Select(item => item.Id).SequenceEqual([11UL, 13UL])
            || ChooseEquipment(tanga, item => item.Id == 10)[ApiEquipSlot.Legs].Id != 11
            || !PreviewableEquipment(legs, ["e0194"], ["e0194_dwn/7"], Set).SequenceEqual(legs)
            || !PreviewableEquipment(legs, ["e0194"], [], Set).SequenceEqual(legs)
            || !PreviewableEquipment(legs, ["e0194"], ["e0194_dwn/4"], _ => null).SequenceEqual(legs))
            throw new InvalidOperationException("A mod made for one variant's materials must put on that variant.");
    }
#endif
}

using System.Text.RegularExpressions;

namespace Sorcha;

[Flags]
internal enum ModCategory
{
    None = 0,
    Hair = 1 << 0,
    Eyebrows = 1 << 1,
    Eyes = 1 << 2,
    Nose = 1 << 3,
    Lips = 1 << 4,
    Ears = 1 << 5,
    Cheeks = 1 << 6,
    Chin = 1 << 7,
    HeadDetails = 1 << 8,
    Body = 1 << 9,
    Skin = 1 << 10,
    Clothing = 1 << 11,
    Headwear = 1 << 12,
    Chest = 1 << 13,
    Hands = 1 << 14,
    Legs = 1 << 15,
    Feet = 1 << 16,
    Accessories = 1 << 17,
    Tattoos = 1 << 18,
    Piercings = 1 << 19,
    Other = 1 << 20,
    // The face preset and its features, and sculpts that replace a whole face (IsFaceSculpt).
    Face = 1 << 21,
    // Emotes: mods that replace an emote's animation, which Penumbra identifies from its files (EmoteMotions plays them).
    Emotes = 1 << 22,
    // Poses: XIV Mod Archive's pose files for posing tools (Brio, Anamnesis), never a Penumbra mod (SorchaWindow.Poses.cs).
    Poses = 1 << 23,
    Mounts = 1 << 24,
    Minions = 1 << 25,
}

internal static class ModCatalog
{
    // Every face part: Face lists their mods as one list, since XIV Mod Archive has one Face type for them all and a
    // tab per part would show the same mods under each name. Installed mods keep their part, which Locate and the
    // search's mapping still use.
    internal const ModCategory FaceParts = ModCategory.Face | ModCategory.Eyebrows | ModCategory.Eyes | ModCategory.Nose | ModCategory.Lips
        | ModCategory.Ears | ModCategory.Cheeks | ModCategory.Chin | ModCategory.HeadDetails;

    // Body shape and skin: Body lists their mods as one list, since XIV Mod Archive files skin mods under Body
    // Replacement with body mods, so a Skin list repeated Body's. Installed mods keep their part, as for FaceParts.
    internal const ModCategory BodyParts = ModCategory.Body | ModCategory.Skin;
    internal const ModCategory Companions = ModCategory.Mounts | ModCategory.Minions;

    private static readonly Regex FaceNumber = new(@"face[ _]?\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A mod named as a whole-face replacement ("... Sculpt", "face 3"). Penumbra names a face model and a face texture
    // the same way, so installed and XMA mods are both judged by their name.
    internal static bool IsFaceSculpt(string text)
        => ContainsAny(text, "sculpt", "face shape", "face type") || FaceNumber.IsMatch(text);

    // The parts of a site's face, gear and body mods, placed by the words of their name and affected items with the rules
    // installed mods use, so every site's cards land on the same lists (XmaSearch.Parts, GlamourDresserIndex). A sculpt
    // reshapes every face part; any other face mod is the feature it names, else HeadDetails.
    internal static ModCategory FaceModParts(string text)
    {
        if (IsFaceSculpt(text))
            return ModCategory.Face | ModCategory.Nose | ModCategory.Lips | ModCategory.Cheeks | ModCategory.Chin | ModCategory.HeadDetails;
        var face = Classify(text, string.Empty);
        return face is ModCategory.Eyebrows or ModCategory.Eyes or ModCategory.Nose or ModCategory.Lips or ModCategory.Ears
            or ModCategory.Cheeks or ModCategory.Chin or ModCategory.Skin ? face : ModCategory.HeadDetails;
    }

    internal static ModCategory GearModParts(string text)
    {
        if (ContainsAny(text, "piercing"))
            return ModCategory.Piercings;
        var gear = Classify(text, string.Empty);
        return gear.HasFlag(ModCategory.Clothing) ? gear : ModCategory.Clothing;
    }

    internal static ModCategory BodyModParts(string text)
        => ContainsAny(text, "skin", "texture", "scales") ? ModCategory.Skin : ModCategory.Body;

    public static uint? EquipmentItemId(object? identifiedObject)
    {
        // Penumbra's public changed-item IPC erases EquipItem's type. Read its public item ID only.
        if (identifiedObject is null)
            return null;
        var type = identifiedObject.GetType();
        if (type.FullName == "Lumina.Excel.Sheets.Item")
            return type.GetProperty("RowId")?.GetValue(identifiedObject) is uint rowId && rowId > 0 ? rowId : null;
        if (type.FullName != "Penumbra.GameData.Structs.EquipItem")
            return null;
        var item = type.GetProperty("ItemId")?.GetValue(identifiedObject);
        return item?.GetType().GetField("Id")?.GetValue(item) is uint id && id > 0 ? id : null;
    }

    // The Emote sheet row Penumbra names for a changed item (it identifies an emote's animation files by name), else null.
    public static uint? EmoteId(object? identifiedObject)
    {
        var type = identifiedObject?.GetType();
        return type?.FullName == "Lumina.Excel.Sheets.Emote" && type.GetProperty("RowId")?.GetValue(identifiedObject) is uint rowId && rowId > 0
            ? rowId : null;
    }

    public static ModCategory Classify(string affectedItem, object? identifiedObject)
        => Classify(affectedItem, identifiedObject?.GetType().ToString() ?? string.Empty);

    private static ModCategory Classify(string affectedItem, string identifiedType)
    {
        // Penumbra's IPC erases these value types, so they are matched by type name until it exposes ChangedItemType in bulk.
        var item = affectedItem.Replace('\\', '/');
        if (ContainsAny(identifiedType, "Lumina.Excel.Sheets.Emote"))
            return ModCategory.Emotes;
        if (ContainsAny(identifiedType, "Lumina.Excel.Sheets.Action"))
            return ModCategory.Other;
        if (ContainsAny(item, "tattoo", "body paint", "bodypaint"))
            return ModCategory.Tattoos;
        if (ContainsAny(item, "piercing"))
            return ModCategory.Piercings;

        var equipment = ClassifyEquipment(item);
        if (equipment != ModCategory.None)
            return equipment;
        if (ContainsAny(identifiedType, "EquipItem", "Lumina.Excel.Sheets.Item") ||
            ContainsAny(item, "/equipment/", "/weapon/", "equipment", "weapon", "armor", "clothing"))
            return ModCategory.Clothing;

        if (ContainsAny(item, "/hair/", "hairstyle", "hair"))
            return ModCategory.Hair;
        if (ContainsAny(item, "eyebrow", "brow"))
            return ModCategory.Eyebrows;
        if (ContainsAny(item, "iris", "eyelash", "lash", "eye"))
            return ModCategory.Eyes;
        if (ContainsAny(item, "nose"))
            return ModCategory.Nose;
        if (ContainsAny(item, "lip", "mouth"))
            return ModCategory.Lips;
        if (ContainsAny(item, "/zear/", "ear", "horn"))
            return ModCategory.Ears;
        if (ContainsAny(item, "cheek"))
            return ModCategory.Cheeks;
        if (ContainsAny(item, "chin", "jaw"))
            return ModCategory.Chin;
        if (ContainsAny(item, "/face/", "face paint", "facepaint", "makeup", "face"))
            return ModCategory.HeadDetails;
        if (ContainsAny(item, "skin"))
            return ModCategory.Skin;
        if (ContainsAny(item, "/body/", "body", "bust", "muscle", "scaler"))
            return item.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) ? ModCategory.Skin : ModCategory.Body;

        return identifiedType.Contains("CustomizeIndex", StringComparison.Ordinal)
            ? ModCategory.HeadDetails
            : ModCategory.None;
    }

    // Penumbra's changed item for animation files it ties to no emote or action, such as idle poses and movement: a count
    // named for the file type (ObjectIdentification.IdentifyParsed).
    public const string AnimationItem = "Animation";

    // Penumbra's changed item for effect files (under vfx/), a count like AnimationItem.
    public const string EffectItem = "Vfx";

    // animates: Penumbra lists AnimationItem for the mod.
    public static ModCategory ClassifyMod(string name, string directory, ModCategory categories, bool animates = false)
    {
        // Sorcha's own bust size and height mods belong to their sliders (SizeBoost), not to any part's list.
        if (SizeBoost.IsModName(name))
            return ModCategory.None;
        // An identified mount or minion model is stronger evidence than words like "hair" in its name.
        if ((categories & Companions) != 0)
            return categories & Companions;
        var identity = $"{name} {directory}";
        // A mod whose files replace an emote's animation is an Emotes mod whatever else it names: the studio can play it.
        if ((categories & ModCategory.Emotes) != 0)
            return ModCategory.Emotes;
        // An idle pose mod changes only animations Penumbra names no emote for. It goes with the emotes, as XMA's Animation
        // type does, so its preview plays the pose (SorchaWindow.Emotes.cs); skill and movement animations stay in Other.
        if (animates && categories == ModCategory.None
            && !ContainsAny(identity, "skill", "ability", "abilities", "movement", "teleport", "transformation"))
            return ModCategory.Emotes;
        // "Belly Dance Outfit", "New Heights Boots" and "Shark Jaw Mask" are clothes: these words say what a mod is only when
        // it changes no gear.
        var clothing = (categories & ModCategory.Clothing) != 0;
        if (ContainsAny(identity, "skill", "ability", "abilities", "animation", "emote", "idle pose", "movement pack", "teleport", "transformation")
            || !clothing && ContainsAny(identity, "dance"))
            return ModCategory.Other;
        if (ContainsAny(identity, "tattoo", "body paint", "bodypaint", "black battel"))
            return ModCategory.Tattoos;
        if (ContainsAny(identity, "piercing"))
            return ModCategory.Piercings;
        // A body mod also replaces the smallclothes models made for it, which Penumbra lists as gear, so it would show
        // under Clothes too. Only the body itself counts: its title starts with the body's name and it changes body
        // files; outfits made for a body name it later ("Sloppy Fiend- Rue SML") or change no body file.
        var title = WithoutCreatorTags(name);
        if (title.StartsWith("The Body SE", StringComparison.OrdinalIgnoreCase) ||
            ((categories & BodyParts) != 0 && BodyMods.IsBodyModTitle(title)) ||
            ContainsAny(identity, "body base", "body shape") || !clothing && ContainsAny(identity, "height"))
            return ModCategory.Body;
        if (!clothing && ContainsAny(identity, "jaw"))
            return ModCategory.Chin;
        if (!clothing && IsFaceSculpt(identity))
            return categories | ModCategory.Face;
        if (categories is (ModCategory.None or ModCategory.Other) && ContainsAny(identity, "hairstyle", "jae cut", "hair"))
            return ModCategory.Hair;

        return categories == ModCategory.None ? ModCategory.Other : categories;
    }

    // Creators prefix package names with tags such as "[HS] " or "{Calibur} ".
    internal static string WithoutCreatorTags(string name)
    {
        var trimmed = name.TrimStart();
        while (trimmed.Length > 0 && trimmed[0] is '[' or '{' or '(')
        {
            var close = trimmed.IndexOf(trimmed[0] switch { '[' => ']', '{' => '}', _ => ')' });
            if (close < 0)
                break;
            trimmed = trimmed[(close + 1)..].TrimStart();
        }

        return trimmed;
    }

    // Where a mod belongs among sections of categories listed in display order: its first category, the generic
    // Clothing category only when the mod has no slot of its own, and the last section's first category when
    // nothing matches.
    public static (int Section, int Category) Locate(ModCategory categories, IReadOnlyList<IReadOnlyList<ModCategory>> sections)
    {
        (int Section, int Category)? allClothing = null;
        for (var section = 0; section < sections.Count; section++)
        {
            for (var category = 0; category < sections[section].Count; category++)
            {
                if ((categories & sections[section][category]) == 0)
                    continue;
                if (sections[section][category] != ModCategory.Clothing)
                    return (section, category);
                allClothing = (section, category);
            }
        }

        return allClothing ?? (sections.Count - 1, 0);
    }

    public static int? HairstyleValue(string affectedItem, object? identifiedObject)
    {
        // Penumbra identifies hair skeletons/physics as customization tuples too. Their IDs
        // are rig resources (e.g. 185 for a hairstyle whose selectable value is 184), not the selectable hairstyle.
        if (ContainsAny(affectedItem, "(Skeleton)", "(Physics)", "/skeleton/"))
            return null;
        try
        {
            if (identifiedObject is not null)
            {
                var type = identifiedObject.GetType();
                if (string.Equals(type.GetField("Item3")?.GetValue(identifiedObject)?.ToString(), "Hairstyle", StringComparison.Ordinal))
                {
                    var customizeValue = type.GetField("Item4")?.GetValue(identifiedObject);
                    var value = customizeValue?.GetType().GetProperty("Value")?.GetValue(customizeValue)
                        ?? customizeValue?.GetType().GetField("Value")?.GetValue(customizeValue);
                    if (value is not null)
                        return Convert.ToInt32(value);
                }
            }

            var marker = affectedItem.LastIndexOf("hair", StringComparison.OrdinalIgnoreCase);
            if (marker < 0)
                return null;

            var digits = affectedItem[(marker + 4)..]
                .SkipWhile(character => !char.IsDigit(character))
                .TakeWhile(char.IsDigit)
                .ToArray();
            return digits.Length > 0 && int.TryParse(digits, out var parsed) ? parsed : null;
        }
        catch
        {
            return null;
        }
    }

    public static string Label(ModCategory categories)
    {
        var labels = new List<string>(24);
        Add(ModCategory.Face, "Face");
        Add(ModCategory.Hair, "Hair");
        Add(ModCategory.Eyebrows, "Eyebrows");
        Add(ModCategory.Eyes, "Eyes");
        Add(ModCategory.Nose, "Nose");
        Add(ModCategory.Lips, "Lips");
        Add(ModCategory.Ears, "Ears");
        Add(ModCategory.Cheeks, "Cheeks");
        Add(ModCategory.Chin, "Chin");
        Add(ModCategory.HeadDetails, "Head details");
        Add(ModCategory.Body, "Body");
        Add(ModCategory.Skin, "Skin");
        Add(ModCategory.Clothing, "Clothing");
        Add(ModCategory.Headwear, "Headwear");
        Add(ModCategory.Chest, "Chest");
        Add(ModCategory.Hands, "Hands");
        Add(ModCategory.Legs, "Legs");
        Add(ModCategory.Feet, "Feet");
        Add(ModCategory.Accessories, "Accessories");
        Add(ModCategory.Tattoos, "Tattoos");
        Add(ModCategory.Piercings, "Piercings");
        Add(ModCategory.Emotes, "Emotes");
        Add(ModCategory.Mounts, "Mounts");
        Add(ModCategory.Minions, "Minions");
        Add(ModCategory.Poses, "Poses");
        Add(ModCategory.Other, "Other");
        return string.Join(" + ", labels);

        void Add(ModCategory category, string label)
        {
            if ((categories & category) != 0)
                labels.Add(label);
        }
    }

#if DEBUG
    public static void SelfCheck()
    {
        if (Classify("Hempen Camise", "Penumbra.GameData.Structs.EquipItem") != ModCategory.Clothing ||
            Classify("chara/equipment/e0001/model/c0101e0001_met.mdl", string.Empty) != (ModCategory.Clothing | ModCategory.Headwear) ||
            Classify("Hairstyle 1", "System.ValueTuple[Penumbra.GameData.Enums.CustomizeIndex]") != ModCategory.Hair ||
            Classify("chara/human/c0101/obj/body/b0001/texture/skin.tex", string.Empty) != ModCategory.Skin ||
            Classify("chara/human/c0101/obj/hair/h0001/model.mdl", string.Empty) != ModCategory.Hair ||
            Classify("Piercing Talon", "Lumina.Excel.Sheets.Action") != ModCategory.Other ||
            Classify("Emote: Harvest Dance", "Lumina.Excel.Sheets.Emote") != ModCategory.Emotes ||
            ClassifyMod("Hips Don't Lie (Fortnite dance)", "Hips Don't Lie", ModCategory.Emotes | ModCategory.Other) != ModCategory.Emotes ||
            ClassifyMod("Fortnite dance", "Fortnite dance", ModCategory.None) != ModCategory.Other ||
            Classify(AnimationItem, "Penumbra.GameData.Data.IdentifiedCounter") != ModCategory.None ||
            Classify(EffectItem, "Penumbra.GameData.Data.IdentifiedCounter") != ModCategory.None ||
            ClassifyMod("[Cyr] Lucia Idle", "[Cyr] Lucia Idle", ModCategory.None, animates: true) != ModCategory.Emotes ||
            ClassifyMod("Idle animation", "Idle animation", ModCategory.None, animates: true) != ModCategory.Emotes ||
            ClassifyMod("Sprint movement pack", "Sprint movement pack", ModCategory.None, animates: true) != ModCategory.Other ||
            ClassifyMod("Cookie tray idle", "Cookie tray idle", ModCategory.Clothing, animates: true) != ModCategory.Clothing ||
            ClassifyMod("Black Battel 2.0", "Black Battel", ModCategory.Skin) != ModCategory.Tattoos ||
            ClassifyMod("The Body SE-X", "The Body SE-X", ModCategory.Clothing) != ModCategory.Body ||
            ClassifyMod("[HS] The Body SE (Default)", "[HS] The Body SE (Default)", ModCategory.Skin | ModCategory.Clothing) != ModCategory.Body ||
            ClassifyMod("{Calibur} Code Heimdall For TBSE-X", "Heimdall", ModCategory.Clothing | ModCategory.Chest) != (ModCategory.Clothing | ModCategory.Chest) ||
            ClassifyMod("Jae Cut for Male Au Ra", "Jae Cut", ModCategory.None) != ModCategory.Hair ||
            ClassifyMod("JawSurgeryMod", "JawSurgeryMod", ModCategory.HeadDetails) != ModCategory.Chin ||
            ClassifyMod("Au ra height", "Au ra height", ModCategory.None) != ModCategory.Body ||
            ClassifyMod("Sorcha bust size", "Sorcha bust size", ModCategory.Body) != ModCategory.None ||
            ClassifyMod(SizeBoost.Bust.ModName, "Sorcha bust size past 100", ModCategory.Body) != ModCategory.None ||
            ClassifyMod(SizeBoost.Height.ModName, "Sorcha height over 100", ModCategory.None) != ModCategory.None ||
            ClassifyMod("Sorcha height past 100", "Sorcha height past 100", ModCategory.None) != ModCategory.None ||
            ClassifyMod("Sorcha height", "Sorcha height", ModCategory.None) != ModCategory.None ||
            ClassifyMod("Classic Paladin skill remake", "Classic Paladin skill remake", ModCategory.Clothing) != ModCategory.Other ||
            HairstyleValue("AuRa Male Hair 140", null) != 140 ||
            HairstyleValue("Customization: Au Ra Male Hair (Skeleton) 185", null) is not null ||
            HairstyleValue("Customization: Au Ra Male Hair (Physics) 185", null) is not null ||
            HairstyleValue("Customization: Au Ra Male Hair 184", null) != 184 ||
            Classify("animation.pap", string.Empty) != ModCategory.None ||
            Classify("Spring Dress", string.Empty) != ModCategory.None ||
            Classify("Pearl Gear", string.Empty) != ModCategory.None ||
            Classify("Brown Eyes", string.Empty) != ModCategory.Eyes ||
            Classify("Gold Rings", string.Empty) != (ModCategory.Clothing | ModCategory.Accessories) ||
            ClassifyMod("Dancer Outfit", "Dancer Outfit", ModCategory.Clothing) != ModCategory.Clothing ||
            ClassifyMod("Belly Dance Outfit", "Belly Dance Outfit", ModCategory.Clothing | ModCategory.Chest) != (ModCategory.Clothing | ModCategory.Chest) ||
            ClassifyMod("New Heights Boots", "New Heights Boots", ModCategory.Clothing | ModCategory.Feet) != (ModCategory.Clothing | ModCategory.Feet) ||
            ClassifyMod("Shark Jaw Mask", "Shark Jaw Mask", ModCategory.Clothing | ModCategory.Headwear) != (ModCategory.Clothing | ModCategory.Headwear) ||
            ClassifyMod("Remote Control Hair", "Remote Control Hair", ModCategory.None) != ModCategory.Hair ||
            ClassifyMod("Remnant of Sin Sculpt", "Remnant of Sin Sculpt", ModCategory.HeadDetails) != (ModCategory.HeadDetails | ModCategory.Face) ||
            ClassifyMod("Raen Face_3 Freckles", "Raen Face_3 Freckles", ModCategory.HeadDetails) != (ModCategory.HeadDetails | ModCategory.Face) ||
            ClassifyMod("Juli Freckles", "Juli Freckles", ModCategory.HeadDetails) != ModCategory.HeadDetails ||
            ClassifyMod("Sculpted Coat", "Sculpted Coat", ModCategory.Clothing | ModCategory.Chest) != (ModCategory.Clothing | ModCategory.Chest) ||
            ClassifyMod("Rue+", "Rue+", ModCategory.Body | ModCategory.Skin | ModCategory.Clothing) != ModCategory.Body ||
            ClassifyMod("[YAS] Tre 5.3.3", "Tre", ModCategory.Skin | ModCategory.Clothing | ModCategory.Legs) != ModCategory.Body ||
            ClassifyMod("Bibo+ Lingerie", "Bibo+ Lingerie", ModCategory.Clothing | ModCategory.Chest) != (ModCategory.Clothing | ModCategory.Chest) ||
            ClassifyMod("[alee] Sloppy Fiend- Rue SML", "Sloppy Fiend", ModCategory.Skin | ModCategory.Clothing) != (ModCategory.Skin | ModCategory.Clothing) ||
            ClassifyMod("[TBSE] Yuito Outfit", "Yuito Outfit", ModCategory.Body | ModCategory.Clothing) != (ModCategory.Body | ModCategory.Clothing))
            throw new InvalidOperationException("Sorcha's Penumbra catalog classifier self-check failed.");

        ModCategory[][] sections = [[ModCategory.Hair, ModCategory.Chin], [ModCategory.Clothing, ModCategory.Chest], [ModCategory.Other]];
        if (Locate(ModCategory.Chin, sections) != (0, 1) ||
            Locate(ModCategory.Clothing | ModCategory.Chest, sections) != (1, 1) ||
            Locate(ModCategory.Clothing, sections) != (1, 0) ||
            Locate(ModCategory.Other, sections) != (2, 0) ||
            Locate(ModCategory.Tattoos, sections) != (2, 0))
            throw new InvalidOperationException("Sorcha's category lookup self-check failed.");
    }
#endif

    private static ModCategory ClassifyEquipment(string item)
    {
        if (ContainsAny(item, "_met.", "_met_", "hat", "hood", "helmet", "headwear"))
            return ModCategory.Clothing | ModCategory.Headwear;
        if (ContainsAny(item, "_top.", "_top_", "shirt", "top", "jacket", "coat", "chest", "robe"))
            return ModCategory.Clothing | ModCategory.Chest;
        if (ContainsAny(item, "_glv.", "_glv_", "glove", "gauntlet"))
            return ModCategory.Clothing | ModCategory.Hands;
        if (ContainsAny(item, "_dwn.", "_dwn_", "pants", "slacks", "skirt", "trouser", "breeches", "shorts"))
            return ModCategory.Clothing | ModCategory.Legs;
        if (ContainsAny(item, "_sho.", "_sho_", "boots", "shoes", "sandals"))
            return ModCategory.Clothing | ModCategory.Feet;
        if (ContainsAny(item, "/accessory/", "_ear.", "_nek.", "_wrs.", "_rir.", "_ril.", "earring", "necklace", "bracelet", "ring", "glasses"))
            return ModCategory.Clothing | ModCategory.Accessories;

        return ModCategory.None;
    }

    internal static bool ContainsAny(string value, params string[] terms)
        => terms.Any(term => ContainsTerm(value, term));

    // Keywords that start or end with a letter must match whole words, so "Spring" is not a ring,
    // "Gear" not an ear and "Dancer" not a dance emote. A plural "s" and camelCase joins
    // ("JawSurgeryMod") still count as word ends. Path fragments such as "_met." or "/hair/"
    // have no letter at their edges and keep matching anywhere.
    private static bool ContainsTerm(string value, string term)
    {
        for (var index = value.IndexOf(term, StringComparison.OrdinalIgnoreCase);
             index >= 0;
             index = value.IndexOf(term, index + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = index + term.Length;
            if (char.IsLetter(term[^1]) && end < value.Length && value[end] is 's' or 'S' && IsWordBoundary(value, end + 1))
                end++;
            if ((!char.IsLetter(term[0]) || IsWordBoundary(value, index)) &&
                (!char.IsLetter(term[^1]) || IsWordBoundary(value, end)))
                return true;
        }

        return false;
    }

    private static bool IsWordBoundary(string value, int index)
        => index <= 0 || index >= value.Length ||
           !char.IsLetter(value[index - 1]) || !char.IsLetter(value[index]) ||
           (char.IsLower(value[index - 1]) && char.IsUpper(value[index]));
}

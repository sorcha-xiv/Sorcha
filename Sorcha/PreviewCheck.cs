using System.Text.RegularExpressions;
using Glamourer.Api.Enums;

namespace Sorcha;

internal enum PreviewProblemKind
{
    // A worn piece's flags hide the slot the mod changes (GearCover); taking that piece off shows it.
    Covered,
    // The look hides headgear and the mod changes a hat (GlamourerPreview.HeadgearShown); showing it shows the mod.
    HeadgearHidden,
    // The mod needs another mod it shows over (ModRequirements); SorchaWindow.DrawRequirement already says so.
    NeedsOtherMod,
    // The mod has models only for other bodies than the one the character's gear loads.
    OtherBody,
    // Layers above it replace everything it changes.
    HiddenByLayer,
    // No option of it replaces a gear model or material: it changes effects, a weapon's or other textures (a skill pack
    // whose gear options are off by default, say).
    NoGearFiles,
    // Its piercings are hidden under the clothes (CoveredPieces).
    PiercingCovered,
    // None of its files are on screen and nothing above explains why.
    NotDrawn,
}

// TakeOff holds the slots whose pieces hide the mod (Covered), else nothing; TakeOffName those pieces' names.
internal sealed record PreviewProblem(PreviewProblemKind Kind, string Text, IReadOnlyList<ApiEquipSlot>? TakeOff = null, string TakeOffName = "");

// What the studio knows about a previewed mod once its files are measured (PenumbraPreview.MeasureVisibleFiles).
// Gear is the model folder ("a0166") of each gear slot the preview put on; Covers the pieces worn in covering slots
// (GearCover.CoveredBy) with their flags; HeadgearHidden whether the look hides hats; Male whether the look is a man's
// and Race its Glamourer race (null and 0 when unknown); ModModels the gear .mdl game paths the mod replaces
// (ModFiles.GearModels), ChangesGearMaterials whether it replaces any gear .mtrl and OnlyTextures whether every file it
// replaces is a texture (ModFiles.OnlyTextures); LoadedPaths every game path the
// actor had loaded; HigherLayers the names of layers above it that change the same items (AppearancePlan.Conflicts);
// Companion whether it replaces a mount or minion, and Emote whether it is an Emotes mod (ModCatalog.ClassifyMod);
// PiercingCovered whether the clothes hide its piercings.
internal sealed record PreviewFacts(
    int VisibleFiles,
    bool NeedsOtherMod,
    IReadOnlyDictionary<ApiEquipSlot, string?> Gear,
    IReadOnlyDictionary<ApiEquipSlot, (string Name, ulong Flags)> Covers,
    bool HeadgearHidden,
    bool? Male,
    int Race,
    IReadOnlyCollection<string> ModModels,
    bool ChangesGearMaterials,
    bool OnlyTextures,
    IReadOnlyCollection<string> LoadedPaths,
    IReadOnlyList<string> HigherLayers,
    bool Companion = false,
    bool Emote = false,
    bool PiercingCovered = false);

// Why a previewed mod does not show, from what the game loaded: one route for the details panel
// (SorchaWindow.PreviewProblems) and /sorcha test clothes, so a case the test finds is fixed where the player sees it.
internal static partial class PreviewCheck
{
    public static PreviewProblem? Of(PreviewFacts facts)
    {
        // An emote mod shows as the animation its preview plays, which the files measured on screen never include.
        if (facts.Emote)
            return null;
        // A companion uses its own model. Gear coverage and player body checks cannot explain a missing replacement.
        if (facts.Companion)
            return facts.VisibleFiles > 0 ? null : new(PreviewProblemKind.NotDrawn,
                "No files from this mod are visible. Check which companion and options it replaces.");
        // A man never gets a women's model: the game falls back from every man's body to the men's. Said first, since
        // taking off a piece that hides such a mod would show nothing either.
        if (facts.Male == true && facts.VisibleFiles == 0 && WomenOnly(facts.ModModels) is { } women)
            return new(PreviewProblemKind.OtherBody, $"This mod has models for {women} only, so it doesn't show on your character.");
        // No gear model, material or texture: showing or uncovering a piece shows nothing either (a skill pack would
        // otherwise be offered Show headgear). A texture-only mod may still be a hidden piece's.
        var noGearFiles = facts.VisibleFiles == 0 && facts.ModModels.Count == 0 && !facts.ChangesGearMaterials;
        if (noGearFiles && !facts.OnlyTextures && !facts.NeedsOtherMod)
            return NoGearFiles;
        // A hidden slot is worth saying even when the mod's other slots show. Every piece whose flags may hide it comes
        // off at once (bracelets need both the chest's and the gloves' leave), but only while the slot's model is not on
        // the actor: a loaded model draws, whatever the flags say (GearCover).
        var hidden = facts.Gear
            .Where(gear => !IsLoaded(gear.Key, gear.Value, facts.LoadedPaths))
            .SelectMany(gear => GearCover.CoveredBy(gear.Key).Select(cover => (Slot: gear.Key, Cover: cover)))
            .Where(pair => !facts.Gear.ContainsKey(pair.Cover) && facts.Covers.TryGetValue(pair.Cover, out var piece)
                && GearCover.Hides(pair.Cover, piece.Flags, pair.Slot, facts.Race))
            .ToArray();
        if (hidden.Length > 0)
        {
            ApiEquipSlot[] covers = [.. hidden.Select(pair => pair.Cover).Distinct()];
            var names = Listed(covers.Select(cover => Unarticled(facts.Covers[cover].Name)).ToArray());
            var worn = Listed(hidden.Select(pair => GearCover.Worn(pair.Slot)).Distinct().ToArray());
            return new(PreviewProblemKind.Covered, covers.Length == 1
                ? $"Your {names} hides {worn}, so this mod doesn't show under it."
                : $"Your {names} hide {worn}, so this mod doesn't show under them.", covers, names);
        }
        if (facts.HeadgearHidden && facts.Gear.ContainsKey(ApiEquipSlot.Head))
            return new(PreviewProblemKind.HeadgearHidden, "Your look hides headgear, so this mod's hat doesn't show.");
        if (facts.PiercingCovered)
            return new(PreviewProblemKind.PiercingCovered, "Your clothes cover this mod's piercings, so they don't show.");
        if (facts.VisibleFiles > 0)
            return null;
        if (facts.NeedsOtherMod)
            return new(PreviewProblemKind.NeedsOtherMod, "This mod needs another mod to show over.");
        // The game picks each piece's model by body and falls back to another body's where it has none, so a Viera
        // woman may wear a top's men's model.
        if (OtherBody(facts.ModModels, facts.LoadedPaths) is { } other)
            return new(PreviewProblemKind.OtherBody,
                $"This mod has models for {other.Made} only, but the game draws this piece on your character with the model for {other.Loaded}, so it doesn't show.");
        if (facts.HigherLayers.Count > 0)
            return new(PreviewProblemKind.HiddenByLayer,
                $"{string.Join(", ", facts.HigherLayers)} above it in your look changes the same gear, so this mod doesn't show.");
        if (noGearFiles)
            return NoGearFiles;
        return new(PreviewProblemKind.NotDrawn, "None of this mod's files are on your character right now.");
    }

    private static readonly PreviewProblem NoGearFiles = new(PreviewProblemKind.NoGearFiles,
        "This mod changes no gear model or material, only textures or effects that aren't on your character right now.");

    // A model the mod replaces for some bodies while the actor loads the same piece for another: the mod's bodies and
    // the loaded one, for the player. Null when every loaded piece the mod has models for matches one of them.
    public static (string Made, string Loaded)? OtherBody(IReadOnlyCollection<string> modModels, IReadOnlyCollection<string> loadedPaths)
    {
        var made = modModels.Select(path => GearModel().Match(path)).Where(match => match.Success)
            .GroupBy(match => (Piece(match)), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(match => match.Groups["body"].Value).ToHashSet(), StringComparer.OrdinalIgnoreCase);
        foreach (var path in loadedPaths)
        {
            if (GearModel().Match(path) is not { Success: true } loaded || !made.TryGetValue(Piece(loaded), out var bodies)
                || bodies.Contains(loaded.Groups["body"].Value))
                continue;
            return (Listed(bodies.Order().Select(Body).ToArray()), Body(loaded.Groups["body"].Value));
        }
        return null;

        static string Piece(Match match) => $"{match.Groups["set"].Value}_{match.Groups["part"].Value}";
    }

    // Whether the actor has any body's model of the slot's piece loaded; false when the piece is unknown.
    private static bool IsLoaded(ApiEquipSlot slot, string? folder, IReadOnlyCollection<string> loadedPaths)
        => folder is { Length: > 0 } && ReshapedModels.SlotSuffix(slot) is { } suffix
            && loadedPaths.Any(path => path.Contains($"/{folder}/model/", StringComparison.OrdinalIgnoreCase)
                && path.EndsWith($"{folder}_{suffix}.mdl", StringComparison.OrdinalIgnoreCase));

    // "Emperor's New Gloves" for "The Emperor's New Gloves", read after "Your" and "the".
    private static string Unarticled(string name) => name.StartsWith("The ", StringComparison.Ordinal) ? name[4..] : name;

    // The women's bodies the mod's gear models are made for, when it has models and all of them are women's; else null.
    public static string? WomenOnly(IReadOnlyCollection<string> modModels)
    {
        var bodies = modModels.Select(path => GearModel().Match(path)).Where(match => match.Success)
            .Select(match => match.Groups["body"].Value).ToHashSet();
        return bodies.Count > 0 && bodies.All(body => int.TryParse(body[..2], out var race) && race % 2 == 0)
            ? Listed(bodies.Order().Select(Body).ToArray())
            : null;
    }

    private static string Listed(IReadOnlyList<string> names)
        => names.Count <= 1 ? string.Concat(names) : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    // "women", "Au Ra men": 0101 and 0201 are the bodies most races share, the rest one race's own.
    public static string Body(string code)
    {
        if (code == "0101")
            return "men";
        if (code == "0201")
            return "women";
        string[] races = ["Midlander", "Highlander", "Elezen", "Miqo'te", "Roegadyn", "Lalafell", "Au Ra", "Hrothgar", "Viera"];
        if (code.Length != 4 || !int.TryParse(code[..2], out var number) || number < 1 || number > 2 * races.Length)
            return $"body {code}";
        return $"{races[(number - 1) / 2]} {(number % 2 == 1 ? "men" : "women")}";
    }

    // chara/equipment/e6116/model/c0101e6116_top.mdl, chara/accessory/a0166/model/c0201a0166_ril.mdl
    [GeneratedRegex(@"^chara/(?:equipment|accessory)/(?<set>[ea]\d{4})/model/c(?<body>\d{4})\k<set>_(?<part>[a-z]+)\.mdl$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GearModel();

#if DEBUG
    public static void SelfCheck()
    {
        var none = new Dictionary<ApiEquipSlot, (string Name, ulong Flags)>();
        var cuirass = new Dictionary<ApiEquipSlot, (string Name, ulong Flags)> { [ApiEquipSlot.Body] = ("Fierce Tyrant's Cuirass", 0x2789) };
        var gauntlets = new Dictionary<ApiEquipSlot, (string Name, ulong Flags)>
        {
            [ApiEquipSlot.Body] = ("Smallclothes", 0x3F0B),
            [ApiEquipSlot.Hands] = ("Gauntlets", 0x0300_0000),
        };
        string[] bangle = ["chara/accessory/a0166/model/c0101a0166_ril.mdl"];
        PreviewFacts Facts(int files, ApiEquipSlot[] slots, IReadOnlyDictionary<ApiEquipSlot, (string, ulong)> covers, string[] models,
            string[] loaded, string[]? higher = null, bool needs = false, bool hatHidden = false, bool materials = false, bool? male = null,
            string? folder = null, int race = 0, bool textures = false)
            => new(files, needs, slots.ToDictionary(slot => slot, _ => folder), covers, hatHidden, male, race, models, materials, textures, loaded,
                higher ?? []);

        // Pocky's Aviator Jacket under the cuirass: the bangle is hidden, whatever else shows. A mod that changes the chest
        // too wears its own chest's flags on purpose.
        // The cuirass and gauntlets together come off at once.
        var both = new Dictionary<ApiEquipSlot, (string Name, ulong Flags)>(cuirass) { [ApiEquipSlot.Hands] = ("Gauntlets", 0x0300_0000) };
        if (Of(Facts(0, [ApiEquipSlot.Wrists], cuirass, bangle, [])) is not { Kind: PreviewProblemKind.Covered, TakeOff: [ApiEquipSlot.Body] } covered
            || covered.Text != "Your Fierce Tyrant's Cuirass hides bracelets, so this mod doesn't show under it."
            || Of(Facts(3, [ApiEquipSlot.Body, ApiEquipSlot.Wrists], cuirass, bangle, [])) is not null
            || Of(Facts(4, [ApiEquipSlot.Wrists], none, bangle, [])) is not null
            || Of(Facts(4, [ApiEquipSlot.RFinger], none, bangle, []) with { PiercingCovered = true }) is not { Kind: PreviewProblemKind.PiercingCovered }
            || Of(Facts(0, [ApiEquipSlot.Wrists], gauntlets, bangle, [])) is not { Kind: PreviewProblemKind.Covered, TakeOff: [ApiEquipSlot.Hands], TakeOffName: "Gauntlets" }
            || Of(Facts(0, [ApiEquipSlot.Wrists], both, bangle, [])) is not { TakeOff: [ApiEquipSlot.Body, ApiEquipSlot.Hands] } twice
            || twice.Text != "Your Fierce Tyrant's Cuirass and Gauntlets hide bracelets, so this mod doesn't show under them.")
            throw new InvalidOperationException("A worn piece that hides the previewed accessory must be named.");

        // The Rolex Submariner (the Yo-kai Watch, a0076) loaded under the Emperor's New Gloves, whose flags say they hide
        // bracelets: a loaded model draws. Not loaded, the gloves are named without their article.
        var emperor = new Dictionary<ApiEquipSlot, (string Name, ulong Flags)> { [ApiEquipSlot.Hands] = ("The Emperor's New Gloves", 0x0F00_0000) };
        string[] watch = ["chara/accessory/a0076/model/c0101a0076_wrs.mdl"];
        if (Of(Facts(13, [ApiEquipSlot.Wrists], emperor, watch, watch, folder: "a0076")) is not null
            || Of(Facts(0, [ApiEquipSlot.Wrists], emperor, watch, [], folder: "a0076")) is not { Kind: PreviewProblemKind.Covered } gloves
            || gloves.Text != "Your Emperor's New Gloves hides bracelets, so this mod doesn't show under it."
            || gloves.TakeOffName != "Emperor's New Gloves")
            throw new InvalidOperationException("A piece whose model loaded must not be called hidden.");

        // Simple (earrings for Au Ra men) under a shown hat whose flags leave out the Au Ra earring bit.
        var hood = new Dictionary<ApiEquipSlot, (string Name, ulong Flags)> { [ApiEquipSlot.Head] = ("Hood", 0x1_0000_0000_0000) };
        string[] earrings = ["chara/accessory/a0053/model/c1301a0053_ear.mdl"];
        if (Of(Facts(0, [ApiEquipSlot.Ears], hood, earrings, [], folder: "a0053", race: 6)) is not { Kind: PreviewProblemKind.Covered, TakeOff: [ApiEquipSlot.Head] }
            || Of(Facts(0, [ApiEquipSlot.Ears], hood, earrings, [], folder: "a0053", race: 8)) is { Kind: PreviewProblemKind.Covered })
            throw new InvalidOperationException("A shown hat that hides the race's earrings must be named.");

        // [Hanzo Dojo] Spiked Choker, women's models only, under the cuirass of a man: no take-off would show it.
        string[] choker = ["chara/accessory/a0117/model/c0201a0117_nek.mdl"];
        if (Of(Facts(0, [ApiEquipSlot.Neck], cuirass, choker, [], male: true)) is not { Kind: PreviewProblemKind.OtherBody, TakeOff: null } man
            || man.Text != "This mod has models for women only, so it doesn't show on your character."
            || Of(Facts(0, [ApiEquipSlot.Neck], cuirass, choker, [], male: false)) is not { Kind: PreviewProblemKind.Covered }
            || WomenOnly(["chara/equipment/e6116/model/c1401e6116_top.mdl", .. choker]) != "women and Au Ra women"
            || WomenOnly([.. choker, .. bangle]) is not null || WomenOnly([]) is not null)
            throw new InvalidOperationException("A man's look must say a women's-only mod doesn't fit before any take-off.");

        // Another piece's model, or the same body, says nothing.
        string[] womenTop = ["chara/equipment/e6116/model/c0201e6116_top.mdl"];
        if (Of(Facts(0, [ApiEquipSlot.Body], none, womenTop, ["chara/equipment/e6116/model/c1401e6116_top.mdl"])) is not { Kind: PreviewProblemKind.OtherBody } auRa
            || auRa.Text != "This mod has models for women only, but the game draws this piece on your character with the model for Au Ra women, so it doesn't show."
            || OtherBody(womenTop, ["chara/equipment/e6116/model/c0201e6116_dwn.mdl", "chara/equipment/e0001/model/c0101e0001_top.mdl"]) is not null
            || OtherBody(womenTop, ["chara/equipment/e6116/model/c0201e6116_top.mdl"]) is not null
            || OtherBody(["chara/equipment/e6116/model/c0101e6116_top.mdl", .. womenTop], ["chara/equipment/e6116/model/c1101e6116_top.mdl"])
                is not ("men and women", "Lalafell men")
            || Body("0801") != "Miqo'te women" || Body("1701") != "Viera men" || Body("9999") != "body 9999")
            throw new InvalidOperationException("A mod made for other bodies must say which.");

        var companion = Facts(0, [], none, [], []) with { Companion = true };
        if (Of(companion) is not { Kind: PreviewProblemKind.NotDrawn } || Of(companion with { VisibleFiles = 1 }) is not null)
            throw new InvalidOperationException("A missing companion replacement must not suggest changing gear.");
        // A dance mod: animations only, so no file of it is ever counted on screen.
        if (Of(Facts(0, [], none, [], []) with { Emote = true }) is not null)
            throw new InvalidOperationException("An emote mod's preview must not be called invisible.");
        if (Of(Facts(0, [ApiEquipSlot.Body], none, womenTop, [], ["Laced in Leather"])) is not { Kind: PreviewProblemKind.HiddenByLayer } hidden
            || !hidden.Text.StartsWith("Laced in Leather above it", StringComparison.Ordinal)
            || Of(Facts(0, [ApiEquipSlot.Body], none, womenTop, [], needs: true)) is not { Kind: PreviewProblemKind.NeedsOtherMod }
            || Of(Facts(0, [ApiEquipSlot.Body], none, womenTop, [])) is not { Kind: PreviewProblemKind.NotDrawn }
            // The Primal SGE: Sage weapon textures and effects only.
            || Of(Facts(0, [ApiEquipSlot.MainHand, ApiEquipSlot.Head], none, [], [])) is not { Kind: PreviewProblemKind.NoGearFiles }
            || Of(Facts(0, [ApiEquipSlot.Body], none, [], [], materials: true)) is not { Kind: PreviewProblemKind.NotDrawn })
            throw new InvalidOperationException("A previewed mod with nothing on screen must say why.");

        // shark hat (for all) on a look that hides headgear; a hat shown, or a mod without one, says nothing.
        string[] hat = ["chara/equipment/e6089/model/c0101e6089_met.mdl"];
        // The Primal SGE's Street Cap under hidden headgear: no file of it would show; a hat's recolor might.
        if (Of(Facts(0, [ApiEquipSlot.Head, ApiEquipSlot.MainHand], none, [], [], hatHidden: true)) is not { Kind: PreviewProblemKind.NoGearFiles }
            || Of(Facts(0, [ApiEquipSlot.Head], none, [], [], hatHidden: true, textures: true)) is not { Kind: PreviewProblemKind.HeadgearHidden }
            || Of(Facts(0, [ApiEquipSlot.Head], none, hat, [], hatHidden: true)) is not { Kind: PreviewProblemKind.HeadgearHidden }
            || Of(Facts(2, [ApiEquipSlot.Head], none, hat, [])) is not null
            || Of(Facts(2, [ApiEquipSlot.Body], none, womenTop, [], hatHidden: true)) is not null)
            throw new InvalidOperationException("A hat previewed on a look that hides headgear must say so.");
    }
#endif
}

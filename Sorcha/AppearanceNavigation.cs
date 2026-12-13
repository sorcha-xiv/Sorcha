using Dalamud.Interface;

namespace Sorcha;

// ShowsBareBody: the part is judged on the skin, so the studio hides the outfit there unless the player shows it
// (SorchaWindow.BareBody.cs). OnlineOnly: the part lists XIV Mod Archive's cards alone, with no Installed tab, since
// nothing it lists is a Penumbra mod.
internal sealed record AppearanceCategory(string Name, ModCategory Category, CameraFrame CameraFrame, bool ShowsBareBody = false, bool OnlineOnly = false);

// GameOptions: the section's pages hold the game's own options for their categories (Glamourer's controls, and on
// Outfit the game's gear, dyes and glasses) and list no mods; every other section lists mods and no game options.
internal sealed record AppearanceSection(string Name, FontAwesomeIcon Icon, AppearanceCategory[] Children, bool GameOptions = false);

// The studio's left-rail sections, their categories, and the camera frame each category uses.
//
// Most mod sections follow what XIV Mod Archive tells apart. Companions also has a game model picker so the player
// can see what a mod replaces. Face holds every face part (one tab per facial feature showed the same Face mods under each
// name) and Body holds shape and skin (XMA's skin mods are Body Replacement mods, so a Skin tab listed Shape's mods
// again). The game's options live in the Character section, so a mod list starts at the same height on every part.
internal static class AppearanceNavigation
{
    private static readonly AppearanceSection[] ModSections =
    [
        new("Face", FontAwesomeIcon.UserCircle, [new("Face", ModCatalog.FaceParts, CameraFrame.Face)]),
        new("Hair", FontAwesomeIcon.Cut, [new("Hair", ModCategory.Hair, CameraFrame.Face)]),
        // Body mods are mostly judged on chest details, so Body frames the upper body like Chest; a full-body fit leaves
        // them too small to read. The wheel still zooms out for height. It shows the body bare, as Character > Body
        // does, so armor does not hide the body or skin being judged.
        new("Body", FontAwesomeIcon.Male, [new("Body", ModCatalog.BodyParts, CameraFrame.UpperBody, ShowsBareBody: true)]),
        // One list for every slot: XIV Mod Archive's search cannot filter gear by slot, and slot tabs that filter only
        // installed mods are not worth their row. A gear card's hover and details name its slots (GearSlots); installed
        // mods keep their slot categories, which all include Clothing.
        new("Clothes", FontAwesomeIcon.Tshirt, [new("Clothing", ModCategory.Clothing, CameraFrame.FullBody)]),
        new("Tattoos", FontAwesomeIcon.PaintBrush, [new("Designs", ModCategory.Tattoos, CameraFrame.FullBody, ShowsBareBody: true)]),
        // Bare like Tattoos, and framed on the upper body like Body: clothes hide body piercings, and the face
        // framing leaves them below the view.
        new("Piercings", FontAwesomeIcon.Ring, [new("Sets", ModCategory.Piercings, CameraFrame.UpperBody, ShowsBareBody: true)]),
        // Animation mods that replace an emote; a previewed one plays on the character (SorchaWindow.Emotes.cs). Poses are
        // XIV Mod Archive's pose files, held on the character through Brio (SorchaWindow.Poses.cs).
        new("Emotes", FontAwesomeIcon.Music,
        [
            new("Dances and emotes", ModCategory.Emotes, CameraFrame.FullBody),
            new("Poses", ModCategory.Poses, CameraFrame.FullBody, OnlineOnly: true),
        ]),
        new("Companions", FontAwesomeIcon.Paw,
        [
            new("Mounts", ModCategory.Mounts, CameraFrame.Mount),
            new("Minions", ModCategory.Minions, CameraFrame.FullBody),
        ]),
        // Every mod the other sections do not take (ModCatalog.ClassifyMod, Locate): skill and movement animations, weapons,
        // and mods Sorcha could not sort. Named Unsorted mods rather than Other, which does not say what it holds.
        new("Unsorted mods", FontAwesomeIcon.EllipsisH, [new("Unsorted mods", ModCategory.Other, CameraFrame.FullBody)]),
    ];

    // The game's options in the character creator's order: the head's parts, then body, then the game's gear. Each page's
    // categories pick Glamourer's controls (GlamourerPreview.ControlsFor) and the gear (GlamourerPreview.HasItems).
    // The head is split into short pages of a few rows each, since one Head page stacked over twenty rows. They share the
    // face framing, so switching between them leaves the camera alone.
    private static readonly AppearanceSection CharacterSection = new("Character", FontAwesomeIcon.SlidersH,
    [
        new("Face", ModCategory.Face | ModCategory.Chin | ModCategory.Nose | ModCategory.Ears, CameraFrame.Face),
        new("Eyes", ModCategory.Eyebrows | ModCategory.Eyes, CameraFrame.Face),
        new("Mouth", ModCategory.Lips, CameraFrame.Face),
        new("Hair", ModCategory.Hair, CameraFrame.Face),
        new("Paint", ModCategory.HeadDetails, CameraFrame.Face),
        new("Body", ModCategory.Body | ModCategory.Skin, CameraFrame.UpperBody, ShowsBareBody: true),
        new("Outfit", ModCategory.Clothing | ModCategory.Other, CameraFrame.FullBody),
    ], GameOptions: true);

    // The mod sections first, so their indexes are the same in both arrays and Locate's answers index this one.
    internal static readonly AppearanceSection[] AppearanceSections = [.. ModSections, CharacterSection];

    internal static readonly int CharacterSectionIndex = AppearanceSections.Length - 1;

    // Only mod sections: a mod's card is never on a Character page.
    private static readonly ModCategory[][] SectionCategories = ModSections
        .Select(section => section.Children.Select(child => child.Category).ToArray())
        .ToArray();

    // The section and category where a mod's card is found (rule and offline check: ModCatalog.Locate).
    internal static (int Section, int Category) Locate(ModCategory categories)
        => ModCatalog.Locate(categories, SectionCategories);
}

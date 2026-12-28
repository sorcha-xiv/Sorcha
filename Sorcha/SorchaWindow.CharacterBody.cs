using Dalamud.Bindings.ImGui;
using Glamourer.Api.Enums;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Which body mod the character uses, read from the actor's gender and the body mods on for it: a bundle's version named
// for it is the one a click installs (BodyMods.FittingVersion) and its row says it fits, the online body filter starts on
// it, and Fit to my body fits onto it. Only a mod that replaces the body itself counts (ReplacesBody), since skins and
// outfits are named for a body too. With several on, it is the one whose models Penumbra serves the character
// (BodyMods.Shown). When that leaves the body open, nothing can be fitted, and the card of clothes or body piercings says why.
// Current look lists the body when it is on in the Penumbra collection rather than in the look (SorchaWindow.LayerRows.cs).
internal sealed partial class SorchaWindow
{
    // How often an unsettled body is read again: Sorcha is not told when the actor gets its collection, or another one.
    private const ulong UnsettledBodyFrames = 60;

    // Label: the body (a BodyMods label), empty when none is on or several share the character. Mods: the mods it was read
    // from. InCollection: those of them that are no layer of the look, on in the actor's Penumbra collection.
    private sealed record CharacterBody(string Label, ModChoice[] Mods, ModChoice[] InCollection)
    {
        // Why a mod cannot be fitted while Label is empty, for its card.
        public string Problem { get; } = Label.Length > 0 ? string.Empty
            : Mods.Length == 0 ? "Cannot fit this: Sorcha finds no body mod on your character."
            : $"Cannot fit this with several bodies on: {string.Join(", ", Mods.Select(mod => mod.Name))}.";
    }

    private CharacterBody? characterBody;
    // What the last detection read, so Penumbra is asked again only when the mods, their settings, the layers or the gender change.
    private (object? Mods, int Settings, object? Layers, string Gender) characterBodyReadFrom;
    private ulong characterBodyFrame;

    private string CharacterBodyMod => CurrentBody.Label;

    private CharacterBody CurrentBody
    {
        get
        {
            var gender = glamourer.Identity is { } identity ? OnlineCatalog.BodyFor(identity.Gender) : string.Empty;
            var from = ((object?)preview.Mods, preview.SettingsVersion, (object?)preview.ActiveLayers, gender);
            var frame = pluginInterface.UiBuilder.FrameCount;
            if (characterBody is null || from != characterBodyReadFrom || characterBody.Label.Length == 0 && frame >= characterBodyFrame + UnsettledBodyFrames)
            {
                characterBodyReadFrom = from;
                characterBodyFrame = frame;
                characterBody = SlowStep.Measure(log, "studio.body", () => ReadCharacterBody(gender));
            }
            return characterBody;
        }
    }

    // The actor changes with each session.
    private void ForgetCharacterBody() => characterBody = null;

    private CharacterBody ReadCharacterBody(string gender)
    {
        ModChoice[] mods = [.. preview.Mods.Where(mod => IsBodyMod(mod) && BodyMods.IsBodyModName(mod.Name) && preview.ReplacesBody(mod) && IsOnForActor(mod))];
        var found = BodyMods.Among(mods.Select(mod => mod.Name), gender);
        if (found.Length > 1 && ShownBody(mods, found) is { } shown)
        {
            mods = [.. mods.Where(mod => shown.Name.IsMatch(mod.Name))];
            found = [shown];
        }
        ModChoice[] read = [.. mods.Where(mod => found.Any(body => body.Name.IsMatch(mod.Name)))];
        return new(BodyMods.Detect(mods.Select(mod => mod.Name), gender), read, [.. read.Where(mod => !IsPreviewed(mod))]);
    }

    private BodyMods.BodyMod? ShownBody(ModChoice[] mods, BodyMods.BodyMod[] bodies)
        => BodyMods.Shown([.. mods.SelectMany(mod => preview.FolderOf(mod.Directory) is { } folder
            ? bodies.Where(body => body.Name.IsMatch(mod.Name)).Select(body => (body, folder, preview.GearModelsOf(mod))) : [])],
            path => preview.ServedTo(brio.Actor, path));

    // Through a studio or worn layer, else in the actor's own Penumbra collection (body mods usually stay on there).
    private bool IsOnForActor(ModChoice mod)
        => preview.ActiveLayers.FirstOrDefault(layer => IsSelectedMod(layer.ModDirectory, mod.Directory)) is { } layer
            ? layer.Enabled : preview.IsEnabledFor(brio.Actor, mod.Directory);

    // Whether a mod is made per body, with a model to fit (a recolor has none): clothing on the chest or legs, or piercings
    // through the body's skin.
    private bool IsMadePerBody(ModChoice mod)
        => !RequirementOf(mod).NeedsBase && (IsBodyPiercingMod(mod)
            || (mod.Categories & ClothingParts) != 0 && modEquipment.Any(item => item.Slot is ApiEquipSlot.Body or ApiEquipSlot.Legs));

    // On the card of such a mod, in place of the Fit to switch, why there is none. With no body mod at all it is a warning only
    // when Sorcha Refit runs, since a player without it may well wear the game's own body.
    private void DrawUnsettledBody(ModChoice mod)
    {
        if (CurrentBody is not { Problem.Length: > 0 } body || !IsMadePerBody(mod))
            return;
        ImGui.Spacing();
        if (body.Mods.Length == 0 && proteusRefit.Check(pluginInterface.UiBuilder.FrameCount) != ProteusRefit.Status.Ready)
            WrappedText(Muted, "No body mod found on your character");
        else
            WrappedText(Warning, body.Problem);
    }
}

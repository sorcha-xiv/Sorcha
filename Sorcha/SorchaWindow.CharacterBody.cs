using Dalamud.Bindings.ImGui;
using Glamourer.Api.Enums;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Which body mod the character uses, read from the actor's gender and the body mods on for it: a bundle's version named
// for it is the one a click installs (BodyMods.FittingVersion) and its row says it fits, the online body filter starts on
// it, and Fit to my body fits onto it. Only a mod that replaces the body itself counts (ReplacesBody), since skins and
// outfits are named for a body too. When that leaves the body open, nothing can be fitted, and the card of clothes or
// body piercings says why.
internal sealed partial class SorchaWindow
{
    // How often an unsettled body is read again: turning a body mod on or off in Penumbra changes nothing Sorcha keeps.
    private const ulong UnsettledBodyFrames = 60;

    // Label: the body (a BodyMods label), empty when none is on or several are. Mods: the names of the mods it was read from.
    private sealed record CharacterBody(string Label, string[] Mods)
    {
        // Why a mod cannot be fitted while Label is empty, for its card.
        public string Problem { get; } = Label.Length > 0 ? string.Empty
            : Mods.Length == 0 ? "Cannot fit this: Sorcha finds no body mod on your character."
            : $"Cannot fit this with several bodies on: {string.Join(", ", Mods)}.";
    }

    private CharacterBody? characterBody;
    // What the last detection read, so Penumbra is asked again only when the mods, layers or gender change.
    private (object? Mods, object? Layers, string Gender) characterBodyReadFrom;
    private ulong characterBodyFrame;

    private string CharacterBodyMod => CurrentBody.Label;

    private CharacterBody CurrentBody
    {
        get
        {
            var gender = glamourer.Identity is { } identity ? OnlineCatalog.BodyFor(identity.Gender) : string.Empty;
            var from = ((object?)preview.Mods, (object?)preview.ActiveLayers, gender);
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
        string[] names = [.. preview.Mods.Where(mod => IsBodyMod(mod) && BodyMods.IsBodyModName(mod.Name) && preview.ReplacesBody(mod) && IsOnForActor(mod)).Select(mod => mod.Name)];
        var found = BodyMods.Among(names, gender);
        return new(BodyMods.Detect(names, gender), [.. names.Where(name => found.Any(body => body.Name.IsMatch(name)))]);
    }

    // Through a studio or worn layer, else in the actor's own Penumbra collection (body mods usually stay on there).
    private bool IsOnForActor(ModChoice mod)
        => preview.ActiveLayers.FirstOrDefault(layer => IsSelectedMod(layer.ModDirectory, mod.Directory)) is { } layer
            ? layer.Enabled : preview.IsEnabledFor(brio.Actor, mod.Directory);

    // Whether a mod is made per body, with a model to fit (a recolor has none): clothing on the chest or legs, or piercings
    // through the body's skin.
    private bool IsMadePerBody(ModChoice mod)
        => !RequirementOf(mod).NeedsBase && (IsBodyPiercingMod(mod)
            || (mod.Categories & ClothingParts) != 0 && modEquipment.Any(item => item.Slot is ApiEquipSlot.Body or ApiEquipSlot.Legs));

    // On the card of such a mod, in place of the Fit to switch, why there is none. A character with no body mod at all is told only
    // when Sorcha Refit runs, since a player without it may well wear the game's own body.
    private void DrawUnsettledBody(ModChoice mod)
    {
        if (CurrentBody is not { Problem.Length: > 0 } body || !IsMadePerBody(mod)
            || body.Mods.Length == 0 && proteusRefit.Check(pluginInterface.UiBuilder.FrameCount) != ProteusRefit.Status.Ready)
            return;
        ImGui.Spacing();
        WrappedText(Warning, body.Problem);
    }
}

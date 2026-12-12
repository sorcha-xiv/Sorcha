using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// Emotes made for two, such as couple dances (XMA 43160): nothing in a mod says it is one, so every previewed emote
// mod offers "Add partner" in its details. The partner is a Brio clone of the player (BrioPreview.Partner.cs) on the
// studio actor's spot and facing, given the mod's animations through a temporary collection of its own
// (PenumbraPreview.Partner.cs), dressed by Glamourer as the other gender of its race (GlamourerPreview.Partner.cs), and
// started on the emote in the same frame as the actor. What the partner plays, from which mod and with which options,
// is the player's choice (SorchaWindow.PartnerChoices.cs): couple mods give each gender its own part of one emote
// (/tdance in XMA 43160), give each partner an emote of its own, split the two parts into two mods (a bundle's "Bottom"
// and "Top" mods), or put each part in an option of one group (XMA 90691). It leaves with the actor's mod, the Emotes
// part or the session (RestoreAppearance).
// What the partner looks like is the player's choice too ("Partner looks like"): the other gender of the actor, a copy of
// the actor's look with its mods, or a copy of the character the player targeted when the studio opened, a sync pair's
// mods included (PartnerLook), or a saved look that kept its files (PartnerLook.Saved): the player's own looks that kept them,
// and copies saved as partner looks, for a friend who is offline. The target is copied at the open, before the
// studio enters GPose, while it is the world's own character; a copy of the actor is taken at each Add partner, so it
// follows the studio's previews. A copy of the
// actor's gender plays the other gender's part of the mod (AnimationLayout.OtherGendersPart): with its own gender's part
// it would dance the actor's moves on the actor's spot, hidden inside the actor. Once it dances, it is scaled to the
// actor's height unless the player picked its own (SorchaWindow.PartnerHeight.cs).
// The partner shows or hides its outfit with the actor (WantsBareBody, the part's shirt icon), through the same invisible
// gear; a click while it dances changes only its gear, so the emote goes on.
// A couple pose brings the same partner in the same looks (SorchaWindow.Poses.cs): its collection holds only the copied
// look's files (PenumbraPreview.DressPosePartner), and once dressed it holds its pose file beside the actor instead of
// dancing. It leaves with the actor's pose.
// Penumbra's redraw comes before Glamourer's change: Glamourer locks a state with its own key while a redraw it asked
// for is pending and unlocks it when a model is created under that identity, so a partner reverted just before Brio
// deleted it leaves its Brio name locked (InvalidKey for the next partner in that slot). The redraw under the
// partner's own name clears that before Glamourer is asked.
internal sealed partial class SorchaWindow
{
    private enum PartnerStage
    {
        None,
        // Penumbra's redraw with the mod's animations; Glamourer dresses the partner once it is drawn.
        Redrawing,
        // Glamourer's redraw as the other gender; both start the emote, or the partner takes its pose, once it is drawn.
        Dressing,
        // In its emote or pose.
        Dancing,
    }

    private enum PartnerLookChoice
    {
        OtherGender,
        Actor,
        Target,
        // The saved look partnerSavedLookId.
        Saved,
    }

    // A redraw starts a few frames after the request; each stage waits for the partner's model, at most
    // PartnerDrawLimitFrames, then goes on.
    private const ulong PartnerRedrawStartFrames = 10;
    private const ulong PartnerDrawLimitFrames = 180;

    // The actor's emote mod whose partner is on stage, and the mod the partner's animations came from; null without one.
    private string? partnerMod;
    private string? partnerSource;
    // The pose card (OnlineMod.Key) whose partner is on stage; null without one. A partner is an emote's or a pose's.
    private string? partnerPose;
    private PartnerStage partnerStage;
    private ulong partnerStageFrame;
    private PartnerLookChoice partnerLookChoice;
    private string? partnerSavedLookId;
    // The player's target when the studio opened, copied then; null without one or when it could not be read.
    private PartnerLook? targetLook;
    // The copied look the partner on stage wears; null for the other gender.
    private PartnerLook? partnerLook;
    // The saved partner look the partner on stage wears, which takes its picture from it (AdvancePartnerLookPicture).
    private string? partnerPictureLookId;
    // The look the partner wears with its outfit, once Glamourer dressed it, and whether its outfit is hidden now.
    private JObject? partnerState;
    private bool partnerBare;

    private bool HasPartnerFor(ModChoice mod) => partnerMod is { } directory && IsSelectedMod(directory, mod.Directory);

    // A session starts with no partner and no picks; the last session's partner left with it (RestoreAppearance).
    private void ResetPartner()
    {
        partnerMod = null;
        partnerSource = null;
        partnerPose = null;
        partnerStage = PartnerStage.None;
        partnerLookChoice = PartnerLookChoice.OtherGender;
        partnerSavedLookId = null;
        partnerOwnHeight = false;
        partnerLook = null;
        partnerPictureLookId = null;
        partnerState = null;
        targetLook = null;
        targetSavedLookId = null;
        ResetPartnerChoices();
    }

    // At the studio's open: a copy of the player character the player targets, if any.
    private void CopyTargetLook()
        => targetLook = objectTable.LocalPlayer is { } player && player.TargetObject is IPlayerCharacter target && target.Address != player.Address
            ? SlowStep.Measure(log, "Copy the target's look", () => CopyLook(target, target.Name.TextValue))
            : null;

    private PartnerLook? CopyLook(IGameObject character, string name)
        => glamourer.CopyState(character.ObjectIndex) is { } state && preview.CopyCharacter(character.ObjectIndex) is { } copied
            ? new PartnerLook(name, state, copied.Files, copied.Meta)
            : null;

    private bool AddPartner(ModChoice mod)
    {
        RemovePartner();
        if (playingEmote is null)
        {
            SetAction("Preview the emote before adding a partner.", false);
            return false;
        }
        var source = PartnerSourceMod(mod);
        if (!BringPartner((index, look, sameGender) => preview.DressPartner(index, source, PartnerOptions(source), look, sameGender) == 0
                ? "Penumbra could not give the partner the mod's animations."
                : null))
            return false;
        partnerMod = mod.Directory;
        partnerSource = source.Directory;
        PlaceEmotePartner(mod.Directory);
        return true;
    }

    // Spawns a partner in the look the player picked and has dress give it its collection (dress: the partner's object
    // index, the copied look or null for the other gender, and whether that look has the actor's gender; returns why it
    // failed, or null), then lets KeepPartner take it through its redraws. False, with the reason shown, when it failed.
    private bool BringPartner(Func<int, PartnerLook?, bool, string?> dress)
    {
        if (brio.Actor is not { } actor)
        {
            SetAction("The studio has no character to add a partner to.", false);
            return false;
        }
        var savedRecipe = partnerLookChoice == PartnerLookChoice.Saved
            ? recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == partnerSavedLookId)
            : null;
        var saved = savedRecipe is not null ? PartnerLook.Saved(savedRecipe) : null;
        var look = partnerLookChoice switch
        {
            PartnerLookChoice.Actor => CopyLook(actor, "You"),
            PartnerLookChoice.Target => targetLook,
            PartnerLookChoice.Saved => saved?.Look,
            _ => null,
        };
        if (partnerLookChoice != PartnerLookChoice.OtherGender && look is null)
        {
            SetAction(partnerLookChoice == PartnerLookChoice.Saved ? "That saved look is gone." : "Sorcha could not copy that look.", false);
            return false;
        }
        if (brio.SpawnPartner() is not { } partner)
        {
            SetAction("Brio could not add a partner.", false);
            return false;
        }
        var index = (int)partner.ObjectIndex;
        var sameGender = look?.Gender is { } gender && gender == glamourer.ValueOf((int)actor.ObjectIndex, "Gender");
        var refusal = !preview.DetachPartner(index) ? "Penumbra could not tell the partner from your character." : dress(index, look, sameGender);
        if (refusal is not null)
        {
            RemovePartner();
            SetAction(refusal, false);
            return false;
        }
        partnerLook = look;
        partnerPictureLookId = savedRecipe is { PartnerOnly: true } ? savedRecipe.Id : null;
        EnterPartnerStage(PartnerStage.Redrawing);
        if (saved is { Missing: > 0 } partial)
            SetAction($"{partial.Missing} of {partial.Look.Name}'s files are gone from disk; the partner wears the game's own there.", false);
        else if (savedRecipe is not null && PartnerLook.LacksBody(savedRecipe))
            SetAction($"{savedRecipe.Name} was kept without the body under its outfit, so the partner shows the game's own there. Edit it and save it again.", false);
        return true;
    }

    // True when no partner is left: its collection deleted, its look reverted and the actor despawned.
    private bool RemovePartner()
    {
        partnerMod = null;
        partnerSource = null;
        partnerPose = null;
        partnerStage = PartnerStage.None;
        partnerLook = null;
        partnerPictureLookId = null;
        partnerState = null;
        var reverted = brio.Partner is not { } partner || glamourer.RevertPartner((int)partner.ObjectIndex);
        var released = preview.ReleasePartner();
        var despawned = brio.DespawnPartner();
        return reverted && released && despawned;
    }

    // Each studio frame: the partner leaves with its mod's emote or the actor's pose, stays on its spot beside the actor,
    // and goes through its stages.
    private void KeepPartner()
    {
        if (partnerMod is null && partnerPose is null)
            return;
        var wanted = partnerPose is { } pose ? ActorHoldsPose(pose)
            : playingEmote is { } playing && IsSelectedMod(playing.ModDirectory, partnerMod!);
        if (brio.Partner is not { } partner || !wanted)
        {
            // An emote played again waits for its preview's redraw, and its partner waits with it.
            if (partnerPose is not null || pendingEmote is null || !IsSelectedMod(pendingEmote.Mod.Directory, partnerMod!))
                RemovePartner();
            return;
        }
        brio.KeepPartnerWithActor();
        // A pose lives on the model's skeleton, so a redraw after it landed leaves the partner standing on its frozen idle
        // frame. Brio's despawn of the partner this one replaced ends, up to about 3 s later, with a Penumbra redraw of
        // whatever then holds that object slot, and a new look's partner takes the same slot. Its model going undrawn
        // sends it back to wait for the new model and take its pose again. An emote's timeline is the character's and
        // survives a redraw.
        if (partnerStage == PartnerStage.Dancing && partnerPose is not null && !brio.IsPartnerDrawn())
        {
            Trace("partner.redrawn", true, "A redraw rebuilt the posed partner's model; it takes its pose again once drawn.");
            EnterPartnerStage(PartnerStage.Dressing);
            return;
        }
        if (partnerStage == PartnerStage.Dancing)
        {
            if (partnerBare != WantsBareBody && !WearPartnerState((int)partner.ObjectIndex))
                SetAction("Glamourer could not change the partner's clothes.", false);
            return;
        }
        var waited = pluginInterface.UiBuilder.FrameCount - partnerStageFrame;
        if (waited < PartnerRedrawStartFrames || waited < PartnerDrawLimitFrames && !brio.IsPartnerDrawn())
            return;
        if (partnerStage == PartnerStage.Redrawing)
        {
            partnerState = partnerLook is { } look ? look.State
                : brio.Actor is { } actor ? glamourer.OtherGenderOf((int)actor.ObjectIndex)
                : null;
            if (!WearPartnerState((int)partner.ObjectIndex))
            {
                RemovePartner();
                SetAction("Glamourer could not dress the partner.", false);
                return;
            }
            EnterPartnerStage(PartnerStage.Dressing);
            return;
        }
        MeasurePartnerHeight();
        var started = partnerPose is not null ? PosePartnerNow()
            : playingEmote is { } play && brio.PlayEmoteTogether(play.Emote, PartnerMotion(play.ModDirectory, play.Emote));
        if (started)
        {
            // From here partnerStageFrame is when it started, so its picture waits for it to settle.
            EnterPartnerStage(PartnerStage.Dancing);
            var scale = PartnerScale();
            brio.ScalePartner(scale);
            Trace(partnerPose is null ? "partner.dancing" : "partner.posed", true,
                $"Partner looks like {partnerLookChoice}: actor model c{brio.ActorRaceSexId():D4}, partner c{brio.PartnerRaceSexId():D4} at scale {scale:F3}.");
        }
    }

    // Puts partnerState on the partner, its outfit hidden while the actor's is. The wish is recorded even on a refusal, so
    // a refused change is not asked again every frame.
    private bool WearPartnerState(int partnerIndex)
    {
        partnerBare = WantsBareBody;
        return partnerState is { } state && glamourer.WearOnPartner(partnerIndex, partnerBare ? glamourer.Unclothed(state) : state);
    }

    private void EnterPartnerStage(PartnerStage stage)
    {
        partnerStage = stage;
        partnerStageFrame = pluginInterface.UiBuilder.FrameCount;
    }

    // Plays a mod's emote on the actor, and the partner's on the partner when it dances, in the same frame.
    private bool PlayWithPartner(EmoteMotion emote, string modDirectory)
        => partnerStage == PartnerStage.Dancing && brio.Partner is not null
            ? brio.PlayEmoteTogether(emote, PartnerMotion(modDirectory, emote))
            : brio.PlayEmote(emote);
}

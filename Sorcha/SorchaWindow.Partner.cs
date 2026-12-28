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
// A pose brings partners the same way, up to BrioPreview.MaxPartners for a group (SorchaWindow.Poses.cs,
// SorchaWindow.PoseCast.cs): each has its own collection holding only its copied look's files
// (PenumbraPreview.DressPosePartner), its own look, and once dressed holds its own pose file beside the actor instead of
// dancing. They leave with the actor's pose. Each partner goes through its stages on its own (AdvancePartner).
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
        // A saved look, by its id.
        Saved,
    }

    // One partner on stage, from Brio's spawn to its removal: its game object and object index (kept, since the object may
    // be gone when it is removed), the look it was brought in, where it is in its redraws, and for a pose the pose it holds.
    private sealed class CastPartner(IGameObject character, PartnerLookChoice lookChoice, string? savedLookId)
    {
        public IGameObject Character { get; } = character;
        public int ObjectIndex { get; } = character.ObjectIndex;
        public PartnerLookChoice LookChoice { get; } = lookChoice;
        public string? SavedLookId { get; } = savedLookId;
        public PartnerStage Stage = PartnerStage.Redrawing;
        public ulong StageFrame;
        // The copied look it wears; null for the other gender.
        public PartnerLook? Look;
        // The saved partner look it wears, which takes its picture from it (AdvancePartnerLookPicture).
        public string? PictureLookId;
        // The look it wears with its outfit, once Glamourer dressed it, and whether its outfit is hidden now.
        public JObject? State;
        public bool Bare;
        // A pose partner's pose in the held pack: null until it is first posed (PosePartnerNow picks the file its name
        // suits), then kept; PosePicked once the player gave it one.
        public int? PoseIndex;
        public bool PosePicked;
        // The number its pose placement is saved under (PosePlacementKey): the lowest free one as it comes, kept when a
        // partner before it leaves, so it never takes that one's spot.
        public int PlacementNumber = 1;
        // Its model scale for the actor's height, measured once as it starts (MeasurePartnerHeight).
        public float SameHeight = 1f;
    }

    // A redraw starts a few frames after the request; each stage waits for the partner's model, at most
    // PartnerDrawLimitFrames, then goes on.
    private const ulong PartnerRedrawStartFrames = 10;
    private const ulong PartnerDrawLimitFrames = 180;

    // The actor's emote mod whose partner is on stage, and the mod the partner's animations came from; null without one.
    private string? partnerMod;
    private string? partnerSource;
    // The pose card (OnlineMod.Key) whose partners are on stage; null without one. Partners are an emote's or a pose's.
    private string? partnerPose;
    // The partners on stage in the order they came: an emote's one, or a pose's group. Their number is their place here.
    private readonly List<CastPartner> cast = [];
    // The look the next partner comes in (Partner looks like); a partner keeps the look it came in.
    private PartnerLookChoice partnerLookChoice;
    private string? partnerSavedLookId;
    // The player's target when the studio opened, copied then; null without one or when it could not be read.
    private PartnerLook? targetLook;

    // An emote's partner, and the first of a pose's.
    private CastPartner? FirstPartner => cast.Count > 0 ? cast[0] : null;

    private bool HasPartnerFor(ModChoice mod) => partnerMod is { } directory && IsSelectedMod(directory, mod.Directory);

    // A session starts with no partner and no picks; the last session's partners left with it (RestoreAppearance).
    private void ResetPartner()
    {
        partnerMod = null;
        partnerSource = null;
        partnerPose = null;
        cast.Clear();
        selectedCast = -1;
        partnerLookChoice = PartnerLookChoice.OtherGender;
        partnerSavedLookId = null;
        partnerOwnHeight = false;
        targetLook = null;
        placementScope = PlacementScope.Partner;
        draggedPlacement = null;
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

    // An emote's one partner, in the look picked under Partner looks like.
    private bool AddPartner(ModChoice mod)
    {
        RemovePartners();
        if (playingEmote is null)
        {
            SetAction("Preview the emote before adding a partner.", false);
            return false;
        }
        var source = PartnerSourceMod(mod);
        if (BringPartner(partnerLookChoice, partnerSavedLookId, 0, (index, look, sameGender) => preview.DressPartner(index, source, PartnerOptions(source), look, sameGender) == 0
                ? "Penumbra could not give the partner the mod's animations."
                : null) is null)
            return false;
        partnerMod = mod.Directory;
        partnerSource = source.Directory;
        PlaceEmotePartner(mod.Directory);
        return true;
    }

    // Spawns a partner in a look (choice, and the saved look's id for Saved), puts it at position at among the cast, and
    // has dress give it its collection (dress: the partner's object index, the copied look or null for the other gender,
    // and whether that look has the actor's gender; returns why it failed, or null). KeepPartner then takes it through its
    // redraws. Null, with the reason shown, when it failed.
    private CastPartner? BringPartner(PartnerLookChoice choice, string? savedLookId, int at, Func<int, PartnerLook?, bool, string?> dress)
    {
        if (brio.Actor is not { } actor)
        {
            SetAction("The studio has no character to add a partner to.", false);
            return null;
        }
        var savedRecipe = choice == PartnerLookChoice.Saved
            ? recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == savedLookId)
            : null;
        var saved = savedRecipe is not null ? PartnerLook.Saved(savedRecipe) : null;
        var look = choice switch
        {
            PartnerLookChoice.Actor => CopyLook(actor, "You"),
            PartnerLookChoice.Target => targetLook,
            PartnerLookChoice.Saved => saved?.Look,
            _ => null,
        };
        if (choice != PartnerLookChoice.OtherGender && look is null)
        {
            SetAction(choice == PartnerLookChoice.Saved ? "That saved look is gone." : "Sorcha could not copy that look.", false);
            return null;
        }
        if (brio.SpawnPartner() is not { } character)
        {
            SetAction(brio.PartnerCount >= BrioPreview.MaxPartners
                ? $"The studio holds {BrioPreview.MaxPartners} partners at most."
                : "Brio could not add a partner.", false);
            return null;
        }
        var partner = new CastPartner(character, choice, savedLookId)
        {
            Look = look,
            PictureLookId = savedRecipe is { PartnerOnly: true } ? savedRecipe.Id : null,
        };
        while (cast.Any(other => other.PlacementNumber == partner.PlacementNumber))
            partner.PlacementNumber++;
        cast.Insert(Math.Clamp(at, 0, cast.Count), partner);
        var sameGender = look?.Gender is { } gender && gender == glamourer.ValueOf((int)actor.ObjectIndex, "Gender");
        var refusal = !preview.DetachPartner(partner.ObjectIndex) ? "Penumbra could not tell the partner from your character." : dress(partner.ObjectIndex, look, sameGender);
        if (refusal is not null)
        {
            RemoveCastPartner(partner);
            SetAction(refusal, false);
            return null;
        }
        EnterPartnerStage(partner, PartnerStage.Redrawing);
        if (saved is { Missing: > 0 } partial)
            SetAction($"{partial.Missing} of {partial.Look.Name}'s files are gone from disk; the partner wears the game's own there.", false);
        else if (savedRecipe is not null && PartnerLook.LacksBody(savedRecipe))
            SetAction($"{savedRecipe.Name} has no files yet for the body under its outfit, so the partner shows the game's own there. Wear it, then open Body.", false);
        else if (savedRecipe is not null && PartnerLook.LacksGear(savedRecipe))
            SetAction($"{savedRecipe.Name} has no files yet for its outfit, so the partner wears the game's own. Wear it, then open Saved looks.", false);
        return partner;
    }

    // True when the partner is gone: its look reverted, its collection deleted and its actor despawned. The last one to
    // leave ends the cast's emote or pose.
    private bool RemoveCastPartner(CastPartner partner)
    {
        var index = cast.IndexOf(partner);
        if (index < 0)
            return true;
        cast.RemoveAt(index);
        // The selection stays on the same character, or moves to the one before a removed selected partner.
        if (selectedCast >= index)
            selectedCast--;
        if (cast.Count == 0)
        {
            partnerMod = null;
            partnerSource = null;
            partnerPose = null;
            selectedCast = -1;
        }
        var reverted = !brio.IsOnStage(partner.Character) || glamourer.RevertPartner(partner.ObjectIndex);
        var released = preview.ReleasePartner(partner.ObjectIndex);
        var despawned = brio.DespawnPartner(partner.Character);
        return reverted && released && despawned;
    }

    // True when no partner is left. A collection or actor an earlier removal could not take away goes too.
    private bool RemovePartners()
    {
        var removed = true;
        foreach (var partner in cast.ToArray())
            removed &= RemoveCastPartner(partner);
        partnerMod = null;
        partnerSource = null;
        partnerPose = null;
        selectedCast = -1;
        removed &= preview.ReleasePartners();
        removed &= brio.DespawnPartners();
        return removed;
    }

    // Each studio frame: the actor on its own placement while partners are on stage (KeepActorPlacement); the partners
    // leave with their mod's emote or the actor's pose, stay on their spots beside the actor, and each goes through its
    // stages.
    private void KeepPartner()
    {
        KeepActorPlacement();
        if (partnerMod is null && partnerPose is null)
            return;
        var wanted = partnerPose is { } pose ? ActorHoldsPose(pose)
            : playingEmote is { } playing && IsSelectedMod(playing.ModDirectory, partnerMod!);
        if (!wanted)
        {
            // An emote played again waits for its preview's redraw, and its partner waits with it.
            if (partnerPose is not null || pendingEmote is null || !IsSelectedMod(pendingEmote.Mod.Directory, partnerMod!))
                RemovePartners();
            return;
        }
        brio.KeepPartnersWithActor();
        foreach (var partner in cast.ToArray())
        {
            if (brio.IsOnStage(partner.Character))
                AdvancePartner(partner);
            else
                RemoveCastPartner(partner);
        }
    }

    private void AdvancePartner(CastPartner partner)
    {
        // A pose lives on the model's skeleton, so a redraw after it landed leaves the partner standing on its frozen idle
        // frame. Brio's despawn of a partner this one replaced ends, up to about 3 s later, with a Penumbra redraw of
        // whatever then holds that object slot, and a new look's partner takes the same slot. Its model going undrawn
        // sends it back to wait for the new model and take its pose again. An emote's timeline is the character's and
        // survives a redraw.
        if (partner.Stage == PartnerStage.Dancing && partnerPose is not null && !brio.IsPartnerDrawn(partner.Character))
        {
            Trace("partner.redrawn", true, $"A redraw rebuilt partner {PartnerNumber(partner)}'s posed model; it takes its pose again once drawn.");
            EnterPartnerStage(partner, PartnerStage.Dressing);
            return;
        }
        if (partner.Stage == PartnerStage.Dancing)
        {
            if (partner.Bare != WantsBareBody && !WearPartnerState(partner))
                SetAction("Glamourer could not change the partner's clothes.", false);
            return;
        }
        var waited = pluginInterface.UiBuilder.FrameCount - partner.StageFrame;
        if (waited < PartnerRedrawStartFrames || waited < PartnerDrawLimitFrames && !brio.IsPartnerDrawn(partner.Character))
            return;
        if (partner.Stage == PartnerStage.Redrawing)
        {
            partner.State = partner.Look is { } look ? look.State
                : brio.Actor is { } actor ? glamourer.OtherGenderOf((int)actor.ObjectIndex, brio.ActorRaceSexId() is { } race ? OtherGender(race) : null)
                : null;
            if (!WearPartnerState(partner))
            {
                RemoveCastPartner(partner);
                SetAction("Glamourer could not dress the partner.", false);
                return;
            }
            EnterPartnerStage(partner, PartnerStage.Dressing);
            return;
        }
        MeasurePartnerHeight(partner);
        var started = partnerPose is not null ? PosePartnerNow(partner)
            : playingEmote is { } play && brio.PlayEmoteTogether(play.Emote, partner.Character, PartnerMotion(play.ModDirectory, play.Emote));
        if (started)
        {
            // From here StageFrame is when it started, so its picture waits for it to settle.
            EnterPartnerStage(partner, PartnerStage.Dancing);
            var scale = PartnerScale(partner);
            brio.ScalePartner(partner.Character, scale);
            var plays = playingEmote is { } dance && partnerPose is null
                ? $" The actor plays {dance.Emote.LoopKey}, the partner {PartnerMotion(dance.ModDirectory, dance.Emote).LoopKey} from {(IsSelectedMod(partnerSource ?? string.Empty, dance.ModDirectory) ? "the same" : "another")} mod."
                : string.Empty;
            Trace(partnerPose is null ? "partner.dancing" : "partner.posed", true,
                $"Partner {PartnerNumber(partner)} looks like {partner.LookChoice}: actor model c{brio.ActorRaceSexId():D4}, partner c{brio.PartnerRaceSexId(partner.Character):D4} at scale {scale:F3}.{plays}");
            ReportUnfitAnimation(partner);
        }
    }

    // Says so when the mod's animation is made for a body the partner does not have, since it then plays the game's own.
    private void ReportUnfitAnimation(CastPartner partner)
    {
        if (partnerPose is not null || playingEmote is not { } dance || brio.PartnerRaceSexId(partner.Character) is not { } race)
            return;
        var motion = PartnerMotion(dance.ModDirectory, dance.Emote);
        var gameRace = emotes.LoopFile(motion, race) is { } own && own.Contains($"/c{race:D4}/", StringComparison.Ordinal) ? race / 100 : 1;
        if (preview.PartnerLoopMadeFor(partner.ObjectIndex, race / 100, gameRace, motion.LoopKey) is { } bodies)
            SetAction($"This animation is made for {bodies}, so the partner plays the game's own.", false);
    }

    // The other gender of a body code, as Glamourer dresses the partner: male codes have an odd hundred (1701 male Viera,
    // 1801 female).
    private static ushort OtherGender(ushort raceSexId) => (ushort)(raceSexId / 100 % 2 == 1 ? raceSexId + 100 : raceSexId - 100);

    // From 1, as the cast row shows it.
    private int PartnerNumber(CastPartner partner) => cast.IndexOf(partner) + 1;

    // Puts the partner's look on it, its outfit hidden while the actor's is. The wish is recorded even on a refusal, so a
    // refused change is not asked again every frame.
    private bool WearPartnerState(CastPartner partner)
    {
        partner.Bare = WantsBareBody;
        return partner.State is { } state && glamourer.WearOnPartner(partner.ObjectIndex, partner.Bare ? glamourer.Unclothed(state) : state);
    }

    private void EnterPartnerStage(CastPartner partner, PartnerStage stage)
    {
        partner.Stage = stage;
        partner.StageFrame = pluginInterface.UiBuilder.FrameCount;
    }

    // Plays a mod's emote on the actor, and the partner's on the partner when it dances, in the same frame.
    private bool PlayWithPartner(EmoteMotion emote, string modDirectory)
        => FirstPartner is { Stage: PartnerStage.Dancing } partner
            ? brio.PlayEmoteTogether(emote, partner.Character, PartnerMotion(modDirectory, emote))
            : brio.PlayEmote(emote);
}

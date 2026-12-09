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
        // Glamourer's redraw as the other gender; both start the emote once it is drawn.
        Dressing,
        Dancing,
    }

    // A redraw starts a few frames after the request; each stage waits for the partner's model, at most
    // PartnerDrawLimitFrames, then goes on.
    private const ulong PartnerRedrawStartFrames = 10;
    private const ulong PartnerDrawLimitFrames = 180;

    // The actor's emote mod whose partner is on stage, and the mod the partner's animations came from; null without one.
    private string? partnerMod;
    private string? partnerSource;
    private PartnerStage partnerStage;
    private ulong partnerStageFrame;

    private bool HasPartnerFor(ModChoice mod) => partnerMod is { } directory && IsSelectedMod(directory, mod.Directory);

    // A session starts with no partner and no picks; the last session's partner left with it (RestoreAppearance).
    private void ResetPartner()
    {
        partnerMod = null;
        partnerSource = null;
        partnerStage = PartnerStage.None;
        ResetPartnerChoices();
    }

    private bool AddPartner(ModChoice mod)
    {
        RemovePartner();
        if (playingEmote is null || brio.Actor is null)
        {
            SetAction("Preview the emote before adding a partner.", false);
            return false;
        }
        if (brio.SpawnPartner() is not { } partner)
        {
            SetAction("Brio could not add a partner.", false);
            return false;
        }
        var index = (int)partner.ObjectIndex;
        var source = PartnerSourceMod(mod);
        var refusal = !preview.DetachPartner(index) ? "Penumbra could not tell the partner from your character."
            : preview.DressPartner(index, source, PartnerOptions(source)) == 0 ? "Penumbra could not give the partner the mod's animations."
            : null;
        if (refusal is not null)
        {
            RemovePartner();
            SetAction(refusal, false);
            return false;
        }
        partnerMod = mod.Directory;
        partnerSource = source.Directory;
        EnterPartnerStage(PartnerStage.Redrawing);
        return true;
    }

    // True when no partner is left: its collection deleted, its look reverted and the actor despawned.
    private bool RemovePartner()
    {
        partnerMod = null;
        partnerSource = null;
        partnerStage = PartnerStage.None;
        var reverted = brio.Partner is not { } partner || glamourer.RevertPartner((int)partner.ObjectIndex);
        var released = preview.ReleasePartner();
        var despawned = brio.DespawnPartner();
        return reverted && released && despawned;
    }

    // Each studio frame: the partner leaves with its mod's emote, stays on the actor's spot, and goes through its stages.
    private void KeepPartner()
    {
        if (partnerMod is not { } directory)
            return;
        if (brio.Partner is not { } partner || playingEmote is not { } play || !IsSelectedMod(play.ModDirectory, directory))
        {
            if (pendingEmote is null || !IsSelectedMod(pendingEmote.Mod.Directory, directory))
                RemovePartner();
            return;
        }
        brio.KeepPartnerWithActor();
        if (partnerStage == PartnerStage.Dancing)
            return;
        var waited = pluginInterface.UiBuilder.FrameCount - partnerStageFrame;
        if (waited < PartnerRedrawStartFrames || waited < PartnerDrawLimitFrames && !brio.IsPartnerDrawn())
            return;
        if (partnerStage == PartnerStage.Redrawing)
        {
            if (brio.Actor is not { } actor || glamourer.DressPartner((int)partner.ObjectIndex, (int)actor.ObjectIndex) is null)
            {
                RemovePartner();
                SetAction("Glamourer could not dress the partner.", false);
                return;
            }
            EnterPartnerStage(PartnerStage.Dressing);
            return;
        }
        if (brio.PlayEmoteTogether(play.Emote, PartnerMotion(play.ModDirectory, play.Emote)))
            partnerStage = PartnerStage.Dancing;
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

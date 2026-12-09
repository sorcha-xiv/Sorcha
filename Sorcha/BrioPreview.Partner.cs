using System.Numerics;
using Brio.API.Enums;
using Dalamud.Game.ClientState.Objects.Types;

namespace Sorcha;

// A second GPose actor for emotes made for two (SorchaWindow.Partner.cs): Brio's SpawnActor clones the player under a
// Brio name ("Two Hundred Two"), so Penumbra and Glamourer see a character of its own, never the player (FindLocalActors
// matches by the player's name and still finds one actor). It stands where the studio actor stands and faces the same
// way: couple animations are usually authored around one shared origin, so the animation itself places the two. Each
// frame the partner's model is put back on the actor's transform when a redraw or a turn of the actor left it elsewhere.
// Stop despawns it; Brio also deletes every actor it spawned when GPose ends.
internal sealed partial class BrioPreview
{
    private IGameObject? partner;

    // The game object itself, not Brio's ActorExists: Brio registers a spawned actor a frame or more after SpawnActor
    // returns it, and until then ActorExists answers false.
    public IGameObject? Partner => partner is { } current && IsGPosing && current.IsValid() ? current : null;

    public bool CanSpawnPartner => CanPlayEmotes && spawnActor.Valid && despawnActor.Valid;

    // Null when Brio refused or returned no character.
    public IGameObject? SpawnPartner()
    {
        if (Partner is { } existing)
            return existing;
        if (!CanSpawnPartner || !TryGetActor(out _))
            return null;
        try
        {
            partner = spawnActor.Invoke(SpawnFlags.CopyPosition, selectInHierarchy: false, spawnFrozen: false);
            if (partner is null)
                return null;
            // The clone copies the player's last emote and mode; it starts on the studio's idle like the actor.
            if (!NormalizeActorStance(partner) || !StartIdleAnimation(partner))
                log.Warning("Sorcha could not put the partner in the studio's idle.");
            KeepPartnerWithActor();
            return partner;
        }
        catch (Exception exception)
        {
            partner = null;
            log.Warning("Sorcha could not spawn a partner through Brio ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    // True when no partner is left. Outside GPose there is nothing to despawn: Brio deleted its actors.
    public bool DespawnPartner()
    {
        if (partner is not { } current)
            return true;
        partner = null;
        if (!IsGPosing || !current.IsValid())
            return true;
        try
        {
            if (despawnActor.Invoke(current))
                return true;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not despawn its partner through Brio ({ErrorType}).", exception.GetType().Name);
        }
        partner = current;
        return false;
    }

    // Whether the partner's model is loaded and shown; a Glamourer or Penumbra redraw rebuilds it.
    public unsafe bool IsPartnerDrawn()
    {
        if (Partner is not { } current)
            return false;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)current.Address;
        return native != null && native->DrawObject != null && native->IsReadyToDraw() && native->DrawObject->IsVisible;
    }

    // Each studio frame: the partner's model on the studio actor's position and facing.
    public unsafe void KeepPartnerWithActor()
    {
        if (Partner is not { } current || actor is not { } target)
            return;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)current.Address;
        if (native == null || native->DrawObject == null)
            return;
        try
        {
            if (getModelTransform.Invoke(target) is not ({ } position, { } rotation, _))
                return;
            Vector3 modelPosition = native->DrawObject->Object.Position;
            Quaternion modelRotation = native->DrawObject->Object.Rotation;
            Vector3 modelScale = native->DrawObject->Object.Scale;
            if (ModelTransformGap.Between(position, rotation, modelScale, modelPosition, modelRotation, modelScale).Visible)
                setModelTransform.Invoke(current, position, rotation, null, relativeMode: false);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not keep the partner beside the actor ({ErrorType}).", exception.GetType().Name);
        }
    }

    // Plays the actor's emote and the partner's (the same one, or its own for a couple mod made of two emotes) in the same
    // frame, so a couple animation starts together.
    public bool PlayEmoteTogether(EmoteMotion emote, EmoteMotion partnerEmote)
        => Partner is { } current && PlayEmote(emote) && PlayOn(current, partnerEmote);

    // The partner back on the studio's idle.
    public void StopPartnerEmote()
    {
        if (Partner is { } current)
            PlayIdleOn(current);
    }

    // Test support: the partner's model race and body code (1801 for a female Viera), and what it animates.
    public ushort? PartnerRaceSexId() => Partner is { } current ? RaceSexId(current) : null;

    public ActorStance? ReadPartnerStance() => Partner is { } current ? ReadStance(current) : null;

    // How far the partner's model stands from the studio actor's, in meters and degrees; null without both models.
    public unsafe (float Meters, float Degrees)? PartnerOffset()
    {
        if (Partner is not { } current || actor is not { } target)
            return null;
        var left = ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address)->DrawObject;
        var right = ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)current.Address)->DrawObject;
        if (left == null || right == null)
            return null;
        Vector3 leftPosition = left->Object.Position;
        Quaternion leftRotation = left->Object.Rotation;
        Vector3 rightPosition = right->Object.Position;
        Quaternion rightRotation = right->Object.Rotation;
        var gap = ModelTransformGap.Between(leftPosition, leftRotation, Vector3.One, rightPosition, rightRotation, Vector3.One);
        return (gap.Meters, gap.Degrees);
    }
}

using System.Numerics;
using Brio.API.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface;

namespace Sorcha;

// The studio's partners (SorchaWindow.Partner.cs): one for an emote made for two, up to MaxPartners for a group pose.
// Brio's SpawnActor clones the player under a Brio name ("Two Hundred Two"), so Penumbra and Glamourer see a character of
// its own, never the player (FindLocalActors matches by the player's name and still finds one actor). The window keeps
// each partner's game object and passes it back to every call here; a partner that is not on the stage any more (GPose
// ended, Brio deleted it) is ignored. For an emote the partner stands where the studio actor stands and faces the same way
// unless the player moved it: couple animations are usually authored around one shared origin, so the animation itself
// places the two. A pose places each partner beside the actor (PlacePartner, BrioPreview.Poses.cs). Each frame every
// partner's model is put back on its spot, at the scale ScalePartner set, when a redraw or a turn of the actor left it
// elsewhere. Stop despawns them; Brio also deletes every actor it spawned when GPose ends.
// Brio applies a pose it accepted 4 framework ticks after the call and resets the character's speed 2 ticks later
// (ActionTimelineCapability.StopSpeedAndResetTimeline), without checking that the character still exists: a partner
// despawned in between throws on Brio's thread and the game crashes. So a partner posed less than PoseLandingFrames ago
// leaves the stage at once but is despawned only once its pose landed (DespawnLeavingPartners, each frame), and Stop
// refuses to end the session while one waits, since leaving GPose deletes it too.
internal sealed partial class BrioPreview
{
    // Partners on stage at once: a group pose of five characters. Each is a Brio actor with a Penumbra collection and
    // redraws of its own.
    public const int MaxPartners = 4;
    private const ulong PoseLandingFrames = 10;

    // One partner: its game object, the frame from which its last pose has landed (0 before its first), its model scale
    // (1 for its own size), and its spot in the actor's own frame with its turn from the actor's facing (PlacePartner).
    // Each new partner starts at its own size on the actor's spot.
    private sealed class StagePartner(IGameObject character)
    {
        public IGameObject Character { get; } = character;
        public ulong PoseLandsFrame;
        public float Scale = 1f;
        public Vector3 Offset;
        public Quaternion Turn = Quaternion.Identity;
        // Where its face last stood, for the close-up that frames every face (GatherFaces); null until its model was drawn.
        public CameraFace? Face;
    }

    private readonly IUiBuilder uiBuilder;
    private readonly List<StagePartner> partners = [];
    // Partners off the stage, each despawned from the frame its pose landed.
    private readonly List<(IGameObject Partner, ulong LandsFrame)> leavingPartners = [];

    public bool CanSpawnPartner => CanPlayEmotes && spawnActor.Valid && despawnActor.Valid;

    // Partners Sorcha spawned that are still on the stage.
    public int PartnerCount => partners.Count(partner => IsLive(partner.Character));

    public bool IsOnStage(IGameObject? partner) => Find(partner) is not null;

    // The game object itself, not Brio's ActorExists: Brio registers a spawned actor a frame or more after SpawnActor
    // returns it, and until then ActorExists answers false.
    private bool IsLive(IGameObject character) => IsGPosing && character.IsValid();

    private StagePartner? Find(IGameObject? character)
        => character is not null && IsLive(character) ? partners.FirstOrDefault(partner => ReferenceEquals(partner.Character, character)) : null;

    // For HideCrowd, once per object each frame, so it allocates nothing.
    private bool IsPartnerAddress(nint address)
    {
        foreach (var partner in partners)
            if (partner.Character.Address == address)
                return true;
        return false;
    }

    // A new partner on the actor's spot, on the studio's idle; null when Brio refused, returned no character or
    // MaxPartners are on stage.
    public IGameObject? SpawnPartner()
    {
        partners.RemoveAll(partner => !IsLive(partner.Character));
        if (!CanSpawnPartner || partners.Count >= MaxPartners || !TryGetActor(out _))
            return null;
        try
        {
            if (spawnActor.Invoke(SpawnFlags.CopyPosition, selectInHierarchy: false, spawnFrozen: false) is not { } character)
                return null;
            var partner = new StagePartner(character);
            partners.Add(partner);
            // The clone copies the player's last emote and mode; it starts on the studio's idle like the actor.
            if (!NormalizeActorStance(character) || !StartIdleAnimation(character))
                log.Warning("Sorcha could not put the partner in the studio's idle.");
            KeepWithActor(partner);
            return character;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not spawn a partner through Brio ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    // True when the partner is off the stage. Outside GPose there is nothing to despawn: Brio deleted its actors.
    public bool DespawnPartner(IGameObject partner)
    {
        var index = partners.FindIndex(stage => ReferenceEquals(stage.Character, partner));
        if (index < 0)
            return true;
        var current = partners[index];
        if (!IsLive(partner))
        {
            partners.RemoveAt(index);
            return true;
        }
        if (uiBuilder.FrameCount < current.PoseLandsFrame)
        {
            partners.RemoveAt(index);
            leavingPartners.Add((partner, current.PoseLandsFrame));
            return true;
        }
        if (!Despawn(partner))
            return false;
        partners.RemoveAt(index);
        return true;
    }

    // Every partner off the stage; true when none is left.
    public bool DespawnPartners()
    {
        var gone = true;
        foreach (var partner in partners.ToArray())
            gone &= DespawnPartner(partner.Character);
        return gone;
    }

    // Each frame: despawns the partners that left the stage while Brio was still applying their pose, once it has. One
    // Brio refuses is left to Brio, which deletes its actors when GPose ends.
    public void DespawnLeavingPartners()
    {
        var frame = uiBuilder.FrameCount;
        for (var i = leavingPartners.Count - 1; i >= 0; i--)
        {
            var (leaving, landsFrame) = leavingPartners[i];
            if (frame < landsFrame)
                continue;
            leavingPartners.RemoveAt(i);
            if (IsGPosing && leaving.IsValid())
                Despawn(leaving);
        }
    }

    private bool Despawn(IGameObject character)
    {
        try
        {
            return despawnActor.Invoke(character);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not despawn its partner through Brio ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Whether the partner's model is loaded and shown; a Glamourer or Penumbra redraw rebuilds it.
    public unsafe bool IsPartnerDrawn(IGameObject? partner)
    {
        if (Find(partner) is not { } current)
            return false;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)current.Character.Address;
        return native != null && native->DrawObject != null && native->IsReadyToDraw() && native->DrawObject->IsVisible;
    }

    // Sets the partner's model scale (1 for its own size) and applies it now.
    public void ScalePartner(IGameObject partner, float scale)
    {
        if (Find(partner) is not { } current)
            return;
        current.Scale = scale;
        KeepWithActor(current);
    }

    // Each studio frame: every partner's model on its spot beside the studio actor, at its scale.
    public void KeepPartnersWithActor()
    {
        foreach (var partner in partners)
            if (IsLive(partner.Character))
                KeepWithActor(partner);
    }

    private unsafe void KeepWithActor(StagePartner partner)
    {
        if (actor is not { } target)
            return;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)partner.Character.Address;
        if (native == null || native->DrawObject == null)
            return;
        try
        {
            if (getModelTransform.Invoke(target) is not ({ } actorPosition, { } actorRotation, _))
                return;
            var position = actorPosition + Vector3.Transform(partner.Offset, actorRotation);
            var rotation = Quaternion.Normalize(actorRotation * partner.Turn);
            Vector3 modelPosition = native->DrawObject->Object.Position;
            Quaternion modelRotation = native->DrawObject->Object.Rotation;
            Vector3 modelScale = native->DrawObject->Object.Scale;
            var scale = new Vector3(partner.Scale);
            if (ModelTransformGap.Between(position, rotation, scale, modelPosition, modelRotation, modelScale).Visible)
                setModelTransform.Invoke(partner.Character, position, rotation, scale, relativeMode: false);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not keep the partner beside the actor ({ErrorType}).", exception.GetType().Name);
        }
    }

    // Plays the actor's emote and the partner's (the same one, or its own for a couple mod made of two emotes) in the same
    // frame, so a couple animation starts together.
    public bool PlayEmoteTogether(EmoteMotion emote, IGameObject partner, EmoteMotion partnerEmote)
        => Find(partner) is { } current && PlayEmote(emote) && PlayOn(current.Character, partnerEmote);

    // Test support: the partner's model race and body code (1801 for a female Viera), and what it animates.
    public ushort? PartnerRaceSexId(IGameObject? partner) => Find(partner) is { } current ? RaceSexId(current.Character) : null;

    public ActorStance? ReadPartnerStance(IGameObject? partner) => Find(partner) is { } current ? ReadStance(current.Character) : null;

    // How far the partner's model stands from the studio actor's, in meters and degrees; null without both models.
    public unsafe (float Meters, float Degrees)? PartnerOffset(IGameObject? partner)
    {
        if (Find(partner) is not { } current || actor is not { } target)
            return null;
        var left = ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address)->DrawObject;
        var right = ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)current.Character.Address)->DrawObject;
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

using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;

namespace Sorcha;

// Pose files on the studio actor and its partners (SorchaWindow.Poses.cs), held the way Brio's own pose import holds one:
// the character's animation frozen (speed 0) so the frame under the pose stays put, then the file's bones loaded through
// LoadPoseFromFile, which imports as Brio's own window does: rotations only, never the model transform. Its JSON route
// also applies every bone's position and scale, so a file saved on another race or face moved the character's eyes and
// features out of place, and a CMTool pose collapsed (CmToolPose). Brio adds an import to the bones' earlier
// changes, so each pose first clears them (ResetPose). ResetPose also drops the model transform Brio holds (the studio's
// facing, the partner's spot), so that transform is read before and set again right after. Taking a pose off goes the
// same way back to the studio's idle at speed 1. Never while the studio keeps the player's frozen GPose pose
// (KeepsPlayerPose): that pose is the player's, and nothing replaces it.
internal sealed partial class BrioPreview
{
    // Whether the studio put a pose on its actor; Stop takes it off.
    private bool actorPosed;

    public bool CanPose => CanPlayEmotes && loadPoseFromFile.Valid && setActorSpeed.Valid;

    public bool IsActorPosed => actorPosed;

    public bool PoseActor(PoseFile pose)
    {
        if (!CanPose || !TryGetActor(out var target))
            return false;
        actorPosed = true;
        return PoseOn(target, pose);
    }

    // Back to the studio's idle; true when no pose is left.
    public bool UnposeActor()
    {
        if (!actorPosed)
            return true;
        if (!TryGetActor(out var target) || !UnposeOn(target))
            return false;
        actorPosed = false;
        return true;
    }

    // The partner keeps its place on stage until Brio applied the pose (DespawnPartner).
    public bool PosePartner(IGameObject partner, PoseFile pose)
    {
        if (!CanPose || Find(partner) is not { } current)
            return false;
        current.PoseLandsFrame = uiBuilder.FrameCount + PoseLandingFrames;
        return PoseOn(current.Character, pose);
    }

    // Test support: the studio actor's animation speed (0 while posed), or null without an actor; and Brio's export of the
    // partner's pose.
    public float? ActorSpeed() => actor is { } target && IsGPosing ? getActorSpeed.Invoke(target) : null;

    public string? ReadPartnerPose(IGameObject? partner) => Find(partner) is { } current && getPoseAsJson.Valid ? getPoseAsJson.Invoke(current.Character) : null;

    private bool PoseOn(IGameObject target, PoseFile pose)
    {
        try
        {
            if (!ClearPoseKeepingTransform(target) || !setActorSpeed.Invoke(target, 0f))
                return false;
            return LoadPoseFile(target, pose);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not pose a character through Brio ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Brio reads the file during the call (PosingCapability.ImportPose(path), its format by its .cmp or .pose extension)
    // and applies it on a later frame, so the file lives only for the call.
    private bool LoadPoseFile(IGameObject target, PoseFile pose)
    {
        var file = Path.Combine(Path.GetTempPath(), $"sorcha-pose-{Guid.NewGuid():N}{(pose.Legacy ? ".cmp" : ".pose")}");
        try
        {
            File.WriteAllText(file, pose.Json);
            return loadPoseFromFile.Invoke(target, file);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private bool UnposeOn(IGameObject target)
    {
        try
        {
            if (!ClearPoseKeepingTransform(target) || !setActorSpeed.Invoke(target, 1f))
                return false;
            PlayIdleOn(target);
            return true;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not take a pose off through Brio ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    private bool ClearPoseKeepingTransform(IGameObject target)
    {
        var (position, rotation, scale) = getModelTransform.Invoke(target);
        if (!resetPose.Invoke(target, clearHistory: false))
            return false;
        return position is not { } at || rotation is not { } facing || scale is not { } size
            || setModelTransform.Invoke(target, at, facing, size, relativeMode: false);
    }

    // Where the partner stands: offset in the actor's own frame (meters) and turned from the actor's facing
    // (SorchaWindow.PartnerPlacement.cs). KeepPartnersWithActor holds it; SpawnPartner starts each partner on the actor's spot.
    public void PlacePartner(IGameObject partner, Vector3 offset, Quaternion turn)
    {
        if (Find(partner) is not { } current)
            return;
        current.Offset = offset;
        current.Turn = turn;
        KeepWithActor(current);
    }
}

using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;

namespace Sorcha;

// The studio actor's own placement while a mod's partners are on stage (SorchaWindow.PartnerPlacement.cs): a PosePlacement
// in the stage's frame, from the actor's GPose spot and the stage's facing. The stage's facing is the one the player sets
// (FaceCamera, a right drag on the stage, ResetView); the model faces it turned by the placement's Turn. A stage turn
// swings a moved actor about its spot like a turntable, so its partners, held in the actor's own frame (KeepWithActor),
// turn with it as one group. Every write of the actor's facing goes through SetStageFacing. Connect and Stop start and
// end it on the spot.
internal sealed partial class BrioPreview
{
    private PosePlacement actorPlacement = PosePlacement.OnYourSpot;

    // Moves the actor to its placement; Brio is called only on a change. The placement is kept even when Brio refuses, so
    // a refused move is not asked again every frame.
    public bool PlaceActor(PosePlacement placement)
    {
        if (placement == actorPlacement)
            return true;
        if (!TryGetActor(out var target))
            return false;
        try
        {
            if (getModelTransform.Invoke(target).Item2 is not { } rotation)
                return false;
            var facing = StageFacing(rotation);
            actorPlacement = placement;
            return SetStageFacing(target, facing);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not move the actor through Brio ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    private void DropActorPlacement() => actorPlacement = PosePlacement.OnYourSpot;

    // The stage's facing under the actor model's rotation.
    private Quaternion StageFacing(Quaternion modelRotation) => Quaternion.Normalize(modelRotation * Quaternion.Inverse(actorPlacement.Rotation));

    // The actor's model on its placement on a stage facing that way.
    private bool SetStageFacing(IGameObject target, Quaternion facing)
    {
        Vector3? position = originalTransform.Position is { } spot ? spot + Vector3.Transform(actorPlacement.Offset, facing) : null;
        return setModelTransform.Invoke(target, position, Quaternion.Normalize(facing * actorPlacement.Rotation), null, relativeMode: false);
    }

    // Test support: how far the actor's drawn model stands from its GPose spot, in meters; null without a model.
    public unsafe float? ActorDistanceFromSpot()
    {
        if (actor is not { } target || !IsGPosing || originalTransform.Position is not { } spot)
            return null;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
        if (native == null || native->DrawObject == null)
            return null;
        Vector3 position = native->DrawObject->Object.Position;
        return Vector3.Distance(position, spot);
    }
}

namespace Sorcha;

// "Partner placement" in a pose card's details while its partner holds a pose: where the partner stands and how tall it
// is beside the actor (the control: SorchaWindow.PartnerPlacement.cs). Pose files often cannot place the pair: a .cmp
// says nothing, a .pose says where its creator's two characters stood but not how tall they were, and some packs are
// meant to be arranged by hand. A saved placement holds whichever of the mod's poses either character holds, until "As
// the files say" forgets it. The controls sit in the Partner options fold under the partner's look (SorchaWindow.Poses.cs).
internal sealed partial class SorchaWindow
{
    // The mod's partner placement: the one being dragged, the player's saved one, or the files' spot for the two poses
    // held (PosePack.Placement), at the actor's height.
    private PosePlacement CurrentPosePlacement(string key, PosePack pack, HeldPose held)
    {
        if (ShownPlacement(key) is { } shown)
            return shown;
        var (offset, turn) = PosePack.Placement(pack.Poses[held.Index], pack.Poses[Math.Clamp(partnerPoseIndex, 0, pack.Poses.Count - 1)]);
        return PosePlacement.From(offset, turn);
    }

    private void PlacePosePartner(PosePack pack, HeldPose held)
    {
        var placement = CurrentPosePlacement(held.Key, pack, held);
        brio.PlacePartner(placement.Offset, placement.Rotation);
        FitPartnerHeight();
    }

    // The pose partner's height as a share of the actor's; null without a pose partner on stage.
    private float? PosePartnerHeight()
        => partnerPose is { } key && actorPose is { } held && held.Key == key && posePacks.GetValueOrDefault(key) is { } pack
            ? CurrentPosePlacement(key, pack, held).Height
            : null;

    private void DrawPosePlacement(string key, PosePack pack, HeldPose held)
        => DrawPartnerPlacement(key, CurrentPosePlacement(key, pack, held), withHeight: true, "As the files say",
            "Back to where the pose files put the partner (beside you when they do not say), as tall as you.", () => PlacePosePartner(pack, held));
}

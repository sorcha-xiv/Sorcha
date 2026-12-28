namespace Sorcha;

// Placement in a pose card's details for the partner picked in the cast row while it holds a pose: where it stands and
// how tall it is beside the actor, or where the actor stands (the control: SorchaWindow.PartnerPlacement.cs). Pose files often cannot
// place a group: a .cmp says nothing, a .pose says where its creator's characters stood but not how tall they were, and
// some packs are meant to be arranged by hand. A saved placement holds whichever of the mod's poses the characters hold,
// until "As the files say" forgets it. Each partner has its own, by its placement number: the first under the mod's key, as couple
// placements were saved, the others under "<key>#<number>" (PosePlacementKey). The controls sit in the Partner options
// fold under the partner's look (SorchaWindow.Poses.cs).
internal sealed partial class SorchaWindow
{
    private static string PosePlacementKey(string key, int number) => number <= 1 ? key : $"{key}#{number}";

    // The partner's placement: the one being dragged, the player's saved one, or the files' spot (PoseFilesPlacement).
    private PosePlacement CurrentPosePlacement(string key, PosePack pack, HeldPose held, CastPartner partner)
        => PartnerPlacement(key, PosePlacementKey(key, partner.PlacementNumber), PoseFilesPlacement(pack, held, partner));

    // Where the files put the partner: the spot for the actor's pose and the partner's (PosePack.Placement), at the
    // actor's height.
    private static PosePlacement PoseFilesPlacement(PosePack pack, HeldPose held, CastPartner partner)
    {
        var partnerFile = pack.Poses[Math.Clamp(partner.PoseIndex ?? 0, 0, pack.Poses.Count - 1)];
        var (offset, turn) = PosePack.Placement(pack.Poses[held.Index], partnerFile);
        return PosePlacement.From(offset, turn);
    }

    private void PlacePosePartner(PosePack pack, HeldPose held, CastPartner partner)
    {
        var placement = CurrentPosePlacement(held.Key, pack, held, partner);
        brio.PlacePartner(partner.Character, placement.Offset, placement.Rotation);
        FitPartnerHeight(partner);
    }

    // Every partner holding its pose, after the actor took another of the pack's poses.
    private void PlacePosePartners(PosePack pack, HeldPose held)
    {
        foreach (var partner in cast)
            if (partner.Stage == PartnerStage.Dancing)
                PlacePosePartner(pack, held, partner);
    }

    // A pose partner's height as a share of the actor's; null without the actor's pose and its pack.
    private float? PosePartnerHeight(CastPartner partner)
        => partnerPose is { } key && actorPose is { } held && held.Key == key && posePacks.GetValueOrDefault(key) is { } pack
            ? CurrentPosePlacement(key, pack, held, partner).Height
            : null;

    // For the partner picked in the cast row, which names it, among every partner holding its pose.
    private void DrawPosePlacement(string key, PosePack pack, HeldPose held, CastPartner partner)
    {
        var partners = new List<PlacedPartner>(cast.Count);
        PlacedPartner? picked = null;
        foreach (var each in cast)
        {
            if (each.Stage != PartnerStage.Dancing)
                continue;
            var placed = new PlacedPartner(PosePlacementKey(key, each.PlacementNumber), PoseFilesPlacement(pack, held, each));
            partners.Add(placed);
            if (ReferenceEquals(each, partner))
                picked = placed;
        }
        if (picked is not null)
            DrawPlacement(new PlacementGroup(key, partners, () => PlacePosePartners(pack, held)), picked, OwnHeightShare(partner),
                "As the files say", "Back to where the pose files put the partner");
    }

    // The placement Height at which the partner stands at its true height (model scale 1, PartnerScale), within the
    // slider's range.
    private static float OwnHeightShare(CastPartner partner)
        => partner.SameHeight > 0f ? Math.Clamp(1f / partner.SameHeight, PosePlacement.MinHeight, PosePlacement.MaxHeight) : 1f;
}

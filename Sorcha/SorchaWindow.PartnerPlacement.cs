using System.Globalization;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// "Placement" under Partner options while a partner is on stage. The chips on its title row say what its controls move:
// - Partner: the partner picked in the cast row, in the actor's own frame (Side, Forward, Up, Turn) and, for a pose, how
//   tall it is, with Their own height putting it back at its true height.
// - You: the actor, from its GPose spot in the stage's frame (BrioPreview.ActorPlacement.cs), every partner on stage
//   staying where it stands (PosePlacement.Rebased), so the player can step into a pose beside partners already placed.
// - Both (Everyone with more than one partner): the actor with its partners following, as one group; Turn turns the group
//   about its middle (PosePlacement.TurnedAbout). Up lowers or lifts everyone, as a seated or lying pose needs.
// Each control moves at once; the result is saved for the mod when a control is released (PosePlacements), and the mod's
// characters stand there from then on, until a reset button forgets it. A partner's placement is saved under the mod's key
// (SorchaWindow.PosePlacement.cs for a pose's partners), the actor's under "<mod key>@you". Without one, a pose's partner
// stands where its files say and an emote's on the actor's spot, since couple animations are usually authored around one
// shared origin; the actor stands on its spot. The actor's own placement holds only while the mod's partners are on
// stage, as its controls show only then (KeepActorPlacement). An emote partner's height stays with Partner height
// (SorchaWindow.PartnerHeight.cs).
internal sealed partial class SorchaWindow
{
    private enum PlacementScope
    {
        Partner,
        You,
        Both,
    }

    // A partner on stage as placement sees it: the key its placement is saved under, and where it stands without one.
    private sealed record PlacedPartner(string Key, PosePlacement Unsaved);

    // What placement acts on for a mod: its key, its partners on stage, and the call that puts each partner where its
    // placement says.
    private sealed record PlacementGroup(string ModKey, IReadOnlyList<PlacedPartner> Partners, Action PlacePartners);

    // A placement being dragged, shown until its control is released and then saved under Key. OfActor: the actor's own,
    // for ModKey. KeepPartnersFrom: under You, the actor's placement when the drag began; each partner is shown moved from
    // there, so it stays where it stands.
    private sealed record PlacementDrag(string ModKey, string Key, PosePlacement Placement, bool OfActor, PosePlacement? KeepPartnersFrom);

    private readonly PosePlacements posePlacements;
    private PlacementDrag? draggedPlacement;
    private PlacementScope placementScope;
    // Keys built once per mod, so the frames that read them allocate nothing.
    private string? emoteKeyDirectory;
    private string emoteKey = string.Empty;
    private string? actorKeyMod;
    private string actorKey = string.Empty;

    // An emote mod's key among the saved placements, beside the pose cards' (OnlineMod.Key, "xma/123").
    private string EmotePlacementKey(string modDirectory)
    {
        if (modDirectory != emoteKeyDirectory)
            (emoteKeyDirectory, emoteKey) = (modDirectory, $"emote/{modDirectory}");
        return emoteKey;
    }

    private string ActorPlacementKey(string modKey)
    {
        if (modKey != actorKeyMod)
            (actorKeyMod, actorKey) = (modKey, $"{modKey}@you");
        return actorKey;
    }

    // The actor's own placement for a mod: the one being dragged, the saved one, or its spot.
    private PosePlacement ActorPlacement(string modKey)
        => draggedPlacement is { OfActor: true } drag && drag.ModKey == modKey ? drag.Placement
            : posePlacements.Get(ActorPlacementKey(modKey)) ?? PosePlacement.OnYourSpot;

    // A partner's placement: the one being dragged, else the saved one or unsaved, moved while the actor's own is dragged
    // under You so the partner stays where it stands.
    private PosePlacement PartnerPlacement(string modKey, string key, PosePlacement unsaved)
    {
        if (draggedPlacement is { OfActor: false } drag && drag.Key == key)
            return drag.Placement;
        var stored = posePlacements.Get(key) ?? unsaved;
        return draggedPlacement is { OfActor: true, KeepPartnersFrom: { } from } actorDrag && actorDrag.ModKey == modKey
            ? stored.Rebased(from, actorDrag.Placement)
            : stored;
    }

    // Whether the folded Partner options header says "saved placement": the partner's or the actor's.
    private bool HasSavedPlacement(string modKey, string partnerKey)
        => posePlacements.Get(partnerKey) is not null || posePlacements.Get(ActorPlacementKey(modKey)) is not null;

    // Each studio frame, before the partners are kept beside the actor: the actor on its own placement for the mod whose
    // partners are on stage, else on its spot. The one owner of the actor's placement, so it starts with the first partner
    // and ends with the last.
    private void KeepActorPlacement()
    {
        var modKey = cast.Count == 0 ? null : partnerPose ?? (partnerMod is { } directory ? EmotePlacementKey(directory) : null);
        brio.PlaceActor(modKey is null ? PosePlacement.OnYourSpot : ActorPlacement(modKey));
    }

    private PosePlacement EmotePlacement(string modDirectory)
    {
        var key = EmotePlacementKey(modDirectory);
        return PartnerPlacement(key, key, PosePlacement.OnYourSpot);
    }

    private void PlaceEmotePartner(string modDirectory)
    {
        if (FirstPartner is not { } partner)
            return;
        var placement = EmotePlacement(modDirectory);
        brio.PlacePartner(partner.Character, placement.Offset, placement.Rotation);
    }

    private void DrawEmotePlacement(ModChoice mod)
    {
        var key = EmotePlacementKey(mod.Directory);
        var partner = new PlacedPartner(key, PosePlacement.OnYourSpot);
        DrawPlacement(new PlacementGroup(key, [partner], () => PlaceEmotePartner(mod.Directory)), partner, ownHeight: null,
            "On your spot", "Back to your spot");
    }

    // Everyone where their placements say, the actor first so the partners follow it in the same frame.
    private void PlaceGroup(PlacementGroup group)
    {
        brio.PlaceActor(ActorPlacement(group.ModKey));
        group.PlacePartners();
    }

    // Saves a placement, under You with each partner moved so it stays where it stands, and puts everyone there. A failed
    // write still moves them; the mod's own spots come back next time.
    private void SavePlacement(PlacementGroup group, PlacementDrag placed)
    {
        draggedPlacement = null;
        var written = true;
        if (placed.KeepPartnersFrom is { } from)
        {
            foreach (var partner in group.Partners)
                written &= posePlacements.Set(partner.Key, (posePlacements.Get(partner.Key) ?? partner.Unsaved).Rebased(from, placed.Placement));
        }
        written &= posePlacements.Set(placed.Key, placed.Placement);
        PlaceGroup(group);
        if (!written)
            SetAction("Sorcha could not save this placement.", false);
    }

    // Forgets a saved placement; under You, the partners are saved where they stand first.
    private void ForgetPlacement(PlacementGroup group, string key, PosePlacement? keepPartnersFrom)
    {
        draggedPlacement = null;
        var done = true;
        if (keepPartnersFrom is { } from)
        {
            foreach (var partner in group.Partners)
                done &= posePlacements.Set(partner.Key, (posePlacements.Get(partner.Key) ?? partner.Unsaved).Rebased(from, PosePlacement.OnYourSpot));
        }
        done &= posePlacements.Forget(key);
        PlaceGroup(group);
        if (!done)
            SetAction("Sorcha could not forget this placement.", false);
    }

    // picked: the partner Partner acts on; ownHeight: for a pose, the Height at which the picked partner stands at its true
    // height, which shows the Height row and Their own height; partnerReset: the button that forgets the partner's saved
    // placement, its tooltip naming the spot the partner goes back to.
    private void DrawPlacement(PlacementGroup group, PlacedPartner picked, float? ownHeight, string partnerReset, string partnerResetTooltip)
    {
        ImGui.Spacing();
        DrawPlacementScopes(group.Partners.Count > 1);
        var ofActor = placementScope != PlacementScope.Partner;
        var keepPartners = placementScope == PlacementScope.You;
        var key = ofActor ? ActorPlacementKey(group.ModKey) : picked.Key;
        var placement = ofActor ? ActorPlacement(group.ModKey) : PartnerPlacement(group.ModKey, picked.Key, picked.Unsaved);
        var saved = posePlacements.Get(key) is not null;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        if (ofActor)
        {
            ImGui.BeginDisabled(!saved);
            if (SecondaryButton("Back to your spot", ButtonHeight.Row))
                ForgetPlacement(group, key, keepPartners ? placement : null);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(keepPartners ? "Back to your spot; partners stay where they are" : "Back to your spot, partners with you");
        }
        else
        {
            var width = (ImGui.GetContentRegionAvail().X - 2f * spacing) / 3f;
            if (SecondaryButton("Beside", ButtonHeight.Row, width))
                SavePlacement(group, new PlacementDrag(group.ModKey, key, PosePlacement.Beside with { Height = placement.Height }, false, null));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Beside you, facing your way");
            ImGui.SameLine(0, spacing);
            if (SecondaryButton("Facing you", ButtonHeight.Row, width))
                SavePlacement(group, new PlacementDrag(group.ModKey, key, PosePlacement.FacingYou with { Height = placement.Height }, false, null));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("In front of you, facing you");
            ImGui.SameLine(0, spacing);
            ImGui.BeginDisabled(!saved);
            if (SecondaryButton(partnerReset, ButtonHeight.Row, width))
                ForgetPlacement(group, key, null);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(partnerResetTooltip);
        }

        ImGui.Spacing();
        var names = new[] { "Side", "Forward", "Up", "Turn", "Height" };
        var nameColumn = names.Max(name => ImGui.CalcTextSize(name).X);
        // Room for the longest value in words.
        var valueRoom = ImGui.CalcTextSize("200 cm in front").X + 2f * ImGui.GetStyle().FramePadding.X;
        var edited = placement;
        var released = false;
        released |= DrawPlacementSlider("Side", ref edited, nameColumn, valueRoom, -PosePlacement.MaxSide, PosePlacement.MaxSide,
            value => Distance(value, "left", "right", "centered"), static (p, v) => p with { Side = v }, static p => p.Side);
        released |= DrawPlacementSlider("Forward", ref edited, nameColumn, valueRoom, -PosePlacement.MaxForward, PosePlacement.MaxForward,
            value => Distance(value, "in front", "behind", "centered"), static (p, v) => p with { Forward = v }, static p => p.Forward);
        released |= DrawPlacementSlider("Up", ref edited, nameColumn, valueRoom, -PosePlacement.MaxUp, PosePlacement.MaxUp,
            value => Distance(value, "higher", "lower", "level"), static (p, v) => p with { Up = v }, static p => p.Up);
        released |= DrawPlacementSlider("Turn", ref edited, nameColumn, valueRoom, -180f, 180f,
            value => MathF.Abs(value) < 0.5f ? ofActor ? "straight" : "your way" : $"{value.ToString("0", CultureInfo.InvariantCulture)} deg",
            static (p, v) => p with { Turn = v }, static p => p.Turn);
        if (ownHeight is { } own && !ofActor)
        {
            released |= DrawPlacementSlider("Height", ref edited, nameColumn, valueRoom, PosePlacement.MinHeight, PosePlacement.MaxHeight,
                value => $"{(value * 100f).ToString("0", CultureInfo.InvariantCulture)}% of yours", static (p, v) => p with { Height = v }, static p => p.Height);
            ImGui.BeginDisabled(MathF.Abs(placement.Height - own) < 0.005f);
            if (SecondaryButton("Their own height", ButtonHeight.Row))
                SavePlacement(group, new PlacementDrag(group.ModKey, key, placement with { Height = own }, false, null));
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("The partner at its true height");
        }
        if (placementScope == PlacementScope.Both && edited.Turn != placement.Turn)
            edited = placement.TurnedAbout(edited.Turn, [.. group.Partners.Select(partner => PartnerPlacement(group.ModKey, partner.Key, partner.Unsaved))]);
        if (edited != placement)
        {
            var keepFrom = !keepPartners ? null
                : draggedPlacement is { OfActor: true, KeepPartnersFrom: { } from } drag && drag.ModKey == group.ModKey ? from
                : placement;
            draggedPlacement = new PlacementDrag(group.ModKey, key, edited, ofActor, keepFrom);
            PlaceGroup(group);
        }
        if (released && draggedPlacement is { } dragged && dragged.Key == key)
            SavePlacement(group, dragged);
    }

    // The title row: "Placement", and at its right the chips choosing what the controls move.
    private void DrawPlacementScopes(bool group)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Muted, "Placement");
        var both = group ? "Everyone" : "Both";
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        // As wide as CastChip draws them.
        static float Chip(string label) => MathF.Max(HeightOf(ButtonHeight.Row), ImGui.CalcTextSize(label).X + 2f * ImGui.GetStyle().FramePadding.X);
        var chips = Chip("You") + Chip("Partner") + Chip(both) + 2f * spacing;
        ImGui.SameLine(0, spacing);
        var room = ImGui.GetContentRegionAvail().X - chips;
        if (room > 0f)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + room);
        DrawPlacementScope("You##SorchaScope", "You", PlacementScope.You, "Move you; partners stay where they are");
        ImGui.SameLine(0, spacing);
        DrawPlacementScope("Partner##SorchaScope", "Partner", PlacementScope.Partner, "Move the partner");
        ImGui.SameLine(0, spacing);
        DrawPlacementScope(group ? "Everyone##SorchaScope" : "Both##SorchaScope", both, PlacementScope.Both,
            group ? "Move everyone together" : "Move you and your partner together");
    }

    private void DrawPlacementScope(string id, string label, PlacementScope scope, string tooltip)
    {
        if (CastChip(id, label, placementScope == scope) && placementScope != scope)
        {
            placementScope = scope;
            draggedPlacement = null;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
    }

    // One placement value as the studio's slider row (StudioTheme.Sliders.cs), its value in words. A slider spans the
    // whole range (4 m for Side), so Ctrl+click types an exact number. True when released after a change.
    private static bool DrawPlacementSlider(
        string name,
        ref PosePlacement placement,
        float nameColumn,
        float valueRoom,
        float minimum,
        float maximum,
        Func<float, string> shown,
        Func<PosePlacement, float, PosePlacement> with,
        Func<PosePlacement, float> of)
    {
        var id = $"##Placement{name}";
        var value = of(placement);
        var valueEnd = BeginSliderRow(id, name, nameColumn, valueRoom);
        var changed = ImGui.SliderFloat(id, ref value, minimum, maximum, " ", ImGuiSliderFlags.AlwaysClamp);
        var released = ImGui.IsItemDeactivatedAfterEdit();
        var hovered = ImGui.IsItemHovered();
        EndSliderRow(valueEnd, shown(value));
        if (hovered)
            ImGui.SetTooltip("Ctrl+click to type a number.");
        if (changed && float.IsFinite(value))
            placement = with(placement, value);
        return released;
    }

    // Meters in words: "12 cm left", or the zero word within half a centimeter.
    private static string Distance(float meters, string positive, string negative, string zero)
        => MathF.Abs(meters) < 0.005f ? zero
            : $"{MathF.Abs(meters * 100f).ToString("0", CultureInfo.InvariantCulture)} cm {(meters > 0f ? positive : negative)}";
}

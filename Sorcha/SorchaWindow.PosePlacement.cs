using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// "Partner placement" in a pose card's details while its partner holds a pose: where the partner stands and how tall it
// is beside the actor. Pose files often cannot place the pair: a .cmp says nothing, a .pose says where its creator's two
// characters stood but not how tall they were, and some packs are meant to be arranged by hand. Each control moves the
// partner at once; the result is saved for the mod when a control is released (PosePlacements), and the mod's partner
// then stands there whichever of its poses either character holds, until "As the files say" forgets it. The controls
// sit in the Partner options fold under the partner's look (SorchaWindow.Poses.cs).
internal sealed partial class SorchaWindow
{
    // Drag speeds per pixel: 2 mm, a quarter degree, and 0.2% of the actor's height.
    private const float PlacementMetersPerPixel = 0.002f;
    private const float PlacementDegreesPerPixel = 0.25f;
    private const float PlacementHeightPerPixel = 0.002f;

    private readonly PosePlacements posePlacements;
    // The placement shown while a control is dragged, saved when it is released.
    private (string Key, PosePlacement Placement)? draggedPlacement;

    // The mod's partner placement: the one being dragged, the player's saved one, or the files' spot for the two poses
    // held (PosePack.Placement), at the actor's height.
    private PosePlacement CurrentPosePlacement(string key, PosePack pack, HeldPose held)
    {
        if (draggedPlacement is { } dragged && dragged.Key == key)
            return dragged.Placement;
        if (posePlacements.Get(key) is { } saved)
            return saved;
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

    // Saves a placement for the mod and moves the partner there; false when it could not be written (the partner
    // still moves, and the files' spot comes back next time).
    private bool SavePosePlacement(string key, PosePack pack, HeldPose held, PosePlacement placement)
    {
        draggedPlacement = null;
        var written = posePlacements.Set(key, placement);
        PlacePosePartner(pack, held);
        if (!written)
            SetAction("Sorcha could not save this partner placement.", false);
        return written;
    }

    private void DrawPosePlacement(string key, PosePack pack, HeldPose held)
    {
        var placement = CurrentPosePlacement(key, pack, held);
        var saved = posePlacements.Get(key) is not null;
        ImGui.Spacing();
        WrappedText(Muted, "Partner placement");
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var width = (ImGui.GetContentRegionAvail().X - 2f * spacing) / 3f;
        if (SecondaryButton("Beside", ButtonHeight.Row, width))
            SavePosePlacement(key, pack, held, PosePlacement.Beside with { Height = placement.Height });
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The partner beside you, facing your way.");
        ImGui.SameLine(0, spacing);
        if (SecondaryButton("Facing you", ButtonHeight.Row, width))
            SavePosePlacement(key, pack, held, PosePlacement.FacingYou with { Height = placement.Height });
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The partner in front of you, facing you.");
        ImGui.SameLine(0, spacing);
        ImGui.BeginDisabled(!saved);
        if (SecondaryButton("As the files say", ButtonHeight.Row, width))
        {
            draggedPlacement = null;
            if (!posePlacements.Forget(key))
                SetAction("Sorcha could not forget this partner placement.", false);
            PlacePosePartner(pack, held);
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Back to where the pose files put the partner (beside you when they do not say), as tall as you.");

        ImGui.Spacing();
        var names = new[] { "Side", "Forward", "Up", "Turn", "Height" };
        var nameColumn = names.Max(name => ImGui.CalcTextSize(name).X);
        var edited = placement;
        var released = false;
        released |= DrawPlacementDrag("Side", ref edited, nameColumn, PlacementMetersPerPixel, -PosePlacement.MaxSide, PosePlacement.MaxSide,
            value => Distance(value, "left", "right", "centered"), static (p, v) => p with { Side = v }, static p => p.Side);
        released |= DrawPlacementDrag("Forward", ref edited, nameColumn, PlacementMetersPerPixel, -PosePlacement.MaxForward, PosePlacement.MaxForward,
            value => Distance(value, "in front", "behind", "centered"), static (p, v) => p with { Forward = v }, static p => p.Forward);
        released |= DrawPlacementDrag("Up", ref edited, nameColumn, PlacementMetersPerPixel, -PosePlacement.MaxUp, PosePlacement.MaxUp,
            value => Distance(value, "higher", "lower", "level"), static (p, v) => p with { Up = v }, static p => p.Up);
        released |= DrawPlacementDrag("Turn", ref edited, nameColumn, PlacementDegreesPerPixel, -180f, 180f,
            value => MathF.Abs(value) < 0.5f ? "your way" : $"{value.ToString("0", CultureInfo.InvariantCulture)} deg", static (p, v) => p with { Turn = v }, static p => p.Turn);
        released |= DrawPlacementDrag("Height", ref edited, nameColumn, PlacementHeightPerPixel, PosePlacement.MinHeight, PosePlacement.MaxHeight,
            value => $"{(value * 100f).ToString("0", CultureInfo.InvariantCulture)}% of yours", static (p, v) => p with { Height = v }, static p => p.Height);
        if (edited != placement)
        {
            draggedPlacement = (key, edited);
            PlacePosePartner(pack, held);
        }
        if (released && draggedPlacement is { } dragged && dragged.Key == key)
            SavePosePlacement(key, pack, held, dragged.Placement);
    }

    // One placement value as a framed drag field: its name on the left and its value in words on the right, as the
    // studio's sliders show theirs. Drag for small steps, or double-click to type a number. True when released after a
    // change.
    private static bool DrawPlacementDrag(
        string name,
        ref PosePlacement placement,
        float nameColumn,
        float speed,
        float minimum,
        float maximum,
        Func<float, string> shown,
        Func<PosePlacement, float, PosePlacement> with,
        Func<PosePlacement, float> of)
    {
        var style = ImGui.GetStyle();
        var padding = style.FramePadding;
        var start = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight());
        var draw = ImGui.GetWindowDrawList();
        var value = of(placement);
        ImGui.SetNextItemWidth(size.X);
        var changed = ImGui.DragFloat($"##Placement{name}", ref value, speed, minimum, maximum, " ", ImGuiSliderFlags.AlwaysClamp);
        var released = ImGui.IsItemDeactivatedAfterEdit();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Drag to move it, or double-click to type a number.");
        if (!ImGui.IsItemActive() || !ImGui.GetIO().WantTextInput)
        {
            var textY = start.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f;
            draw.AddText(new Vector2(start.X + padding.X, textY), ImGui.GetColorU32(ImGuiCol.Text), name);
            var text = shown(value);
            var textX = MathF.Max(start.X + nameColumn + 3f * padding.X, start.X + size.X - padding.X - ImGui.CalcTextSize(text).X);
            draw.AddText(new Vector2(textX, textY), ImGui.GetColorU32(Muted), text);
        }
        if (changed && float.IsFinite(value))
            placement = with(placement, value);
        return released;
    }

    // Meters in words: "12 cm left", or the zero word within half a centimeter.
    private static string Distance(float meters, string positive, string negative, string zero)
        => MathF.Abs(meters) < 0.005f ? zero
            : $"{MathF.Abs(meters * 100f).ToString("0", CultureInfo.InvariantCulture)} cm {(meters > 0f ? positive : negative)}";
}

using System.Globalization;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// "Partner placement" under Partner options while a partner is on stage: where it stands in the actor's own frame (Side,
// Forward, Up, Turn) and, for a pose, how tall it is. Each control moves the partner at once; the result is saved for the
// mod when a control is released (PosePlacements), and the mod's partner stands there from then on, until the reset
// button forgets it. Without one, a pose's partner stands where its files say (SorchaWindow.PosePlacement.cs) and an
// emote's on the actor's spot, since couple animations are usually authored around one shared origin; moving it serves
// two characters dancing side by side, or an animation authored off that origin. An emote partner's height stays with
// Partner height (SorchaWindow.PartnerHeight.cs).
internal sealed partial class SorchaWindow
{
    private readonly PosePlacements posePlacements;
    // The placement shown while a control is dragged, saved when it is released.
    private (string Key, PosePlacement Placement)? draggedPlacement;

    // The placement being dragged or the player's saved one; null for the mod's own spot.
    private PosePlacement? ShownPlacement(string key)
        => draggedPlacement is { } dragged && dragged.Key == key ? dragged.Placement : posePlacements.Get(key);

    // An emote mod's key among the saved placements, beside the pose cards' (OnlineMod.Key, "xma/123").
    private static string EmotePlacementKey(string modDirectory) => $"emote/{modDirectory}";

    private PosePlacement EmotePlacement(string modDirectory) => ShownPlacement(EmotePlacementKey(modDirectory)) ?? PosePlacement.OnYourSpot;

    private void PlaceEmotePartner(string modDirectory)
    {
        if (FirstPartner is not { } partner)
            return;
        var placement = EmotePlacement(modDirectory);
        brio.PlacePartner(partner.Character, placement.Offset, placement.Rotation);
    }

    private void DrawEmotePlacement(ModChoice mod)
        => DrawPartnerPlacement(EmotePlacementKey(mod.Directory), EmotePlacement(mod.Directory), withHeight: false,
            "On your spot", "Back to your spot", () => PlaceEmotePartner(mod.Directory));

    // Saves a placement for the mod and moves the partner there (place); false when it could not be written (the
    // partner still moves, and the mod's own spot comes back next time).
    private bool SavePartnerPlacement(string key, PosePlacement placement, Action place)
    {
        draggedPlacement = null;
        var written = posePlacements.Set(key, placement);
        place();
        if (!written)
            SetAction("Sorcha could not save this partner placement.", false);
        return written;
    }

    // placement: the one shown; withHeight: a Height row, for a pose; reset: the button that forgets the saved placement,
    // its tooltip naming the spot the partner goes back to; place: moves the partner to the key's current placement.
    private void DrawPartnerPlacement(string key, PosePlacement placement, bool withHeight, string reset, string resetTooltip, Action place)
    {
        var saved = posePlacements.Get(key) is not null;
        ImGui.Spacing();
        WrappedText(Muted, "Partner placement");
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var width = (ImGui.GetContentRegionAvail().X - 2f * spacing) / 3f;
        if (SecondaryButton("Beside", ButtonHeight.Row, width))
            SavePartnerPlacement(key, PosePlacement.Beside with { Height = placement.Height }, place);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Beside you, facing your way");
        ImGui.SameLine(0, spacing);
        if (SecondaryButton("Facing you", ButtonHeight.Row, width))
            SavePartnerPlacement(key, PosePlacement.FacingYou with { Height = placement.Height }, place);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("In front of you, facing you");
        ImGui.SameLine(0, spacing);
        ImGui.BeginDisabled(!saved);
        if (SecondaryButton(reset, ButtonHeight.Row, width))
        {
            draggedPlacement = null;
            if (!posePlacements.Forget(key))
                SetAction("Sorcha could not forget this partner placement.", false);
            place();
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(resetTooltip);

        ImGui.Spacing();
        var names = new[] { "Side", "Forward", "Up", "Turn", "Height" };
        var nameColumn = names.Max(name => ImGui.CalcTextSize(name).X);
        // Room for the longest value in words.
        var valueRoom = ImGui.CalcTextSize("300 cm in front").X + 2f * ImGui.GetStyle().FramePadding.X;
        var edited = placement;
        var released = false;
        released |= DrawPlacementSlider("Side", ref edited, nameColumn, valueRoom, -PosePlacement.MaxSide, PosePlacement.MaxSide,
            value => Distance(value, "left", "right", "centered"), static (p, v) => p with { Side = v }, static p => p.Side);
        released |= DrawPlacementSlider("Forward", ref edited, nameColumn, valueRoom, -PosePlacement.MaxForward, PosePlacement.MaxForward,
            value => Distance(value, "in front", "behind", "centered"), static (p, v) => p with { Forward = v }, static p => p.Forward);
        released |= DrawPlacementSlider("Up", ref edited, nameColumn, valueRoom, -PosePlacement.MaxUp, PosePlacement.MaxUp,
            value => Distance(value, "higher", "lower", "level"), static (p, v) => p with { Up = v }, static p => p.Up);
        released |= DrawPlacementSlider("Turn", ref edited, nameColumn, valueRoom, -180f, 180f,
            value => MathF.Abs(value) < 0.5f ? "your way" : $"{value.ToString("0", CultureInfo.InvariantCulture)} deg", static (p, v) => p with { Turn = v }, static p => p.Turn);
        if (withHeight)
            released |= DrawPlacementSlider("Height", ref edited, nameColumn, valueRoom, PosePlacement.MinHeight, PosePlacement.MaxHeight,
                value => $"{(value * 100f).ToString("0", CultureInfo.InvariantCulture)}% of yours", static (p, v) => p with { Height = v }, static p => p.Height);
        if (edited != placement)
        {
            draggedPlacement = (key, edited);
            place();
        }
        if (released && draggedPlacement is { } dragged && dragged.Key == key)
            SavePartnerPlacement(key, dragged.Placement, place);
    }

    // One placement value as the studio's slider row (StudioTheme.Sliders.cs), its value in words. A slider spans the
    // whole range (6 m for Side), so Ctrl+click types an exact number. True when released after a change.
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

using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The game's own customization controls of a Character page (SorchaWindow.PartList.cs), one compact row each: a
// slider for a number, a checkbox for an on/off choice, the facial features as one row of icon toggles, and otherwise
// a picker row showing the current choice that opens its icon, color or name grid in a popup. The popup stays open while choices are clicked,
// so the player can try several in a row; clicking the choice already on (a double-click on a new one) or anywhere
// else closes it. The game's equipment is one more picker row (SorchaWindow.GameItems.cs).
internal sealed partial class SorchaWindow
{
    // The slider being dragged and the value under the pointer. While held, the slider shows that value rather than the
    // one applied: after a refused change a slider shown at the applied value would move under a still pointer and
    // preview again every frame.
    private string? draggedSlider;
    private int? heldSliderValue;

    private static int NativeSliderMinimum(NativeControl control) => IsButtSize(control) ? ButtSize.Minimum : 0;

    private void DrawNativeControls(float scale)
    {
        var controls = WithButtSize(glamourer.ControlsFor(CurrentCategory.Category), CurrentCategory.Category);
        if (controls.Count == 0)
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, RowGap));
        // The sliders' tracks start after the longest slider name, so they line up.
        var nameColumn = 0f;
        foreach (var control in controls)
            if (control.Kind == NativeControlKind.Slider)
                nameColumn = MathF.Max(nameColumn, ImGui.CalcTextSize(control.Name).X);
        var featuresDrawn = false;
        foreach (var control in controls)
        {
            if (IsFacialFeature(control))
            {
                if (!featuresDrawn)
                    DrawFacialFeatures(controls, scale);
                featuresDrawn = true;
                continue;
            }
            var value = NativeSliderValue(control);
            if (control.Kind == NativeControlKind.Slider)
            {
                DrawNativeSlider(control, value, nameColumn);
            }
            else if (control.Choices is [{ Name: "Off", Value: var off }, { Name: "On", Value: var on }])
            {
                var enabled = value != off;
                if (ImGui.Checkbox($"{control.Name}##Native{control.Field}", ref enabled))
                    PreviewNative(control, enabled ? on : off);
            }
            else
            {
                DrawNativePicker(control, value, scale);
            }
        }
        ImGui.PopStyleVar();
    }

    private static bool IsFacialFeature(NativeControl control)
        => control.Field.StartsWith("FacialFeature", StringComparison.Ordinal);

    // The facial features share one row, as in the character creator: the name on the left and one icon per feature on
    // the right, outlined while on and dim while off; a click toggles it. One checkbox row per feature made the face the
    // longest page. The name is left out when the icons need its room.
    private void DrawFacialFeatures(IReadOnlyList<NativeControl> controls, float scale)
    {
        var style = ImGui.GetStyle();
        var padding = style.FramePadding;
        var start = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, HeightOf(ButtonHeight.Row));
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + size, ImGui.GetColorU32(ImGuiCol.FrameBg), style.FrameRounding);
        var tight = StudioSpacing.Tight * scale;
        var icon = new Vector2(size.Y - 2f * tight);
        var count = 0;
        foreach (var control in controls)
            if (IsFacialFeature(control))
                count++;
        var iconsStart = start.X + size.X - padding.X - count * icon.X - (count - 1) * tight;
        const string name = "Facial features";
        if (iconsStart - start.X >= ImGui.CalcTextSize(name).X + 2f * padding.X)
            draw.AddText(start + padding, ImGui.GetColorU32(ImGuiCol.Text), name);

        var cell = new Vector2(iconsStart, start.Y + tight);
        foreach (var control in controls)
        {
            if (!IsFacialFeature(control) || control.Choices is not [{ Value: var off }, { Value: var on, IconId: var iconId }])
                continue;
            var enabled = NativeSliderValue(control) != off;
            ImGui.SetCursorScreenPos(cell);
            ImGui.PushID(control.Field);
            if (SurfaceButton("##Feature", icon))
                PreviewNative(control, enabled ? off : on);
            ImGui.PopID();
            var wrap = GetGameTexture(iconId)?.GetWrapOrDefault();
            if (wrap is not null)
                draw.AddImage(wrap.Handle, cell, cell + icon, Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, enabled ? 1f : 0.35f)));
            if (enabled)
                DrawChosenOutline(cell, icon);
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(enabled ? $"{control.Name}: on" : $"{control.Name}: off");
                if (wrap is not null)
                    ImGui.Image(wrap.Handle, new Vector2(64f * scale));
                ImGui.EndTooltip();
            }
            cell.X += icon.X + tight;
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(size);
    }

    // Every slider follows the drag, previewing each value it passes: Glamourer changes these without a redraw, Customize+
    // applies a new butt profile at once, and a size past 100 changes Penumbra (and redraws) only as the drag crosses 100.
    // A drag is one undo step: its first change pushes the step and the later ones join it. Drawn as the studio's slider
    // row (StudioTheme.Sliders.cs).
    private void DrawNativeSlider(NativeControl control, int value, float nameColumn)
    {
        if (draggedSlider == control.Field && heldSliderValue is { } shown)
            value = shown;
        var id = $"##Native{control.Field}";
        var valueRoom = ImGui.CalcTextSize("000").X + 2f * ImGui.GetStyle().FramePadding.X;
        var valueEnd = BeginSliderRow(id, control.Name, nameColumn, valueRoom);
        var changed = ImGui.SliderInt(id, ref value, NativeSliderMinimum(control), NativeSliderMaximum(control, value), " ");
        var deactivated = ImGui.IsItemDeactivated();
        EndSliderRow(valueEnd, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (changed)
        {
            joinUndoStep = draggedSlider == control.Field;
            draggedSlider = control.Field;
            heldSliderValue = value;
            PreviewNative(control, value);
        }
        if (deactivated && draggedSlider == control.Field)
        {
            draggedSlider = null;
            heldSliderValue = null;
        }
    }

    // A face sculpt is made for one face preset, and a hair mod Penumbra could not tie to a hairstyle for one hairstyle.
    // That choice is on Character > Face or Character > Hair, away from the mod lists, so the mod's details repeat its
    // one row. A hairstyle chosen here keeps this mod on (any other hair mod comes off, as on Character > Hair).
    private void DrawModGameChoice(ModChoice selected)
    {
        var field = (selected.Categories & ModCategory.Face) != 0 ? "Face"
            : (selected.Categories & ModCategory.Hair) != 0 && RequiredHairstyle(selected) is null ? "Hairstyle"
            : null;
        if (field is not null && glamourer.Control(field) is { } control)
            DrawNativePicker(control, NativeSliderValue(control), ImGuiHelpers.GlobalScale, selected);
    }

    // One row: the control's name on the left and its current choice (icon, color or name) on the right. keep: a mod
    // whose details show the row, which a hairstyle choice leaves on.
    private void DrawNativePicker(NativeControl control, int value, float scale, ModChoice? keep = null)
    {
        ImGui.PushID(control.Field);
        var width = ImGui.GetContentRegionAvail().X;
        var height = HeightOf(ButtonHeight.Row);
        var start = ImGui.GetCursorScreenPos();
        if (SurfaceButton("##Picker", new Vector2(width, height)))
            ImGui.OpenPopup("Choices");
        var current = control.Choices.FirstOrDefault(choice => choice.Value == value);
        if (ImGui.IsItemHovered() && current is not null)
            ImGui.SetTooltip(current.Name);

        var draw = ImGui.GetWindowDrawList();
        var padding = ImGui.GetStyle().FramePadding;
        draw.AddText(start + padding, ImGui.GetColorU32(ImGuiCol.Text), control.Name);
        var tight = StudioSpacing.Tight * scale;
        var swatch = new Vector2(height - 2f * tight);
        var swatchStart = start + new Vector2(width - padding.X - swatch.X, tight);
        if (current?.Color is { } color)
            draw.AddRectFilled(swatchStart, swatchStart + swatch, color, 3f * scale);
        else if (current is not null && GetGameTexture(current.IconId)?.GetWrapOrDefault() is { } icon)
            draw.AddImage(icon.Handle, swatchStart, swatchStart + swatch);
        else
        {
            var label = current?.Name ?? string.Empty;
            var labelSize = ImGui.CalcTextSize(label);
            draw.AddText(start + new Vector2(width - padding.X - labelSize.X, padding.Y), ImGui.GetColorU32(Muted), label);
        }

        PlacePickerPopup(start, width, height, 360f, scale);
        if (ImGui.BeginPopup("Choices"))
        {
            CloseOnEscape();
            var hasIcons = control.Choices.Any(choice => choice.IconId > 0);
            var columns = control.Kind == NativeControlKind.Colors ? 8 : hasIcons ? 5 : 2;
            var cell = (ImGui.GetContentRegionAvail().X - (columns - 1) * ImGui.GetStyle().ItemSpacing.X) / columns;
            for (var index = 0; index < control.Choices.Count; index++)
            {
                var choice = control.Choices[index];
                var chosen = choice.Value == value;
                if (DrawNativeChoice(control, choice, cell, chosen))
                {
                    if (chosen)
                        ImGui.CloseCurrentPopup();
                    else
                        PreviewNative(control, choice.Value, keep);
                }
                if ((index + 1) % columns != 0 && index + 1 < control.Choices.Count)
                    ImGui.SameLine();
            }
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private bool DrawNativeChoice(NativeControl control, NativeChoice choice, float width, bool selected)
    {
        ImGui.PushID($"{control.Field}:{choice.Value}");
        ImGui.PushStyleColor(ImGuiCol.Button, selected ? SelectionBackground : Surface);
        var wrap = GetGameTexture(choice.IconId)?.GetWrapOrDefault();
        var height = wrap is null ? HeightOf(ButtonHeight.Row) : width;
        var start = ImGui.GetCursorScreenPos();
        var clicked = choice.Color is { } color
            ? ImGui.ColorButton("##Swatch", ImGui.ColorConvertU32ToFloat4(color), ImGuiColorEditFlags.NoTooltip, new Vector2(width, height))
            : wrap is null
            ? SecondaryButton(control.Kind == NativeControlKind.Colors ? (choice.Value + 1).ToString() : choice.Name, ButtonHeight.Row, width)
            : ImGui.ImageButton(wrap.Handle, new Vector2(width - 2f, height - 2f), Vector2.Zero, Vector2.One, 1, Vector4.Zero, Vector4.One);
        if (selected)
            DrawChosenOutline(start, new Vector2(width, height));
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
            PickerChoiceTooltip(choice.Name);
        ImGui.PopID();
        return clicked;
    }

    // A choice in a picker grid that stays open (character options, items, glasses, dyes): its name, and the
    // double-click that chooses it and closes the grid.
    private static void PickerChoiceTooltip(string name)
    {
        ImGui.BeginTooltip();
        ImGui.TextUnformatted(name);
        ImGui.TextColored(Muted, "Double-click to choose and close");
        ImGui.EndTooltip();
    }

    private ISharedImmediateTexture? GetGameTexture(uint iconId)
        => iconId != 0 && textureProvider.TryGetFromGameIcon(new GameIconLookup(iconId), out var texture)
            ? texture
            : null;

    // A new hairstyle takes every hair mod off but keep.
    private bool PreviewNative(NativeControl control, int value, ModChoice? keep = null)
    {
        if (BoostFor(control) is { } boost)
            return PreviewBoosted(control, boost, value);
        if (IsButtSize(control))
            return PreviewButtSize(value);
        var status = string.Empty;
        return RunPreview(() =>
        {
            if (control.Field == "Hairstyle" && preview.ActiveLayers is { Count: > 0 } layers)
            {
                var hairMods = preview.Mods
                    .Where(mod => (mod.Categories & ModCategory.Hair) != 0 && !string.Equals(mod.Directory, keep?.Directory, StringComparison.OrdinalIgnoreCase))
                    .Select(mod => mod.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // Reapplying the same stack would cancel every layer and redraw the actor for a native-only change.
                var remaining = layers.Where(layer => !hairMods.Contains(layer.ModDirectory)).ToArray();
                if (remaining.Length != layers.Count && !preview.ApplyLayers(remaining, brio.Actor))
                {
                    status = preview.Status;
                    return false;
                }
            }
            var sizes = control.Field is "Race" or "Gender" ? BoostSizes() : null;
            var applied = glamourer.Preview(control, value) && (sizes is null || KeepBoostSizes(sizes));
            status = glamourer.Status;
            return applied;
        }, () => status);
    }

    private bool PreviewNative(NativeItem item)
        => RunPreview(() => glamourer.Preview(item), () => glamourer.Status);
}

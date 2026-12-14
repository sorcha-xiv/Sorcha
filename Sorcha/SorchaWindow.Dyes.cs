using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The game's dyes on the look's gear (GlamourerPreview.Dyes.cs), in two places, both with the same swatches:
// - beside each slot row on Character > Outfit (SorchaWindow.GameItems.cs), for the worn item or Nothing;
// - beside each item of a mod's Gear (SorchaWindow.ModBrowser.cs).
// Both always show two, as Glamourer does, whatever the game's dye count: a mod can make an undyeable item, or bare
// skin under Nothing, take dyes.
// A swatch opens the game's dyes under a search (SorchaWindow.PickerSearch.cs), "No dye" first, then a row per color
// group as in the in-game dye window, or the matches in full rows while searching. A click dyes
// at once and the grid stays open, so several can be tried; clicking the dye already on (a double-click on a new one) or
// anywhere else closes it.
internal sealed partial class SorchaWindow
{
    private const int DyeColumns = 10;

    // The item's first count swatches on one line, each showing the dye its slot has. A dye clicked goes on the item;
    // for a mod's gear (mod set), the mod is previewed first unless the character already shows it with this item.
    private void DrawDyeSwatches(NativeItem item, int count, float size, float scale, ModChoice? mod)
    {
        var dyes = glamourer.DyesOn(item.Slot);
        // The slot's dyes are this item's only once the character shows it (and the mod); before that, every dye
        // clicked still has to preview them, so none closes the grid.
        var shown = glamourer.IsSelected(item) && (mod is null || IsPreviewed(mod));
        for (var channel = 0; channel < count; channel++)
        {
            if (channel > 0)
                ImGui.SameLine();
            ImGui.PushID(channel);
            if (DrawDyeSwatch(channel == 0 ? dyes.First : dyes.Second, channel, size, scale, shown) is { } dye)
                ApplyDye(item, channel, dye, mod);
            ImGui.PopID();
        }
    }

    // A dye clicked on a swatch (also what /sorcha test recolor clicks).
    private void ApplyDye(NativeItem item, int channel, byte dye, ModChoice? mod)
    {
        if (mod is null || IsPreviewed(mod) && glamourer.IsSelected(item) || PreviewMod(mod))
            RunPreview(() => glamourer.SetDye(item, channel, dye), () => glamourer.Status);
    }

    // One swatch, which opens the dye grid. Returns the dye clicked there, 0 for none; with shown (the item is on the
    // character), a click on the dye already on closes the grid instead. A drop sits on every swatch
    // (in a dark dye the bare swatches read as black squares, not as dye buttons), in
    // white or black by the dye's lightness so it shows on any dye; with no dye it is muted and crossed out.
    private byte? DrawDyeSwatch(byte dye, int channel, float size, float scale, bool shown)
    {
        var current = dye == 0 ? null : glamourer.Dyes.FirstOrDefault(candidate => candidate.Id == dye);
        var start = ImGui.GetCursorScreenPos();
        var color = current is null ? Vector4.Zero : ImGui.ColorConvertU32ToFloat4(current.Color);
        var clicked = current is null
            ? SurfaceButton("##Swatch", new Vector2(size))
            : ImGui.ColorButton("##Swatch", color, ImGuiColorEditFlags.NoTooltip, new Vector2(size));
        var drop = current is null ? Muted
            : 0.299f * color.X + 0.587f * color.Y + 0.114f * color.Z > 0.55f ? new Vector4(0f, 0f, 0f, 0.6f)
            : new Vector4(1f, 1f, 1f, 0.8f);
        DrawIconCentered(ImGui.GetWindowDrawList(), FontAwesomeIcon.Tint, start + new Vector2(size / 2f), ImGui.GetColorU32(drop));
        if (current is null)
            DrawNoneMark(start, size);
        if (clicked)
            ImGui.OpenPopup("DyeGrid");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Dye {channel + 1}: {current?.Name ?? "none"}");

        byte? chosen = null;
        if (ImGui.BeginPopup("DyeGrid"))
        {
            CloseOnEscape();
            chosen = DrawDyeGrid(dye, scale);
            if (shown && chosen == dye)
            {
                ImGui.CloseCurrentPopup();
                chosen = null;
            }
            ImGui.EndPopup();
        }
        return chosen;
    }

    private byte? DrawDyeGrid(byte current, float scale)
    {
        byte? chosen = null;
        var cell = 22f * scale;
        var width = DyeColumns * cell + (DyeColumns - 1) * ImGui.GetStyle().ItemSpacing.X;
        var dyes = glamourer.Dyes;
        BeginChoiceSearch(dyes.Count);
        if (SecondaryButton("No dye", ButtonHeight.Row, width))
            chosen = 0;
        if (dyes.Count == 0)
            ImGui.TextDisabled("The game's dyes are still loading.");
        var draw = ImGui.GetWindowDrawList();
        var searching = !string.IsNullOrWhiteSpace(choiceSearch);
        var column = 0;
        NativeDye? last = null;
        for (var index = 0; index < dyes.Count; index++)
        {
            var dye = dyes[index];
            if (!ChoiceShows(dye.Name))
                continue;
            // A new row when a row is full, and for each color group unless searching.
            if (column > 0 && column < DyeColumns && (searching || dyes[index - 1].Shade == dye.Shade))
                ImGui.SameLine();
            else
                column = 0;
            column++;
            var start = ImGui.GetCursorScreenPos();
            last = dye;
            if (ImGui.ColorButton($"##Dye{dye.Id}", ImGui.ColorConvertU32ToFloat4(dye.Color), ImGuiColorEditFlags.NoTooltip, new Vector2(cell)))
                chosen = dye.Id;
            if (ImGui.IsItemHovered())
                PickerChoiceTooltip(dye.Name);
            if (dye.Id == current)
                DrawChosenOutline(start, new Vector2(cell));
        }
        if (ChoiceEntered && last is not null)
        {
            chosen = last.Id;
            ImGui.CloseCurrentPopup();
        }
        return chosen;
    }
}

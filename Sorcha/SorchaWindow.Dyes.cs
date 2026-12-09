using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The game's dyes on the look's gear (GlamourerPreview.Dyes.cs), in two places, both with the same swatches:
// - beside each slot row on Character > Outfit (SorchaWindow.GameItems.cs), one swatch per channel the game lets the worn
//   item take;
// - two swatches beside each item of a mod's Gear (SorchaWindow.ModBrowser.cs), always both, since a mod can make an
//   undyeable item take dyes.
// A swatch opens the game's dyes, "No dye" first, then a row per color group as in the in-game dye window. A click dyes
// at once and the grid stays open, so several can be tried; a click elsewhere closes it.
internal sealed partial class SorchaWindow
{
    private const int DyeColumns = 10;

    // The item's first count swatches on one line, each showing the dye its slot has. A dye clicked goes on the item;
    // for a mod's gear (mod set), the mod is previewed first unless the character already shows it with this item.
    private void DrawDyeSwatches(NativeItem item, int count, float size, float scale, ModChoice? mod)
    {
        var dyes = glamourer.DyesOn(item.Slot);
        for (var channel = 0; channel < count; channel++)
        {
            if (channel > 0)
                ImGui.SameLine();
            ImGui.PushID(channel);
            if (DrawDyeSwatch(channel == 0 ? dyes.First : dyes.Second, channel, size, scale) is { } dye)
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

    // One swatch, which opens the dye grid. Returns the dye clicked there, 0 for none.
    private byte? DrawDyeSwatch(byte dye, int channel, float size, float scale)
    {
        var current = dye == 0 ? null : glamourer.Dyes.FirstOrDefault(candidate => candidate.Id == dye);
        var start = ImGui.GetCursorScreenPos();
        var clicked = current is null
            ? SurfaceButton("##Swatch", new Vector2(size))
            : ImGui.ColorButton("##Swatch", ImGui.ColorConvertU32ToFloat4(current.Color), ImGuiColorEditFlags.NoTooltip, new Vector2(size));
        if (current is null)
        {
            // An empty swatch is crossed out, so "no dye" does not read as a dark dye.
            var inset = 5f * scale;
            ImGui.GetWindowDrawList().AddLine(start + new Vector2(size - inset, inset), start + new Vector2(inset, size - inset), ImGui.GetColorU32(Muted), 1.5f * scale);
        }
        if (clicked)
            ImGui.OpenPopup("DyeGrid");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Dye {channel + 1}: {current?.Name ?? "none"}");

        byte? chosen = null;
        if (ImGui.BeginPopup("DyeGrid"))
        {
            CloseOnEscape();
            chosen = DrawDyeGrid(dye, scale);
            ImGui.EndPopup();
        }
        return chosen;
    }

    private byte? DrawDyeGrid(byte current, float scale)
    {
        byte? chosen = null;
        var cell = 22f * scale;
        var width = DyeColumns * cell + (DyeColumns - 1) * ImGui.GetStyle().ItemSpacing.X;
        if (SecondaryButton("No dye", ButtonHeight.Row, width))
            chosen = 0;
        var dyes = glamourer.Dyes;
        if (dyes.Count == 0)
            ImGui.TextDisabled("The game's dyes are still loading.");
        var draw = ImGui.GetWindowDrawList();
        var column = 0;
        for (var index = 0; index < dyes.Count; index++)
        {
            var dye = dyes[index];
            // A new row for each color group, and when a row is full.
            if (index > 0 && dyes[index - 1].Shade == dye.Shade && column < DyeColumns)
                ImGui.SameLine();
            else
                column = 0;
            column++;
            var start = ImGui.GetCursorScreenPos();
            if (ImGui.ColorButton($"##Dye{dye.Id}", ImGui.ColorConvertU32ToFloat4(dye.Color), ImGuiColorEditFlags.NoTooltip, new Vector2(cell)))
                chosen = dye.Id;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(dye.Name);
            if (dye.Id == current)
                draw.AddRect(start - new Vector2(1f), start + new Vector2(cell + 1f), ImGui.GetColorU32(AccentGold), 3f * scale, ImDrawFlags.None, 2f * scale);
        }
        return chosen;
    }
}

using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The game's glasses (GlamourerPreview.Glasses.cs) as a Glasses row under the slot rows on Character > Outfit. Its popup is
// a search (SorchaWindow.PickerSearch.cs) over one grid of the glasses' icons, "None" first; a click puts them on at once
// and the popup stays open, and a click on the pair already on closes it, like a slot's items.
internal sealed partial class SorchaWindow
{
    private void DrawGlasses(float scale)
    {
        if ((CurrentCategory.Category & ModCategory.Clothing) == 0 || !glamourer.CanSetGlasses)
            return;
        ImGui.PushID("Glasses");
        DrawPopupRow("Glasses", "Put on or take off glasses", "GlassesGrid", 520f, scale);
        if (ImGui.BeginPopup("GlassesGrid"))
        {
            CloseOnEscape();
            var all = glamourer.AllGlasses;
            BeginChoiceSearch(all.Count);
            if (all.Count == 0)
                ImGui.TextDisabled("Loading the game's glasses...");
            var spacing = ImGui.GetStyle().ItemSpacing.X;
            var cell = (ImGui.GetContentRegionAvail().X - (GameItemColumns - 1) * spacing) / GameItemColumns;
            var worn = glamourer.GlassesWorn;
            if (DrawGlassesCell(null, worn == 0, cell))
                ChooseGlasses(null, worn == 0);
            NativeGlasses? last = null;
            for (var index = 0; index < all.Count; index++)
            {
                var glasses = all[index];
                if (!ChoiceShows(glasses.Name))
                    continue;
                // "None" holds the first cell, so the shown glasses' cells start at 1.
                if (choicesShown % GameItemColumns != 0)
                    ImGui.SameLine();
                last = glasses;
                if (DrawGlassesCell(glasses, worn == glasses.Id, cell))
                    ChooseGlasses(glasses, worn == glasses.Id);
            }
            if (ChoiceEntered && last is not null)
            {
                if (worn != last.Id)
                    ChooseGlasses(last, false);
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private void ChooseGlasses(NativeGlasses? glasses, bool worn)
    {
        if (worn)
            ImGui.CloseCurrentPopup();
        else
            RunPreview(() => glamourer.SetGlasses(glasses), () => glamourer.Status);
    }

    // One pair's icon, or the crossed-out "None" cell for null; the pair worn is outlined.
    private bool DrawGlassesCell(NativeGlasses? glasses, bool worn, float size)
    {
        ImGui.PushID(glasses?.Id ?? 0);
        var start = ImGui.GetCursorScreenPos();
        var clicked = glasses is not null && GetGameTexture(glasses.IconId)?.GetWrapOrDefault() is { } icon
            ? ImGui.ImageButton(icon.Handle, new Vector2(size - 2f), Vector2.Zero, Vector2.One, 1, Vector4.Zero, Vector4.One)
            : SurfaceButton("##Glasses", new Vector2(size));
        if (glasses is null)
            DrawNoneMark(start, size);
        if (ImGui.IsItemHovered())
            PickerChoiceTooltip(glasses?.Name ?? "No glasses");
        if (worn)
            DrawChosenOutline(start, new Vector2(size));
        ImGui.PopID();
        return clicked;
    }
}
